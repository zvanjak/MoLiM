using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Molim.Core.Lookup;
using Molim.Processing;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>Processing of made-up libraries in temporary folders, with fixed answers in place of the lookups.</summary>
public sealed class ProcessingTests : IDisposable
{
    private const string Matrix = "__The Matrix  (1999) IMDB-8.7 Action,  CAST - Keanu Reeves,";
    private const string Heat = "__Heat  (1995) IMDB-8.7 Action,  CAST - Keanu Reeves,";

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly FakeLookup _lookup = new();

    private string Library => Path.Combine(_root, "library");
    private string Log => Path.Combine(_root, "log.jsonl");

    public ProcessingTests() => Directory.CreateDirectory(Library);

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        Directory.Delete(_root, recursive: true);
    }

    // ----------------------------------------------------------------------- //
    // The same as Python
    // ----------------------------------------------------------------------- //

    [Theory]
    [InlineData("movies", ""), InlineData("movies", "hr-HR"), InlineData("movies", "tr-TR")]
    [InlineData("series", ""), InlineData("series", "hr-HR"), InlineData("series", "tr-TR")]
    public async Task Previews_and_does_the_same_as_Python(string kind, string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        var golden = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Golden", "processing.json")))!;
        var item = golden[kind]!;
        foreach (var (path, content) in item["before"]!.AsObject())
        {
            if (content is null)
                Directory.CreateDirectory(Path.Combine(Library, path));
            else
                Put(path, Convert.FromBase64String((string)content!));
        }
        var lookup = new FakeLookup { Known = [] };
        foreach (var answer in item["lookups"]!.AsArray())
        {
            if (kind == "movies")
                lookup.Known.Add(GoldenTests.Movie(answer!["data"]!), (int)answer["year"]!);
            else
                lookup.Known.Add(GoldenTests.SeriesOf(answer!["data"]!), 0);
        }

        var time = new FixedTime(DateTimeOffset.Parse($"{golden["today"]}T12:00:00Z", CultureInfo.InvariantCulture));
        var plan = await new LibraryPlanner(lookup, time).PlanAsync(kind == "movies" ? LibraryKind.Movies : LibraryKind.Series, Library);
        // Python shows the space at the end of a new name, which Windows then drops.
        Assert.Equal(item["planned"]!.AsArray().Select(n => ((string)n!).TrimEnd(' ', '.')).Order(StringComparer.Ordinal),
            plan.Folders.Select(f => f.NewName).OfType<string>().Order(StringComparer.Ordinal));

        Assert.All(PlanApplier.Apply(plan, Log), r => Assert.Equal(ApplyOutcome.Done, r.Outcome));
        var after = Directory.EnumerateFileSystemEntries(Library, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(Library, p).Replace('\\', '/'), p => File.Exists(p) ? Convert.ToBase64String(File.ReadAllBytes(p)) : null);
        var expected = item["after"]!.AsObject().ToDictionary(p => p.Key, p => (string?)p.Value);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
        Assert.All(expected, p => Assert.Equal((p.Key, p.Value), (p.Key, after[p.Key])));
    }

    // ----------------------------------------------------------------------- //
    // Preview, apply, undo
    // ----------------------------------------------------------------------- //

    private void PutSample()
    {
        Put("The.Matrix.1999.1080p/matrix.mkv");
        Put("Heat.1995.mkv");
        Put("Heat.1995.srt");
        Put("Unknown.2001.mkv");
        Put("_Done  (1999) IMDB-7.5 Drama/a.mkv");
    }

    [Theory, InlineData(LibraryKind.Movies), InlineData(LibraryKind.Series)]
    public async Task Preview_changes_nothing(LibraryKind kind)
    {
        PutSample();
        var before = Snapshot();
        var plan = await PlanAsync(kind);
        Assert.Equal(before, Snapshot());
        Assert.Equal([Library], Directory.EnumerateFileSystemEntries(_root));
        Assert.Equal((2, 1), (plan.Folders.Count(f => f.Status == PlanStatus.Rename), plan.AlreadyProcessed));
    }

    [Fact]
    public async Task Apply_does_the_plan_without_another_lookup_and_the_log_undoes_it()
    {
        PutSample();
        var before = Tree();
        var plan = await PlanAsync();
        var lookups = _lookup.Calls;
        Assert.Equal(3, lookups);

        Assert.All(PlanApplier.Apply(plan, Log), r => Assert.Equal(ApplyOutcome.Done, r.Outcome));
        Assert.Equal(lookups, _lookup.Calls);
        Assert.Equal([
            "Unknown.2001/Unknown.2001.mkv", "_Done  (1999) IMDB-7.5 Drama/a.mkv",
            $"{Heat}/Film data - Heat (1995).txt", $"{Heat}/Heat.1995.mkv", $"{Heat}/Heat.1995.srt",
            $"{Matrix}/Film data - The Matrix (1999).txt", $"{Matrix}/matrix.mkv",
        ], Tree().Keys);

        Undo();
        Assert.Equal(before, Tree());
        Assert.Empty(Directory.GetDirectories(Library, "Heat*").Concat(Directory.GetDirectories(Library, "Unknown*")));
    }

    [Fact]
    public async Task Applying_twice_changes_nothing_the_second_time()
    {
        PutSample();
        var plan = await PlanAsync();
        PlanApplier.Apply(plan, Log);
        var after = Snapshot();
        Assert.All(PlanApplier.Apply(plan, Log + "2"), r => Assert.Equal(ApplyOutcome.Changed, r.Outcome));
        Assert.Equal(after, Snapshot());

        var again = await PlanAsync();
        Assert.Equal(["Unknown.2001"], again.Folders.Select(f => f.Name));
        Assert.Empty(PlanApplier.Apply(again, Log + "3"));
        Assert.False(File.Exists(Log + "3"));
        Assert.Equal(after, Snapshot());
    }

    [Fact]
    public async Task A_saved_plan_does_the_same()
    {
        PutSample();
        Put("Šešir 🎬 1976/a.mkv");
        var plan = await PlanAsync();
        var file = Path.Combine(_root, "plan.json");
        plan.Save(file);
        Assert.Throws<ProcessingException>(() => plan.Save(file));
        Assert.Throws<ProcessingException>(() => plan.Save(Path.Combine(Library, "plan.json")));

        var loaded = ProcessingPlan.Load(file);
        Assert.Equal(plan.Folders.Select(f => f.NewName), loaded.Folders.Select(f => f.NewName));
        Assert.Equal(plan.Folders.SelectMany(f => f.DataFiles), loaded.Folders.SelectMany(f => f.DataFiles));
        Assert.All(PlanApplier.Apply(loaded, Log), r => Assert.Equal(ApplyOutcome.Done, r.Outcome));
    }

    [Theory]
    [InlineData("NewName", @"..\\outside"), InlineData("NewName", ".."), InlineData("NewName", "C:x"), InlineData("NewName", "a/b")]
    [InlineData("Name", "..")]
    public async Task A_plan_that_leads_out_of_the_library_is_refused(string property, string value)
    {
        Put("The.Matrix.1999/a.mkv");
        var file = Path.Combine(_root, "plan.json");
        (await PlanAsync()).Save(file);
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        json["Folders"]![0]![property] = value;
        File.WriteAllText(file, json.ToJsonString());
        Assert.Contains("damaged", Assert.Throws<ProcessingException>(() => ProcessingPlan.Load(file)).Message);
    }

    [Theory, InlineData(""), InlineData("{}"), InlineData("not json"), InlineData("null"), InlineData("[]")]
    public void Other_files_are_no_plan(string text)
    {
        var file = Path.Combine(_root, "plan.json");
        File.WriteAllText(file, text);
        Assert.Throws<ProcessingException>(() => ProcessingPlan.Load(file));
    }

    // ----------------------------------------------------------------------- //
    // Names
    // ----------------------------------------------------------------------- //

    [Fact]
    public async Task Folders_that_would_get_the_same_name_do_not_meet()
    {
        Put("The.Matrix.1999.1080p/a.mkv");
        Put("The.Matrix.1999.720p/b.mkv");
        Put("The.Matrix.1999.x264.mkv");
        var plan = await PlanAsync();
        Assert.Equal([PlanStatus.Rename, PlanStatus.Blocked, PlanStatus.Blocked], plan.Folders.Select(f => f.Status));

        PlanApplier.Apply(plan, Log);
        // The loose file still gets its folder; nothing else is written into the folders that stay.
        Assert.Equal(["The.Matrix.1999.720p/b.mkv", "The.Matrix.1999.x264/The.Matrix.1999.x264.mkv", $"{Matrix}/Film data - The Matrix (1999).txt", $"{Matrix}/a.mkv"], Tree().Keys);
    }

    [Fact]
    public async Task An_existing_folder_is_never_merged_into()
    {
        Put($"{Matrix.ToUpperInvariant()}/old.mkv");
        Put("The.Matrix.1999/new.mkv");
        Put("Heat.1995/old.mkv");
        Put("Heat.1995.mkv");
        Put("Taken");
        Put("Taken.mkv");
        _lookup.NotFound.Add("Heat");
        var before = Snapshot();
        var plan = await PlanAsync();
        Assert.DoesNotContain(plan.Folders, f => f.ChangesSomething);
        Assert.Contains(plan.Folders, f => f.Name == "The.Matrix.1999" && f.Message!.Contains("another folder"));
        Assert.Contains(plan.Folders, f => f.Name == "Heat.1995.mkv" && f.Message!.Contains("stay loose"));
        Assert.Contains(plan.Folders, f => f.Name == "Taken.mkv" && f.Message!.Contains("stay loose"));
        Assert.Empty(PlanApplier.Apply(plan, Log));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task An_existing_data_file_is_not_overwritten()
    {
        Put("The.Matrix.1999/film DATA - the matrix (1999).txt");
        Assert.Contains("overwritten", Assert.Single((await PlanAsync()).Folders).Message);
    }

    [Fact]
    public async Task Characters_that_Windows_forbids_are_replaced()
    {
        _lookup.Leads = "Dwayne \"The Rock\" Johnson, A/B\\C|D, What? *<x>: y\t., ...";
        Put("The.Matrix.1999/a.mkv");
        var plan = await PlanAsync();
        var folder = Assert.Single(plan.Folders);
        Assert.Contains("forbids", folder.Message);
        Assert.Equal("__The Matrix  (1999) IMDB-8.7 Action,  CAST - Dwayne 'The Rock' Johnson, A-B-C-D, What x - y .,", folder.NewName);
        Assert.Equal(ApplyOutcome.Done, Assert.Single(PlanApplier.Apply(plan, Log)).Outcome);
        Assert.True(Directory.Exists(Path.Combine(Library, folder.NewName!)));
        // The text file keeps the real names.
        Assert.Contains("The Matrix (1999)", File.ReadAllText(Path.Combine(Library, folder.NewName!, "Film data - The Matrix (1999).txt")));
    }

    [Fact]
    public async Task A_name_that_is_too_long_is_reported()
    {
        _lookup.Leads = new string('x', 250);
        Put("The.Matrix.1999/a.mkv");
        var plan = await PlanAsync();
        Assert.Contains("longer than 255", Assert.Single(plan.Folders).Message);
        Assert.Empty(PlanApplier.Apply(plan, Log));
    }

    [Fact]
    public async Task Long_paths_work()
    {
        var library = Path.Combine(Library, new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(Path.Combine(library, "The.Matrix.1999"));
        File.WriteAllText(Path.Combine(library, "The.Matrix.1999", "a.mkv"), "x");
        File.WriteAllText(Path.Combine(library, "Heat.1995.mkv"), "x");
        var plan = await new LibraryPlanner(_lookup).PlanAsync(LibraryKind.Movies, library);
        Assert.All(plan.Folders, f => Assert.Contains("longer than 260", f.Message));
        Assert.All(PlanApplier.Apply(plan, Log), r => Assert.Equal(ApplyOutcome.Done, r.Outcome));
        Assert.True(File.Exists(Path.Combine(library, Matrix, "a.mkv")));
        Assert.True(File.Exists(Path.Combine(library, Heat, "Heat.1995.mkv")));
    }

    [Theory]
    [InlineData("Heat.1995.mkv", "Heat.1995", ".mkv"), InlineData(".mkv", ".mkv", ""), InlineData("...x", "...x", ""), InlineData("a.", "a", ".")]
    [InlineData("a", "a", ""), InlineData("..a.b", "..a", ".b"), InlineData("", "", "")]
    public void Splits_names_as_Python_does(string name, string stem, string extension) =>
        Assert.Equal((stem, extension), WindowsNames.Split(name));

    // ----------------------------------------------------------------------- //
    // Failures
    // ----------------------------------------------------------------------- //

    [Fact]
    public async Task A_file_in_use_fails_its_folder_only()
    {
        if (!OperatingSystem.IsWindows())
            return;
        PutSample();
        var plan = await PlanAsync();
        IReadOnlyList<AppliedFolder> results;
        using (new FileStream(Path.Combine(Library, "The.Matrix.1999.1080p", "matrix.mkv"), FileMode.Open, FileAccess.Read, FileShare.Read))
            results = PlanApplier.Apply(plan, Log);
        Assert.Equal(["The.Matrix.1999.1080p"], results.Where(r => r.Outcome == ApplyOutcome.Failed).Select(r => r.Plan.Name));
        // As it was, without the new text file, so that the next run finds it again.
        Assert.Equal(["matrix.mkv"], new DirectoryInfo(Path.Combine(Library, "The.Matrix.1999.1080p")).EnumerateFiles().Select(f => f.Name));
        Assert.True(Directory.Exists(Path.Combine(Library, Heat)));

        Undo();
        Assert.Equal(5, Tree().Count);
        Assert.Contains("Heat.1995.mkv", Tree().Keys);
        Assert.All(PlanApplier.Apply(await PlanAsync(), Log + "2"), r => Assert.Equal(ApplyOutcome.Done, r.Outcome));
    }

    [Fact]
    public async Task Loose_files_move_together_or_not_at_all()
    {
        if (!OperatingSystem.IsWindows())
            return;
        PutSample();
        var plan = await PlanAsync();
        var before = Tree();
        using (new FileStream(Path.Combine(Library, "Heat.1995.srt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Contains(PlanApplier.Apply(plan, Log), r => r is { Plan.Name: "Heat.1995", Outcome: ApplyOutcome.Failed });
        Assert.False(Directory.Exists(Path.Combine(Library, "Heat.1995")));
        Assert.True(File.Exists(Path.Combine(Library, "Heat.1995.mkv")));
        Undo();
        Assert.Equal(before, Tree());
    }

    [Theory]
    [InlineData("add"), InlineData("change"), InlineData("delete"), InlineData("deep"), InlineData("target"), InlineData("gone")]
    public async Task A_folder_that_changed_since_the_plan_is_left_alone(string change)
    {
        Put("The.Matrix.1999/a.mkv");
        Put("The.Matrix.1999/sub/b.mkv");
        Put("Heat.1995/a.mkv");
        var plan = await PlanAsync();
        var folder = Path.Combine(Library, "The.Matrix.1999");
        switch (change)
        {
            case "add": Put("The.Matrix.1999/new.srt"); break;
            case "change": Put("The.Matrix.1999/a.mkv", [1, 2, 3]); break;
            case "delete": File.Delete(Path.Combine(folder, "a.mkv")); break;
            case "deep": Put("The.Matrix.1999/sub/c.mkv"); break;
            case "target": Directory.CreateDirectory(Path.Combine(Library, Matrix)); break;
            case "gone": Directory.Move(folder, Path.Combine(_root, "elsewhere")); break;
        }
        var before = Directory.Exists(folder) ? Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories) : [];
        Assert.Equal([ApplyOutcome.Done, ApplyOutcome.Changed], PlanApplier.Apply(plan, Log).Select(r => r.Outcome));
        Assert.Equal(before, Directory.Exists(folder) ? Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories) : []);
    }

    [Theory, InlineData("Heat.1995.srt"), InlineData("Heat.1995.mkv")]
    public async Task Loose_files_that_changed_stay_loose(string file)
    {
        Put("Heat.1995.mkv");
        Put("Heat.1995.srt");
        var plan = await PlanAsync();
        Put(file, [1]);
        Assert.Equal(ApplyOutcome.Changed, Assert.Single(PlanApplier.Apply(plan, Log)).Outcome);
        Assert.Equal(["Heat.1995.mkv", "Heat.1995.srt"], Tree().Keys);
    }

    [Fact]
    public async Task Without_a_log_nothing_is_changed()
    {
        PutSample();
        var plan = await PlanAsync();
        var before = Snapshot();
        File.WriteAllText(Log, "an older log");
        Assert.Throws<ProcessingException>(() => PlanApplier.Apply(plan, Log));
        Assert.Throws<ProcessingException>(() => PlanApplier.Apply(plan, Path.Combine(Library, "log.jsonl")));
        Assert.Equal("an older log", File.ReadAllText(Log));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task Stopping_happens_between_folders()
    {
        PutSample();
        using var stop = new CancellationTokenSource();
        var results = PlanApplier.Apply(await PlanAsync(), Log, _ => stop.Cancel(), cancel: stop.Token);
        Assert.Equal(ApplyOutcome.Done, Assert.Single(results).Outcome);
    }

    [Fact]
    public async Task A_failed_lookup_does_not_stop_the_others()
    {
        PutSample();
        _lookup.Failing.Add("Heat");
        var plan = await PlanAsync();
        Assert.Equal("no answer", plan.Folders.Single(f => f.Name == "Heat.1995").Message);
        Assert.Contains(plan.Folders, f => f.NewName == Matrix);
    }

    [Theory]
    [InlineData(@"C:\"), InlineData("C:/"), InlineData("C:"), InlineData(@"C:\x\.."), InlineData(@"\\server\share"), InlineData(@"\\server\share\")]
    [InlineData("//server/share"), InlineData(@"\\server"), InlineData(@"\\server\share\x\.."), InlineData(@"\\?\C:\"), InlineData(@"\\?\UNC\server\share"), InlineData(@"\\.\C:\")]
    [InlineData(@"\"), InlineData(@"\Movies"), InlineData("C:Movies"), InlineData(""), InlineData(" ")]
    public void Roots_and_unclear_paths_are_refused(string folder)
    {
        // Only the check of the text: if it ever fails, no test may reach a real drive.
        if (OperatingSystem.IsWindows())
            Assert.Throws<ProcessingException>(() => LibraryFolder.FullPath(folder));
    }

    [Theory]
    [InlineData(@"\\server\share", true), InlineData(@"\\server\share\", true), InlineData(@"\\server\share\Movies", false), InlineData(@"Z:\", true), InlineData(@"Z:\Movies", false)]
    public void Knows_a_root(string path, bool root)
    {
        if (OperatingSystem.IsWindows())
            Assert.Equal(root, LibraryFolder.IsRoot(path));
    }

    [Fact]
    public async Task A_missing_folder_is_refused() =>
        await Assert.ThrowsAsync<ProcessingException>(() => new LibraryPlanner(_lookup).PlanAsync(LibraryKind.Movies, Path.Combine(_root, "nowhere")));

    [Fact]
    public async Task Links_are_not_processed()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        var link = Path.Combine(Library, "The.Matrix.1999");
        using (var make = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, other]) { RedirectStandardOutput = true })!)
            make.WaitForExit();
        try
        {
            Assert.Equal(PlanStatus.Blocked, Assert.Single((await PlanAsync()).Folders).Status);
            Assert.Equal(0, _lookup.Calls);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    // ----------------------------------------------------------------------- //

    private Task<ProcessingPlan> PlanAsync(LibraryKind kind = LibraryKind.Movies) => new LibraryPlanner(_lookup).PlanAsync(kind, Library);

    private void Put(string path, byte[]? content = null)
    {
        var full = Path.Combine(Library, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content ?? System.Text.Encoding.UTF8.GetBytes(path));
    }

    /// <summary>The files with their contents, in order.</summary>
    private SortedDictionary<string, string> Tree() => new(
        Directory.EnumerateFiles(Library, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(Library, p).Replace('\\', '/'), p => Convert.ToHexString(File.ReadAllBytes(p))), StringComparer.Ordinal);

    /// <summary>Everything, with times.</summary>
    private List<string> Snapshot() =>
        [.. Directory.EnumerateFileSystemEntries(Library, "*", SearchOption.AllDirectories).Append(Library).Order(StringComparer.Ordinal)
            .Select(p => $"{p} {File.GetLastWriteTimeUtc(p).Ticks} {(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "")}")];

    /// <summary>Undoes a run with nothing but its log, as ChangeLog describes it.</summary>
    private void Undo()
    {
        var lines = File.ReadAllLines(Log).Select(l => JsonNode.Parse(l)!).ToList();
        var failed = lines.Where(l => l["failed"] is not null || l["undone"] is not null).Select(l => (int)l["id"]!).ToHashSet();
        foreach (var line in lines.Where(l => l["action"] is not null && !failed.Contains((int)l["id"]!)).Reverse())
        {
            string? Value(string name) => (string?)line[name];
            switch (Value("action"))
            {
                case "rename": Directory.Move(Value("to")!, Value("from")!); break;
                case "move": File.Move(Value("to")!, Value("from")!); break;
                case "write": File.Delete(Value("path")!); break;
                case "create": Directory.Delete(Value("path")!); break;
            }
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}

/// <summary>Fixed answers for titles. Without a list of known titles, it knows every one but "Unknown".</summary>
internal sealed class FakeLookup : ITitleLookup
{
    public Dictionary<TitleData, int>? Known { get; init; }
    public HashSet<string> NotFound { get; } = ["Unknown"];
    public HashSet<string> Failing { get; } = [];
    public string Leads { get; set; } = "Keanu Reeves, ";
    public int Calls { get; private set; }

    public Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default) => Task.FromResult(
        Find(title, year) ?? (Knows(title) ? new MovieData { Name = title, Year = year, Rating = 8.7, Genres = "Action, ", CastLeads = Leads } : null));

    public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => Task.FromResult(
        (SeriesData?)Known?.Keys.FirstOrDefault(k => k.Name == title)
        ?? (Knows(title) ? new SeriesData { Name = title, Year = 2008, SeasonCount = 5, Rating = 9.5, Genres = "Crime, ", CastLeads = Leads } : null));

    /// <summary>What a refresh finds, by IMDb id.</summary>
    public Dictionary<string, TitleData> ById { get; } = [];

    public Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default) => Task.FromResult(ById.GetValueOrDefault(imdbId) as MovieData);

    public Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default) => Task.FromResult(ById.GetValueOrDefault(imdbId) as SeriesData);

    private MovieData? Find(string title, int year) => (MovieData?)Known?.FirstOrDefault(k => k.Key.Name == title && k.Value == year).Key;

    private bool Knows(string title)
    {
        Calls++;
        if (Failing.Contains(title))
            throw new LookupNotFoundException("no answer");
        return Known is null && !NotFound.Contains(title);
    }
}
