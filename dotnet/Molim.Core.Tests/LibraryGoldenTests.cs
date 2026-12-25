using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Molim.Store;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>
/// Compares the reading and the import of text files with the Python version, through the data that
/// dotnet/golden/make_library_golden.py made. Set MOLIM_LIBRARY_GOLDEN to use another file from that script.
/// </summary>
public sealed partial class LibraryGoldenTests : IDisposable
{
    private static readonly JsonNode Golden = JsonNode.Parse(File.ReadAllBytes(
        Environment.GetEnvironmentVariable("MOLIM_LIBRARY_GOLDEN") is { Length: > 0 } path
            ? path
            : Path.Combine(AppContext.BaseDirectory, "Golden", "library.json")))!;

    private static readonly string[] Tables =
    [
        "movies", "series", "seasons", "episodes", "people", "genres", "movie_people", "series_people", "movie_genres",
        "series_genres", "movie_box_office", "movie_files", "series_files",
    ];

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    private string Library => Path.Combine(_root, "library");
    private string Database => Path.Combine(_root, "molim.db");

    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ\z")]
    private static partial Regex Timestamp();

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        Directory.Delete(_root, recursive: true);
    }

    [Theory, InlineData(""), InlineData("hr-HR"), InlineData("tr-TR")]
    public void Reads_the_same_records(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        var differences = new List<string>();
        var records = Golden["records"]!.AsArray();
        foreach (var (i, item) in records.Index())
        {
            var folder = Path.Combine(_root, $"{i}", (string)item!["folder"]!);
            Write(folder, item["files"]!.AsObject());
            string actual;
            try
            {
                actual = TitleFileReader.Read(Path.Combine(folder, (string)item["file"]!)).ToPythonJson();
            }
            catch (TextFileException e)
            {
                actual = $"error: {e.Message}";
            }
            var expected = (string?)item["record"] ?? $"error: {item["error"]}";
            // Python reads the series, but its import then stops, because a season can be stored only once.
            if (item["files"]!.AsObject().Count(f => f.Key is "Season 2.txt" or "season 02.TXT") == 2)
                expected = $"error: {(actual.Contains("season 02.TXT") ? "season 02.TXT" : "Season 2.txt")}: a second file for season 2";
            if (actual != expected)
                differences.Add($"{item["folder"]}/{item["file"]}\n  Python: {expected}\n  C#:     {actual}");
        }
        Assert.True(differences.Count == 0, $"{differences.Count} of {records.Count} differ:\n{string.Join("\n", differences.Take(12))}");
    }

    [Theory, InlineData(""), InlineData("hr-HR")]
    public void Imports_give_the_same_database_after_every_step(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        using var store = new LibraryStore(Database);
        foreach (var step in Golden["steps"]!.AsArray())
        {
            Take(step!);
            var before = Snapshot();
            var report = LibraryImport.Run(store, step!["import"]!.AsArray().Select(f => Path.Combine(Library, (string)f!)));

            var name = (string)step["name"]!;
            Same(name + ", report", step["report"], Describe(report));
            foreach (var table in Tables)
                Same($"{name}, {table}", step["rows"]![table], Rows(store, table));
            Assert.Equal(before, Snapshot());
        }
    }

    [Fact]
    public void Continues_with_a_database_made_by_Python()
    {
        var steps = Golden["steps"]!.AsArray();
        File.WriteAllBytes(Database, Convert.FromBase64String((string)Golden["database"]!));
        Take(steps[0]!);
        using var store = new LibraryStore(Database);
        foreach (var table in new[] { "movie_files", "series_files" })
        {
            using var move = store.Connection.CreateCommand();
            move.CommandText = $"UPDATE {table} SET data_file = replace(data_file, 'X:\\library', $new), folder_path = replace(folder_path, 'X:\\library', $new)";
            move.Parameters.AddWithValue("$new", Library);
            move.ExecuteNonQuery();
        }

        // The same files again: nothing may change, not even the times.
        var before = Tables.Select(t => Rows(store, t, times: true).ToJsonString()).ToList();
        var report = LibraryImport.Run(store, [Library]);
        Assert.Equal([SaveOutcome.Unchanged], report.Movies.Keys);
        Assert.Equal([SaveOutcome.Unchanged], report.Series.Keys);
        Assert.Equal(0, report.RemovedLocations);
        Assert.Equal(before, Tables.Select(t => Rows(store, t, times: true).ToJsonString()));

        // And the next steps have the same results as in Python.
        foreach (var step in steps.Skip(1))
        {
            Take(step!);
            LibraryImport.Run(store, step!["import"]!.AsArray().Select(f => Path.Combine(Library, (string)f!)));
            foreach (var table in Tables)
                Same($"{step["name"]}, {table}", step["rows"]![table], Rows(store, table));
        }
    }

    [PythonFact]
    public void Python_continues_with_a_database_made_here()
    {
        Take(Golden["steps"]![0]!);
        using (var store = new LibraryStore(Database))
            LibraryImport.Run(store, [Library]);

        var start = new ProcessStartInfo(PythonFactAttribute.Python!) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { Path.Combine(PythonFactAttribute.Repository!, "dotnet", "golden", "check_database.py"), Database, Library })
            start.ArgumentList.Add(argument);
        using var python = Process.Start(start)!;
        var errors = python.StandardError.ReadToEndAsync();
        var output = python.StandardOutput.ReadToEnd();
        Assert.True(python.WaitForExit(60_000));
        Assert.Equal(("ok", ""), (output.Trim(), errors.Result));
    }

    // ----------------------------------------------------------------------- //

    private void Take(JsonNode step)
    {
        Directory.CreateDirectory(Library);
        Write(Library, step["write"]!.AsObject());
        foreach (var folder in step["remove"]!.AsArray())
            Directory.Delete(Path.Combine(Library, (string)folder!), recursive: true);
        foreach (var rename in step["rename"]!.AsArray())
            Directory.Move(Path.Combine(Library, (string)rename![0]!), Path.Combine(Library, (string)rename[1]!));
    }

    private static void Write(string folder, JsonObject files)
    {
        foreach (var (name, content) in files)
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Convert.FromBase64String((string)content!));
        }
    }

    /// <summary>
    /// Every path in the library with its time and content. The time is asked for each path, because the one in
    /// a folder listing can be out of date on Windows.
    /// </summary>
    private List<string> Snapshot() =>
        [.. Directory.EnumerateFileSystemEntries(Library, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(p => $"{p} {File.GetLastWriteTimeUtc(p).Ticks} {(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "")}")];

    private static void Same(string what, JsonNode? expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{what}\n  Python: {expected?.ToJsonString()}\n  C#:     {actual?.ToJsonString()}");

    private string Relative(string path) => Path.GetRelativePath(Library, path).Replace('\\', '/');

    private JsonObject Describe(ImportReport report)
    {
        static JsonObject Counts(Dictionary<SaveOutcome, int> counts) =>
            new(counts.Select(c => KeyValuePair.Create(c.Key.ToString().ToLowerInvariant(), (JsonNode?)c.Value)));
        return new JsonObject
        {
            ["files"] = report.Files,
            ["movies"] = Counts(report.Movies),
            ["series"] = Counts(report.Series),
            ["withoutId"] = new JsonArray([.. report.WithoutId.Select(p => (JsonNode)Relative(p))]),
            ["errors"] = new JsonArray([.. report.Errors.Select(e => new JsonArray(Relative(e.Path), e.Reason))]),
            ["removedLocations"] = report.RemovedLocations,
        };
    }

    private JsonArray Rows(LibraryStore store, string table, bool times = false)
    {
        using var command = store.Connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
        using var reader = command.ExecuteReader();
        var rows = new JsonArray();
        while (reader.Read())
        {
            var row = new JsonObject();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var column = reader.GetName(i);
                var value = reader.IsDBNull(i) ? null : reader.GetValue(i);
                if (column is "created_at" or "updated_at")
                {
                    Assert.Matches(Timestamp(), (string)value!);
                    if (!times)
                        continue;
                }
                row[column] = value switch
                {
                    null => null,
                    long number => number,
                    double number => PythonText.Format(number),
                    string text when column is "data_file" or "folder_path" => Relative(text) is var path && path == "." ? "" : path,
                    string text => text,
                    _ => throw new InvalidOperationException($"{table}.{column} has a {value.GetType()}"),
                };
            }
            rows.Add(row);
        }
        return rows;
    }
}

/// <summary>A test that needs the Python version; it is skipped where the repository has no .venv.</summary>
public sealed class PythonFactAttribute : FactAttribute
{
    public static string? Repository { get; } = FindRepository();
    public static string? Python { get; } = Repository is null ? null
        : new[] { Path.Combine(Repository, ".venv", "Scripts", "python.exe"), Path.Combine(Repository, ".venv", "bin", "python") }.FirstOrDefault(File.Exists);

    public PythonFactAttribute()
    {
        if (Python is null)
            Skip = "The Python version is not set up here (.venv).";
    }

    private static string? FindRepository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "molim_db")))
            folder = folder.Parent;
        return folder?.FullName;
    }
}
