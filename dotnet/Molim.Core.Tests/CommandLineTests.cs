using System.Net;
using Microsoft.Data.Sqlite;
using Molim.Cli;
using Molim.Core.Lookup;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>The commands, from the arguments to the exit code, on made-up libraries and without the network.</summary>
public sealed class CommandLineTests : IDisposable
{
    private const string OmdbKey = "omdb+SECRET/1";
    private const string TmdbKey = "tmdbSECRET2";

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _errors = new();
    private FakeHttp _http = new(Matrix);
    private ApiKeys _keys = new(OmdbKey, TmdbKey);

    private string Library => Path.Combine(_root, "library");
    private string Logs => Path.Combine(_root, "logs");
    private string Database => Path.Combine(_root, "molim.db");
    private string All => $"{_output}{_errors}";

    public CommandLineTests() => Directory.CreateDirectory(Library);

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        Assert.DoesNotContain("SECRET", All, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>OMDb knows every title as a movie or series of 1999; TMDb knows nothing.</summary>
    private static HttpResponseMessage Matrix(HttpRequestMessage request)
    {
        if (FakeHttp.PathOf(request.RequestUri!) != "omdb")
            return FakeHttp.Json("{}", HttpStatusCode.NotFound);
        var query = FakeHttp.Query(request.RequestUri!);
        return query.GetValueOrDefault("t") == "Unknown"
            ? FakeHttp.Json("""{"Response":"False","Error":"Movie not found!"}""")
            : FakeHttp.Json($$"""{"Response":"True","Title":"{{query["t"]}}","Year":"1999","imdbID":"tt0133093","imdbRating":"8.7","Type":"{{query["type"]}}"}""");
    }

    private async Task<int> RunAsync(params string[] args)
    {
        using var lookups = new Lookups(() => _keys, Path.Combine(_root, "cache"), _http, new ApiOptions { Throttle = TimeSpan.Zero, Delay = (_, _) => Task.CompletedTask });
        return await new Application(_output, _errors, lookups, Logs) { Pace = TimeSpan.Zero }.RunAsync(args);
    }

    [Fact]
    public async Task Only_a_saved_plan_is_applied_to_a_whole_drive()
    {
        Put("Matrix.1999/a.mkv");
        Molim.Core.Roots.ForTest.Value = new() { Root = Library };
        var before = Directory.GetDirectories(Library);
        var plan = Path.Combine(_root, "plan.json");
        Assert.Equal(Application.NothingDone, await RunAsync("movies", Library, "--apply"));
        Assert.Contains("--plan FILE", _errors.ToString());
        Assert.Equal(Application.NothingDone, await RunAsync("prefixes", Library, "--apply"));
        Assert.Equal(Application.Done, await RunAsync("movies", Library, "--plan", plan));
        Assert.Equal(before, Directory.GetDirectories(Library));
        Assert.Equal(Application.Done, await RunAsync("movies", Library, "--apply", "--plan", plan));
        Assert.Contains("IMDB-8.7", Assert.Single(Directory.GetDirectories(Library)));
    }

    private void Put(string path, string content = "x")
    {
        var full = Path.Combine(Library, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private List<string> Snapshot() =>
        [.. Directory.EnumerateFileSystemEntries(Library, "*", SearchOption.AllDirectories).Append(Library).Order(StringComparer.Ordinal)
            .Select(p => $"{p} {File.GetLastWriteTimeUtc(p).Ticks} {(File.Exists(p) ? File.ReadAllText(p) : "")}")];

    // ----------------------------------------------------------------------- //
    // Many titles at once

    [Fact]
    public async Task Prefixes_are_previewed_then_fixed()
    {
        Put("Heat  (1995) IMDB-8.3 Crime/a.mkv");
        Put("Ronin  (1998) IMDB-7.2 Drama/a.mkv");
        var before = Snapshot();
        Assert.Equal(0, await RunAsync("fix-prefixes", Library));
        Assert.Equal(before, Snapshot());
        Assert.False(Directory.Exists(Logs));
        Assert.Contains("PREVIEW ONLY - nothing was changed. 2 title(s) would be changed", _output.ToString());
        Assert.Equal(0, await RunAsync("fix-prefixes", Library, "--title", "Heat  (1995) IMDB-8.3 Crime", "--apply"));
        Assert.Equal(["Ronin  (1998) IMDB-7.2 Drama", "__Heat  (1995) IMDB-8.3 Crime"], Directory.GetDirectories(Library).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal));
        Assert.StartsWith("prefixes-", Path.GetFileName(Assert.Single(Directory.GetFiles(Logs))));
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Missing_ids_from_a_saved_plan()
    {
        Put("The Matrix  (1999) IMDB-8.0 Action/a.mkv");
        Put("Heat  (1995) IMDB-8.3 Crime/a.mkv"); // Found for another year.
        var plan = Path.Combine(_root, "plan.json");
        // TMDb knows nothing here, so there is no cast, and nothing may be written.
        Assert.Equal(1, await RunAsync("find-ids", Library, "--plan", plan));
        Assert.Contains("NO CHANGE", _output.ToString());
        Assert.Equal(2, await RunAsync("refresh", Library, "--apply", "--plan", plan));
        Assert.Contains("The plan is for find-ids", _errors.ToString());
        Assert.False(Directory.Exists(Logs));
    }

    [Theory]
    [InlineData("fix-prefixes")]
    [InlineData("fix-prefixes", "F", "--keep-names")]
    [InlineData("find-ids", "F", "--all")]
    [InlineData("find-ids", "F", "G")]
    [InlineData("refresh", "F")]
    [InlineData("refresh", "F", "--all", "--older-than", "3")]
    [InlineData("refresh", "F", "--older-than", "0")]
    [InlineData("refresh", "F", "--older-than", "x")]
    [InlineData("refresh", "F", "--all", "--log", "x")]
    [InlineData("refresh", "F", "--apply", "--plan", "x", "--all")]
    public async Task Unclear_updates_are_refused(params string[] args)
    {
        Assert.Equal(2, await RunAsync(args));
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task The_daily_limit_is_reported()
    {
        _http = new(_ => FakeHttp.Json("""{"Response":"False","Error":"Request limit reached!"}""", HttpStatusCode.Unauthorized));
        Put("Heat  (1995) IMDB-8.3 Crime/a.mkv");
        Put("Ronin  (1998) IMDB-7.2 Drama/a.mkv");
        Assert.Equal(1, await RunAsync("find-ids", Library, "--apply"));
        Assert.Single(_http.Requests);
        Assert.Contains("1,000 lookups a day. 2 title(s) were not looked up", _output.ToString());
        Assert.False(Directory.Exists(Logs));
    }

    // ----------------------------------------------------------------------- //

    [Theory, InlineData("movies"), InlineData("series")]
    public async Task Preview_is_the_default_and_changes_nothing(string kind)
    {
        Put("The.Matrix.1999/a.mkv");
        Put("Heat.1999.mkv");
        var before = Snapshot();
        Assert.Equal(0, await RunAsync(kind, Library));
        Assert.Equal(before, Snapshot());
        Assert.False(Directory.Exists(Logs));
        Assert.Contains("PREVIEW ONLY - nothing was changed. 2 folder(s) would be renamed, 1 loose file(s) moved, 0 need a look.", _output.ToString());
        Assert.Contains("TO:       __The Matrix  (1999", _output.ToString());
        Assert.Contains("MOVE:     Heat.1999.mkv -> Heat.1999", _output.ToString());
    }

    [Theory, InlineData("movies"), InlineData("series")]
    public async Task Apply_renames_and_records(string kind)
    {
        Put("The.Matrix.1999/a.mkv");
        Assert.Equal(0, await RunAsync(kind, Library, "--apply"));
        Assert.StartsWith("__The Matrix  (1999", Path.GetFileName(Assert.Single(Directory.GetDirectories(Library))));
        var log = Assert.Single(Directory.GetFiles(Logs));
        Assert.Contains(log, _output.ToString());
        Assert.Contains("\"rename\"", File.ReadAllText(log));

        // The second time there is nothing left to do.
        var after = Snapshot();
        Assert.Equal(0, await RunAsync(kind, Library, "--apply"));
        Assert.Contains("There was nothing to change.", _output.ToString());
        Assert.Equal(after, Snapshot());
        Assert.Single(Directory.GetFiles(Logs));
    }

    [Fact]
    public async Task A_saved_preview_is_applied_without_lookups_or_keys()
    {
        Put("The.Matrix.1999/a.mkv");
        var plan = Path.Combine(_root, "plan.json");
        Assert.Equal(0, await RunAsync("movies", Library, "--plan", plan));
        Assert.DoesNotContain("SECRET", File.ReadAllText(plan));

        (_http, _keys) = (new FakeHttp(_ => throw new InvalidOperationException("no lookups now")), new ApiKeys("", ""));
        Assert.Equal(2, await RunAsync("series", Library, "--apply", "--plan", plan));
        Assert.Equal(2, await RunAsync("movies", _root, "--apply", "--plan", plan));
        Assert.True(Directory.Exists(Path.Combine(Library, "The.Matrix.1999")));

        var log = Path.Combine(_root, "my.jsonl");
        Assert.Equal(0, await RunAsync("movies", Library + Path.DirectorySeparatorChar, "--apply", $"--plan={plan}", "--log", log));
        Assert.False(Directory.Exists(Path.Combine(Library, "The.Matrix.1999")));
        Assert.True(File.Exists(log));
        Assert.Empty(_http.Requests);

        Assert.Equal(1, await RunAsync("movies", Library, "--apply", "--plan", plan));
        Assert.Contains("SKIPPED  The.Matrix.1999: ", _output.ToString());
    }

    [Fact]
    public async Task Something_that_needs_a_look_gives_exit_code_1()
    {
        Put("Unknown.1999/a.mkv");
        Assert.Equal(1, await RunAsync("movies", Library));
        Assert.Contains("NO CHANGE: Unknown.1999: no movie was found for 'Unknown' (1999)", _output.ToString());
        Assert.Equal(1, await RunAsync("movies", Library, "--apply"));
    }

    [Theory]
    [InlineData(), InlineData("movie", "x"), InlineData("movies"), InlineData("movies", "--apply"), InlineData("series"), InlineData("import"), InlineData("import", "LIBRARY")]
    [InlineData("import", "--db", "DB"), InlineData("import", "--db", "--apply", "LIBRARY"), InlineData("import", "LIBRARY", "--db="), InlineData("import", "LIBRARY", "--db", "DB", "--apply")]
    [InlineData("movies", "LIBRARY", "LIBRARY"), InlineData("movies", "LIBRARY", "--aply"), InlineData("movies", "LIBRARY", "--apply=no"), InlineData("movies", "LIBRARY", "--log", "DB")]
    [InlineData("movies", "LIBRARY", "--apply", "--apply"), InlineData("movies", "LIBRARY\" --apply"), InlineData("movies", "LIBRARY", "--plan"), InlineData("movies", "LIBRARY", "--db", "DB")]
    [InlineData("movies", "LIBRARY/nowhere"), InlineData("movies", "LIBRARY", "--plan", "LIBRARY/p.json"), InlineData("import", "--db", "DB", "LIBRARY/nowhere")]
    [InlineData("import", "--db", "LIBRARY/molim.db", "LIBRARY"), InlineData("import", "--db", "LIBRARY/a/none.db", "LIBRARY"), InlineData("import", "--db", "LIBRARY/../none/molim.db", "LIBRARY")]
    [InlineData("movies", "LIBRARY", "--apply", "--plan", "LIBRARY/nowhere.json"), InlineData("movies", "LIBRARY", "--apply", "--log", "LIBRARY/log.jsonl")]
    public async Task Wrong_use_does_nothing_and_gives_exit_code_2(params string[] args)
    {
        Put("The.Matrix.1999/a.mkv");
        var before = Snapshot();
        Assert.Equal(2, await RunAsync([.. args.Select(a => a.Replace("LIBRARY", Library).Replace("DB", Database))]));
        Assert.StartsWith("ERROR: ", _errors.ToString());
        Assert.Equal("", _output.ToString());
        Assert.Equal(before, Snapshot());
        Assert.Equal([Library], Directory.GetFileSystemEntries(_root));
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task A_share_that_is_not_there_is_refused()
    {
        if (!OperatingSystem.IsWindows())
            return;
        // A share that cannot exist, and never a real drive.
        Assert.Equal(2, await RunAsync("movies", @"\\molim.invalid\share"));
        Assert.Contains("not connected", _errors.ToString());
        Assert.Empty(_http.Requests);
    }

    [Theory, InlineData("--help"), InlineData("help"), InlineData("movies", "--help"), InlineData("movies", "x", "--apply", "-h")]
    public async Task Help_explains_and_does_nothing(params string[] args)
    {
        Assert.Equal(0, await RunAsync(args));
        Assert.Contains("--apply", _output.ToString());
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Missing_keys_stop_before_any_change()
    {
        Put("The.Matrix.1999/a.mkv");
        _keys = new ApiKeys(OmdbKey, "");
        Assert.Equal(2, await RunAsync("movies", Library, "--apply"));
        Assert.Contains("Missing: TMDB_API_KEY.", _errors.ToString());
        Assert.True(Directory.Exists(Path.Combine(Library, "The.Matrix.1999")));
    }

    [Fact]
    public async Task Errors_never_show_the_keys()
    {
        Put("The.Matrix.1999/a.mkv");
        // Dispose checks all the output.
        _http = new FakeHttp(r => throw new HttpRequestException($"cannot reach {r.RequestUri} {Uri.UnescapeDataString(r.RequestUri!.ToString())}"));
        Assert.Equal(1, await RunAsync("movies", Library));
        Assert.Contains("***", _errors.ToString());
        _http = new FakeHttp(_ => FakeHttp.Json($$"""{"Response":"False","Error":"Invalid API key! {{OmdbKey}}"}""", HttpStatusCode.Unauthorized));
        Assert.Equal(1, await RunAsync("series", Library));
        _http = new FakeHttp(r => throw new InvalidOperationException($"unexpected {r.RequestUri}"));
        Assert.Equal(1, await RunAsync("movies", Library));
        Assert.Contains("unexpected InvalidOperationException", _errors.ToString());
        Assert.True(Directory.Exists(Path.Combine(Library, "The.Matrix.1999")));
    }

    [Fact]
    public async Task Import_fills_the_database_and_only_reads_the_library()
    {
        Put("a/Film data - Heat (1995).txt", "Heat (1995)\nMovieID:   tt0113277\nYear:      1995\n");
        var before = Snapshot();
        Assert.Equal(0, await RunAsync("import", "--db", Database, Library));
        Assert.Contains("Movies: 1 added, 0 updated, 0 unchanged, 0 kept", _output.ToString());
        Assert.Equal(0, await RunAsync("import", Library, "--db", Database));
        Assert.Contains("Movies: 0 added, 0 updated, 1 unchanged, 0 kept", _output.ToString());
        Assert.Equal(before, Snapshot());

        Put("b/Film data - Bad (1995).txt", "\0");
        Assert.Equal(1, await RunAsync("import", "--db", Database, Library));
        Assert.Contains("1 problems, not imported:", _output.ToString());
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Import_refuses_another_database()
    {
        using (var other = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            other.Open();
            using var command = other.CreateCommand();
            command.CommandText = "CREATE TABLE notes (x)";
            command.ExecuteNonQuery();
        }
        var before = File.ReadAllBytes(Database);
        Assert.Equal(2, await RunAsync("import", "--db", Database, Library));
        Assert.Contains("not a MoLiM library", _errors.ToString());
        Assert.Equal(before, File.ReadAllBytes(Database));
    }
}
