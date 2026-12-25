using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Molim.Cli;
using Molim.Core.Lookup;
using Molim.Reports;
using Molim.Store;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>
/// Statistics, reports and search, on made-up libraries in temporary folders. Set MOLIM_REPORTS_GOLDEN to compare
/// with another file from dotnet/golden/make_reports_golden.py.
/// </summary>
public sealed class ReportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly StringWriter _output = new();
    private readonly StringWriter _errors = new();

    private string Library => Path.Combine(_root, "library");
    private string Database => Path.Combine(_root, "molim.db");

    public ReportTests() => Directory.CreateDirectory(Library);

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        Directory.Delete(_root, recursive: true);
    }

    // ----------------------------------------------------------------------- //
    // The same as Python
    // ----------------------------------------------------------------------- //

    [Theory, InlineData(""), InlineData("hr-HR"), InlineData("tr-TR")]
    public void Counts_the_same_as_Python(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        var golden = JsonNode.Parse(File.ReadAllBytes(Environment.GetEnvironmentVariable("MOLIM_REPORTS_GOLDEN") is { Length: > 0 } other
            ? other : Path.Combine(AppContext.BaseDirectory, "Golden", "reports.json")))!;
        foreach (var directory in golden["directories"]!.AsArray())
            Directory.CreateDirectory(Path.Combine(Library, (string)directory!));
        foreach (var (path, text) in golden["files"]!.AsObject())
            File.WriteAllBytes(Path.Combine(Library, path), Encoding.UTF8.GetBytes((string)text!));
        var titles = ReadLibrary();
        string In(string path) => Path.GetFullPath(Path.Combine(Library, path));

        var ratings = LibraryReports.Ratings(titles).Rows.ToDictionary(r => (string)r[0]!);
        var unprocessed = DiskReports.Unprocessed(Directory.GetDirectories(Library), Assert.Fail).Rows;
        foreach (var (name, expected) in golden["folders"]!.AsObject())
        {
            // 9+, 8+, 7+, 6+, below 6, not processed, without an id.
            var counts = expected!["counts"]!.AsArray().Select(n => (int)n!).ToArray();
            int Without(string reason) => unprocessed.Count(r => (string)r[0]! == In(name) && (string)r[2]! == reason);
            var row = ratings.GetValueOrDefault(In(name)) ?? [name, 0, 0, 0, 0, 0, 0, 0, 0];
            // A processed folder without its file is not in the database; Python counts it by its name, 7.1.
            var bands = row[1..6].Cast<int>().ToArray();
            bands[2] += Without("no data file");
            Assert.Equal<int>(counts, new[] { bands[0], bands[1], bands[2], bands[3], bands[4], Without("not processed"), Without("no data file") });

            var decades = LibraryReports.Decades(LibraryReports.Select(titles, folders: [In(name)])).Rows.ToDictionary(r => (string)r[0]!, r => (int)r[3]!);
            foreach (var (i, count) in expected["decades"]!.AsArray().Index())
                Assert.Equal((int)count! - (i == 8 ? Without("no data file") : 0), decades.GetValueOrDefault($"{1920 + 10 * i}s"));
        }

        foreach (var (field, actors) in new[] { ("directors", false), ("actors", true) })
        {
            var people = golden[field]!.AsObject();
            var without = new List<string>();
            var rows = LibraryReports.People(titles, actors, [.. people.Select(p => p.Key)], without: without.Add).Rows;
            Assert.Equal(people.Where(p => p.Value is null).Select(p => p.Key), without);
            Assert.Equal(people.Where(p => p.Value is not null).Select(p => (p.Key, Math.Round((double)p.Value!["average"]!, 2), (int)p.Value["titles"]!)).Order(),
                rows.Select(r => ((string)r[1]!, (double)r[2]!, (int)r[3]!)).Order());
        }

        foreach (var (genre, names) in golden["genres"]!.AsObject())
            Assert.Equal(names!.AsArray().Select(n => (string)n!).Order(StringComparer.Ordinal),
                LibraryReports.Search(titles, new SearchQuery { Genres = [genre], MinRating = 7 }).Rows.Select(r => (string)r[1]!).Order(StringComparer.Ordinal));

        var sizes = DiskReports.Sizes(titles, Assert.Fail).Rows.ToDictionary(r => (string)r[4]!, r => (long)r[1]!);
        // Python also measures the folder without a data file, which is empty.
        Assert.Equal(golden["sizes"]!.AsObject().Where(s => (long)s.Value! > 0).Select(s => (In(s.Key), (long)s.Value!)).Order(), sizes.Select(s => (s.Key, s.Value)).Order());
    }

    [Fact]
    public void Prefixes_are_checked_as_in_Python_and_also_a_missing_zzz()
    {
        var golden = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Golden", "reports.json")))!["wrong_prefixes"]!.AsObject();
        foreach (var (name, _) in golden)
            Directory.CreateDirectory(Path.Combine(Library, name));
        Directory.CreateDirectory(Path.Combine(Library, "_Not.Processed.2001"));
        Directory.CreateDirectory(Path.Combine(Library, "_Broken  (2001) IMDB-x.y Drama"));
        var before = Directory.GetDirectories(Library);
        var rows = DiskReports.Prefixes([Library], Assert.Fail).Rows.ToDictionary(r => (string)r[1]!);

        foreach (var (name, reported) in golden)
        {
            // Python says nothing about a title below 6 without a prefix.
            var missing = name.StartsWith("Film 5", StringComparison.Ordinal);
            Assert.False(missing && (bool)reported!);
            Assert.True(rows.ContainsKey(name) == ((bool)reported! || missing), name);
        }
        Assert.Equal(["none", "zzz_"], rows.Single(r => r.Key.StartsWith("Film 5", StringComparison.Ordinal)).Value[3..]);
        Assert.Equal([7.0, "zzz_", "_"], rows.Single(r => r.Key.StartsWith("zzz_Film 7.0", StringComparison.Ordinal)).Value[2..]);
        Assert.Equal("no rating in the name", rows.Single(r => r.Key.StartsWith("_Broken", StringComparison.Ordinal)).Value[4]);
        Assert.DoesNotContain("_Not.Processed.2001", rows.Keys);
        Assert.Equal(before, Directory.GetDirectories(Library));
    }

    // ----------------------------------------------------------------------- //
    // Reports
    // ----------------------------------------------------------------------- //

    private static LibraryTitle Movie(string name, double? rating = 7, int? year = 1995, string directors = "Ana Anić", string cast = "Ivo Ivić", string genres = "Drama", params string[] folders) => new()
    {
        Kind = TitleKind.Movie, Name = name, Rating = rating, Year = year, ImdbId = "tt0000001", Directors = Names(directors), Cast = Names(cast), Genres = Names(genres),
        Folders = folders.Length > 0 ? folders : [Path.Combine(Path.GetTempPath(), "films", name)],
    };

    private static string[] Names(string text) => text.Split(", ", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void People_are_compared_by_their_best_titles()
    {
        LibraryTitle[] titles =
        [
            .. Enumerable.Range(1, 11).Select(i => Movie($"Good {i}", i == 11 ? 5 : 8)), Movie("Bad", 4.9),
            Movie("One", 9, directors: "Joel Coen, Ethan Coen"), Movie("Unrated", null, directors: "Nobody"),
        ];
        object?[] First(Table table) => table.Rows[0];
        Assert.Equal([1, "Coen", 9.0, 1, "One"], First(LibraryReports.People(titles, false, ["Coen", "Ana"])));
        Assert.Equal([2, "Ana", 8.0, 11, "Good 1"], LibraryReports.People(titles, false, ["Coen", "Ana"]).Rows[1]);
        Assert.Equal(7.73, LibraryReports.People(titles, false, ["Ana"], best: null).Rows[0][2]);
        Assert.Equal(["Ana Anić"], LibraryReports.People(titles, false, null, least: 3).Rows.Select(r => r[1]));
        Assert.Equal(["Ethan Coen", "Joel Coen", "Ana Anić"], LibraryReports.People(titles, false, null).Rows.Select(r => r[1]));
        Assert.Equal(10, LibraryReports.People(titles, false, ["Ana"], showTitles: true).Rows.Count);
    }

    [Fact]
    public void Two_movies_with_one_name_are_two() =>
        Assert.Equal(2, LibraryReports.People([Movie("Heat", year: 1986), Movie("Heat", year: 1995)], false, ["Ana"]).Rows[0][3]);

    [Fact]
    public void Small_parts_do_not_count_for_an_actor_but_are_found()
    {
        LibraryTitle[] titles = [Movie("Big cast", cast: string.Join(", ", Enumerable.Range(100, 40).Select(i => $"Actor {i}")) + ", Late Arrival")];
        Assert.Empty(LibraryReports.People(titles, true, ["Late Arrival"]).Rows);
        Assert.DoesNotContain(LibraryReports.People(titles, true, null).Rows, r => (string)r[1]! == "Late Arrival");
        Assert.Single(LibraryReports.Search(titles, new SearchQuery { Actors = ["late arr"] }).Rows);
    }

    [Fact]
    public void Decades_have_no_gaps_and_no_limits()
    {
        var table = LibraryReports.Decades([Movie("a", year: 1899), Movie("b", year: 1921), Movie("c", year: 2031), Movie("d", year: null), Movie("e", year: 0)]);
        Assert.Equal(["1890s", "1900s", "1910s", "1920s"], table.Rows.Take(4).Select(r => r[0]));
        Assert.Equal(["unknown", 2, 0, 2], table.Rows[^1]);
        Assert.Equal(["TOTAL", 5, 0, 5], table.Total);
        Assert.Empty(LibraryReports.Decades([]).Rows);
    }

    [Fact]
    public void Folders_and_removed_titles_are_filtered()
    {
        var root = Path.Combine(Path.GetTempPath(), "films");
        LibraryTitle[] titles =
        [
            Movie("two places", folders: [Path.Combine(root, "A", "x"), Path.Combine(root, "B", "x")]), Movie("other", folders: Path.Combine(root, "A b", "y")),
            Movie("gone") with { Folders = [] },
        ];
        var inA = LibraryReports.Select(titles, folders: [Path.Combine(root, "a") + Path.DirectorySeparatorChar]);
        Assert.Equal([Path.Combine(root, "A", "x")], Assert.Single(inA).Folders);
        Assert.Equal(2, LibraryReports.Select(titles).Count);
        Assert.Equal(3, LibraryReports.Select(titles, removed: true).Count);
        Assert.Empty(LibraryReports.Select(titles, TitleKind.Series));

        // Twice in the folders, once in the total.
        var ratings = LibraryReports.Ratings(LibraryReports.Select(titles));
        Assert.Equal((3, 2), (ratings.Rows.Sum(r => (int)r[8]!), (int)ratings.Total![8]!));
    }

    [Theory]
    [InlineData("", 4), InlineData("director=ana", 3), InlineData("director=ana,director=mia", 1), InlineData("actor=ŽARKO", 1), InlineData("genre=dra,min=8", 1)]
    [InlineData("from=1990,to=1999", 2), InlineData("from=2000", 1), InlineData("title=ŠUM", 1), InlineData("min=7", 3), InlineData("genre=x", 0)]
    public void Search(string text, int found)
    {
        LibraryTitle[] titles =
        [
            Movie("Šuma", 8, 1995, "Ana Anić, Mia", "Žarko"), Movie("B", 7, 1990), Movie("C", null, null), Movie("D", 9, 2001, "Ivo", genres: "Comedy"),
        ];
        var terms = Names(text.Replace(",", ", ")).Select(t => t.Split('=')).ToLookup(t => t[0], t => t[1]);
        int? Year(string name) => terms[name].Select(t => (int?)int.Parse(t, CultureInfo.InvariantCulture)).SingleOrDefault();
        var table = LibraryReports.Search(titles, new SearchQuery
        {
            Directors = [.. terms["director"]], Actors = [.. terms["actor"]], Genres = [.. terms["genre"]], Title = terms["title"].SingleOrDefault(),
            MinRating = Year("min"), FromYear = Year("from"), ToYear = Year("to"),
        });
        Assert.Equal(found, table.Rows.Count);
        Assert.Equal(table.Rows.Select(r => r[0]).OrderByDescending(r => (double?)r), table.Rows.Select(r => r[0]));
    }

    [Fact]
    public void Sizes_include_the_inner_folders()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Library, "Film")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "a.mkv"), new byte[2_000_000]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "Subs")).FullName, "b.srt"), new byte[499]);
        var table = DiskReports.Sizes([Movie("Film", folders: folder), Movie("Same", folders: folder)], Assert.Fail, bigFile: 2_000_000);
        Assert.Equal([0.002, 2_000_499L, 2, 1, folder], Assert.Single(table.Rows));
        Assert.Equal([0.002, 2_000_499L, 2, 1, "TOTAL"], table.Total);
    }

    [Fact]
    public void Missing_data()
    {
        var rows = LibraryReports.Missing([
            Movie("full"), Movie("empty", null, null, "", "", "") with { ImdbId = null },
            Movie("series", directors: "") with { Kind = TitleKind.Series },
        ]).Rows;
        Assert.Equal("IMDb id, rating, year, genres, cast, directors", Assert.Single(rows)[3]);
    }

    // ----------------------------------------------------------------------- //
    // Output
    // ----------------------------------------------------------------------- //

    private static readonly Table Sample = new("Naslov", [new("name", 10), new("average"), new("year")],
        [["Žaba, \"x\"\u001b[2J", 7.5, 1995], ["A very long name 🎬", null, null]], ["TOTAL", 7.5, 2]);

    [Theory, InlineData(""), InlineData("hr-HR")]
    public void Formats(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        Assert.Equal("""
            Naslov

            name        average  year
            ----------  -------  ----
            Žaba, "...      7.5  1995
            A very ...
            ----------  -------  ----
            TOTAL           7.5     2

            """.ReplaceLineEndings("\n"), Sample.Format(TableFormat.Table));
        Assert.Equal("name,average,year\r\n\"Žaba, \"\"x\"\"\u001b[2J\",7.5,1995\r\nA very long name 🎬,,\r\n", Sample.Format(TableFormat.Csv));

        var ascii = Sample.Format(TableFormat.Json, ascii: true);
        Assert.True(Ascii.IsValid(ascii));
        foreach (var json in new[] { ascii, Sample.Format(TableFormat.Json) })
        {
            var parsed = JsonNode.Parse(json)!;
            Assert.Equal(("Žaba, \"x\"\u001b[2J", 7.5, 1995), ((string)parsed["rows"]![0]!["name"]!, (double)parsed["rows"]![0]!["average"]!, (int)parsed["rows"]![0]!["year"]!));
            Assert.Null(parsed["rows"]![1]!["year"]);
            Assert.Equal(2, (int)parsed["total"]!["year"]!);
        }
    }

    [Fact]
    public void A_title_cannot_control_the_console() =>
        Assert.DoesNotContain('\u001b', new Table("t", [new("name")], [["a\u001b[2Jb\nc"]]).Format(TableFormat.Table));

    // ----------------------------------------------------------------------- //
    // Settings and commands
    // ----------------------------------------------------------------------- //

    [Fact]
    public void The_example_settings_are_right()
    {
        if (!OperatingSystem.IsWindows() || PythonFactAttribute.Repository is not { } repository)
            return;
        var settings = ReportSettings.Load(Path.Combine(repository, "dotnet", "molim.settings.example.json"));
        Assert.Equal(2, settings.Group("Genres").Count);
        Assert.NotEmpty(settings.Actors);
        Assert.Contains("genres, decades", Assert.Throws<ReportException>(() => settings.Group("other")).Message);
    }

    [Theory]
    [InlineData(""), InlineData("[]"), InlineData("null"), InlineData("""{"director":["x"]}"""), InlineData("""{"directors":[""]}"""), InlineData("""{"directors":null}""")]
    [InlineData("""{"groups":{"a":["relative"]}}"""), InlineData("""{"groups":{"a":["C:relative"]}}""")]
    public void Wrong_settings_are_refused(string text)
    {
        var file = Path.Combine(_root, "settings.json");
        File.WriteAllText(file, text);
        Assert.Throws<ReportException>(() => ReportSettings.Load(file));
    }

    [Fact]
    public async Task Commands_only_read()
    {
        PutLibrary();
        var settings = PutSettings();
        var before = Snapshot();
        var database = File.ReadAllBytes(Database);
        string[][] commands =
        [
            ["stats", "ratings"], ["stats", "decades"], ["stats", "directors"], ["stats", "actors", "--titles", "--best", "all", "--least", "1"], ["stats", "missing", "--removed"],
            ["stats", "sizes"], ["search", "--director", "Ana", "--min-rating", "5.5", "--year", "1990-", "--limit", "1"], ["stats", "ratings", "--settings", settings, "--group", "main"],
            ["stats", "directors", "--settings", settings], ["search", "--year=-1999", "--format", "json"], ["stats", "ratings", "--folder", Library, "--kind", "movies", "--format", "csv"],
        ];
        foreach (var command in commands)
            Assert.Equal(0, await RunAsync([.. command, "--db", Database]));
        Assert.DoesNotContain("ERROR", _errors.ToString());
        Assert.Equal(0, await RunAsync("unprocessed", Path.Combine(Library, "main")));
        Assert.Equal(0, await RunAsync("unprocessed", "--settings", settings));
        Assert.Contains("not processed", _output.ToString());

        Assert.Equal(before, Snapshot());
        Assert.Equal(database, File.ReadAllBytes(Database));
        Assert.Equal([Library, Database, settings], Directory.GetFileSystemEntries(_root).OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal));
    }

    [Fact]
    public async Task People_come_from_the_settings_and_the_folders()
    {
        PutLibrary();
        Assert.Equal(0, await RunAsync("stats", "directors", "--db", Database, "--settings", PutSettings(), "--format", "json"));
        // "Mia Mijić" only has a folder of her own, "Ghost" has no titles.
        Assert.Equal(["Mia Mijić", "Ana"], JsonNode.Parse(_output.ToString())!["rows"]!.AsArray().Select(r => (string)r!["name"]!));
        Assert.Equal("No titles for Ghost" + Environment.NewLine, _errors.ToString());
    }

    [Theory, InlineData("csv"), InlineData("json"), InlineData("table")]
    public async Task A_result_can_be_saved_to_a_new_file(string format)
    {
        PutLibrary();
        var file = Path.Combine(_root, "result.txt");
        string[] args = ["search", "--db", Database, "--format", format, "--out", file];
        Assert.Equal(0, await RunAsync(args));
        Assert.Contains("Šuma", File.ReadAllText(file));
        Assert.Equal(format == "csv", File.ReadAllBytes(file).AsSpan().StartsWith(Encoding.UTF8.Preamble));

        var saved = File.ReadAllBytes(file);
        Assert.Equal(2, await RunAsync(args));
        Assert.Equal(saved, File.ReadAllBytes(file));
        Assert.Equal(2, await RunAsync("search", "--db", Database, "--out", Path.Combine(Library, "main", "_Šuma  (1995) IMDB-7.0 X", "result.txt")));
        Assert.Equal(2, await RunAsync("search", "--db", Database, "--out", Database));
    }

    [Fact]
    public async Task Folders_that_are_gone_are_reported()
    {
        PutLibrary();
        Directory.Move(Path.Combine(Library, "main"), Path.Combine(Library, "moved"));
        Assert.Equal(1, await RunAsync("stats", "sizes", "--db", Database));
        Assert.Contains("Not measured", _errors.ToString());
        Assert.Equal(1, await RunAsync("unprocessed", Path.Combine(Library, "main")));
        Assert.Contains("Not read", _errors.ToString());
    }

    [Theory]
    [InlineData("stats"), InlineData("stats", "other", "--db", "DB"), InlineData("stats", "ratings"), InlineData("search"), InlineData("search", "Heat", "--db", "DB"), InlineData("unprocessed")]
    [InlineData("stats", "ratings", "--db", "DB", "--apply"), InlineData("stats", "ratings", "--db", "DB", "--format", "xml"), InlineData("stats", "ratings", "--db", "DB", "--kind", "film")]
    [InlineData("stats", "ratings", "--db", "DB", "--group", "a"), InlineData("stats", "directors", "--db", "DB", "--best", "0"), InlineData("stats", "directors", "--db", "DB", "--least", "x")]
    [InlineData("search", "--db", "DB", "--min-rating", "7,5"), InlineData("search", "--db", "DB", "--min-rating", "11"), InlineData("search", "--db", "DB", "--year", "95")]
    [InlineData("search", "--db", "DB", "--year", "1999-1990"), InlineData("search", "--db", "DB", "--year=-"), InlineData("search", "--db", "DB", "--title", "a", "--title", "b")]
    [InlineData("search", "--db", "DB", "--removed", "--folder", "x"), InlineData("stats", "sizes", "--db", "DB", "--removed"), InlineData("unprocessed", "x", "--db", "DB")]
    [InlineData("search", "--db", "DB"), InlineData("search", "--db", "DB", "--settings", "DB")]
    public async Task Wrong_use_and_a_missing_database_make_nothing(params string[] args)
    {
        // DB does not exist: it must not be made.
        Assert.Equal(2, await RunAsync([.. args.Select(a => a == "DB" ? Database : a)]));
        Assert.StartsWith("ERROR: ", _errors.ToString());
        Assert.Equal("", _output.ToString());
        Assert.Equal([Library], Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task Another_file_is_refused_and_not_changed()
    {
        File.WriteAllText(Database, new string('x', 5000));
        Assert.Equal(2, await RunAsync("search", "--db", Database));
        File.WriteAllText(Database, "");
        Assert.Equal(2, await RunAsync("search", "--db", Database));
        Assert.Equal(0, new FileInfo(Database).Length);
    }

    // ----------------------------------------------------------------------- //

    private async Task<int> RunAsync(params string[] args)
    {
        using var lookups = new Lookups(() => throw new InvalidOperationException("reports need no keys"), Path.Combine(_root, "cache"));
        return await new Application(_output, _errors, lookups, Path.Combine(_root, "logs")).RunAsync(args);
    }

    private IReadOnlyList<LibraryTitle> ReadLibrary()
    {
        using (var store = new LibraryStore(Database))
            Assert.Empty(LibraryImport.Run(store, [Library]).Errors);
        return LibraryReader.Read(Database);
    }

    private void PutLibrary()
    {
        void Put(string folder, string name, double rating, string directors)
        {
            var path = Directory.CreateDirectory(Path.Combine(Library, folder)).FullName;
            File.WriteAllText(Path.Combine(path, $"Film data - {name} (1995).txt"), string.Create(CultureInfo.InvariantCulture,
                $"{name} (1995)\nMovieID:   tt000000{name.Length}\nYear:      1995\nRating:    {rating:0.0}\nGenres:    Drama, \nDirectors: {directors}\nCast:      Ivo Ivić, \n"));
        }
        Put("main/_Šuma  (1995) IMDB-7.0 X", "Šuma", 7, "Ana Anić");
        Put("others/Mia Mijić/__Žaba krekeće  (1995) IMDB-8.0 X", "Žaba krekeće", 8, "Mia Mijić");
        Directory.CreateDirectory(Path.Combine(Library, "main", "New.Film.2001"));
        ReadLibrary();
    }

    private string PutSettings()
    {
        var file = Path.Combine(_root, "settings.json");
        File.WriteAllText(file, new JsonObject
        {
            ["groups"] = new JsonObject { ["main"] = new JsonArray(Path.Combine(Library, "main")) },
            ["directors"] = new JsonArray("Ana", "Ghost"),
            ["directorFolders"] = new JsonArray(Path.Combine(Library, "others")),
        }.ToJsonString());
        return file;
    }

    private List<string> Snapshot() =>
        [.. Directory.EnumerateFileSystemEntries(Library, "*", SearchOption.AllDirectories).Append(Library).Order(StringComparer.Ordinal)
            .Select(p => $"{p} {File.GetLastWriteTimeUtc(p).Ticks} {(File.Exists(p) ? File.ReadAllText(p) : "")}")];
}
