using System.Text;
using Molim.Core.Lookup;
using Molim.Processing;
using Molim.Reports;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>Prefixes, missing ids and refresh, with made-up libraries in temporary folders and a fake lookup.</summary>
public sealed class UpdateTests : IDisposable
{
    private const string Heat = "__Heat  (1995) IMDB-8.3 Crime,  CAST - Al Primjer,";
    private const string HeatFile = "Film data - Heat (1995).txt";
    private static readonly DateOnly Old = new(2024, 1, 2);

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly FakeLookup _lookup = new() { Known = [] };
    private Action<LookupException> _failed = _ => { };

    private string Films => Path.Combine(_root, "Films");
    private string Data => Path.Combine(_root, "data");
    private string Logs => Path.Combine(Data, "logs");

    public UpdateTests() => Directory.CreateDirectory(Films);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // ----------------------------------------------------------------------- //
    // Made-up titles

    private static MovieData Movie(string name = "Heat", int year = 1995, double rating = 8.3, long votes = 1000, string id = "tt0113277") => new()
    {
        Name = name, ImdbName = name, Year = year, Rating = rating, Votes = votes, ImdbId = id, Genres = "Crime, ", CastLeads = "Al Primjer, ", CastComplete = "Al Primjer, Đuro Uzorak, ",
        Directors = "Ana Primjer", Plot = "A plot.", Runtime = "170", Released = "15 Dec 1995", BoxOffice = "$1,000",
    };

    private static SeriesData Series(int seasons = 2, double rating = 8.4, double episode = 7.5) => new()
    {
        Name = "Pošta", ImdbName = "Pošta", Year = 2018, SeasonCount = seasons, Rating = rating, Votes = 50, ImdbId = "tt7000001", Genres = "Drama, ", CastLeads = "Mia Uzorak, ", CastComplete = "Mia Uzorak, ", Plot = "P",
        Seasons = [.. Enumerable.Range(1, seasons).Select(n => new SeasonData { Number = n, EpisodeCount = 1, Episodes = [new EpisodeData { Number = 1, Title = "Žuta", Rating = episode, Year = 2018 }] })],
    };

    private string Folder(string name)
    {
        var path = Directory.CreateDirectory(Path.Combine(Films, name)).FullName;
        File.WriteAllText(Path.Combine(path, "video.mkv"), "video of " + Path.GetFileName(name));
        return path;
    }

    /// <summary>A title with its text file, as MoLiM wrote it some time ago.</summary>
    private string Put(TitleData data, string group = "", string? name = null, DateOnly? saved = null)
    {
        var parent = Path.Combine(Films, group);
        name ??= (data is SeriesData s ? FolderNames.ForSeries(s) : FolderNames.ForMovie((MovieData)data)).TrimEnd();
        var path = Folder(Path.Combine(group, name));
        if (data is SeriesData series)
            TitleFiles.WriteSeries(series, parent, name, saved ?? Old);
        else
            TitleFiles.WriteMovie((MovieData)data, parent, name, saved ?? Old);
        foreach (var file in Directory.GetFiles(path, "*.txt"))
            File.SetLastWriteTimeUtc(file, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        return path;
    }

    /// <summary>Every folder, and every file with its bytes and its time.</summary>
    private string[] Tree() => [.. Directory.EnumerateFileSystemEntries(Films, "*", SearchOption.AllDirectories)
        .Select(p => $"{Path.GetRelativePath(Films, p)}|{(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) + "|" + File.GetLastWriteTimeUtc(p).Ticks : "")}").Order(StringComparer.Ordinal)];

    private string[] Names(string group = "") => [.. Directory.GetDirectories(Path.Combine(Films, group)).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

    // ----------------------------------------------------------------------- //

    private UpdatePlanner Planner => new(failed =>
    {
        _failed = failed;
        return new Failing(this);
    }) { Pace = TimeSpan.Zero };

    /// <summary>Runs before each lookup; can report failures.</summary>
    private Action<string> BeforeLookup { get; set; } = _ => { };

    private int _lookups;

    private sealed class Failing(UpdateTests test) : ITitleLookup
    {
        private T Say<T>(string what, T answer)
        {
            test._lookups++;
            test.BeforeLookup(what);
            return answer;
        }

        public Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default) => Say(title, test._lookup.FindMovieAsync(title, year, cancel));
        public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => Say(title, test._lookup.FindSeriesAsync(title, cancel));
        public Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default) => Say(imdbId, test._lookup.RefreshMovieAsync(imdbId, name, cancel));
        public Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default) => Say(imdbId, test._lookup.RefreshSeriesAsync(imdbId, name, cancel));
    }

    private Task<UpdatePlan> PlanAsync(UpdateKind kind, int? months = null, CancellationToken cancel = default) =>
        Planner.PlanAsync(UpdateScope.In(kind, Films) with { OlderThanMonths = months }, cancel: cancel);

    private string NewLog(UpdateKind kind)
    {
        Thread.Sleep(2); // Each log needs its own name.
        return Path.Combine(Logs, PlanApplier.LogName(kind, DateTimeOffset.Now));
    }

    private IReadOnlyList<AppliedUpdate> Apply(UpdatePlan plan, CancellationToken cancel = default, Action<AppliedUpdate>? report = null) =>
        PlanApplier.Apply(plan, NewLog(plan.Kind), report, cancel: cancel);

    private void ApplyAll(UpdatePlan plan) => Assert.All(Apply(plan), r => Assert.Equal((ApplyOutcome.Done, null), (r.Outcome, r.Message)));

    private string LastLog => Directory.GetFiles(Logs, "*.jsonl").Order(StringComparer.Ordinal).Last();

    private void UndoRun() => Assert.All(ChangeUndoer.UndoAll(ChangeUndoer.PrepareAll(LastLog)), r => Assert.Null(r.Problem));

    [Fact]
    public async Task The_question_for_a_whole_drive_says_so_with_the_number_of_titles()
    {
        Folder("Heat  (1995) IMDB-8.3 Crime");
        Folder("__Ronin  (1998) IMDB-8.0 Crime");
        Molim.Core.Roots.ForTest.Value = new() { Root = Films };
        var update = new UpdateViewModel(UpdateKind.Prefixes, Films, "All", c => UpdateScope.In(UpdateKind.Prefixes, Films, cancel: c), new Source(this), null!, Logs) { IsWholeDrive = true };
        await update.Pending;
        Assert.Contains("covers the whole drive", update.Question);
        Assert.Contains("found 2 titles", update.Question);
        Assert.Contains("Rename 1 folder", update.Question);
    }

    // ----------------------------------------------------------------------- //
    // Prefixes

    [Theory]
    [InlineData("Heat  (1995) IMDB-8.3 Crime", "__Heat  (1995) IMDB-8.3 Crime")]
    [InlineData("zzz_Heat  (1995) IMDB-7.0 Crime", "_Heat  (1995) IMDB-7.0 Crime")]
    [InlineData("_Heat  (1995) IMDB-9.0 Crime", "___Heat  (1995) IMDB-9.0 Crime")]
    [InlineData("__Heat  (1995) IMDB-6.4 Crime", "Heat  (1995) IMDB-6.4 Crime")]
    [InlineData("Heat  (1995) IMDB-5.9 Crime", "zzz_Heat  (1995) IMDB-5.9 Crime")]
    [InlineData("_Heat  (1995) IMDB-10.0 Crime", "___Heat  (1995) IMDB-10.0 Crime")]
    [InlineData("zebra_z  (1995) IMDB-7.4 Crime", "_zebra_z  (1995) IMDB-7.4 Crime")]
    public async Task Only_the_prefix_changes(string name, string expected)
    {
        Folder(name);
        var before = Tree();
        var plan = await PlanAsync(UpdateKind.Prefixes);
        Assert.Equal(before, Tree());
        ApplyAll(plan);
        Assert.Equal([expected], Names());
        Assert.Equal("video of " + name, File.ReadAllText(Path.Combine(Films, expected, "video.mkv")));
        // The second time there is nothing to do.
        plan = await PlanAsync(UpdateKind.Prefixes);
        Assert.Equal((0, 1), (plan.Titles.Count, plan.UpToDate));
        UndoRun();
        Assert.Equal(before, Tree());
        Assert.Equal(0, _lookups);
    }

    [Fact]
    public async Task Prefixes_are_fixed_in_groups_too_and_never_over_another_folder()
    {
        Folder(@"_1990's\Ronin  (1998) IMDB-7.2 Drama");
        Folder("Taken  (2008) IMDB-7.7 Drama");
        Folder("_Taken  (2008) IMDB-7.7 Drama");
        Folder("No rating  (2008) IMDB- Drama");
        Folder("Not.yet.2001");
        var plan = await PlanAsync(UpdateKind.Prefixes);
        Assert.Equal([@"_1990's\Ronin  (1998) IMDB-7.2 Drama"], plan.Titles.Where(t => t.Status == UpdateStatus.Ready).Select(t => t.Folder));
        Assert.Contains("another folder", plan.Titles.Single(t => t.Name.StartsWith("Taken", StringComparison.Ordinal)).Message);
        Assert.Contains("no rating", plan.Titles.Single(t => t.Name.StartsWith("No rating", StringComparison.Ordinal)).Message);
        ApplyAll(plan);
        Assert.Equal(["_Ronin  (1998) IMDB-7.2 Drama"], Names("_1990's"));
        Assert.True(Directory.Exists(Path.Combine(Films, "Taken  (2008) IMDB-7.7 Drama")));
    }

    [Fact]
    public async Task A_file_in_use_stops_only_its_own_title()
    {
        if (!OperatingSystem.IsWindows())
            return;
        foreach (var name in new[] { "A  (2001) IMDB-7.1 Drama", "B  (2001) IMDB-7.1 Drama", "C  (2001) IMDB-7.1 Drama" })
            Folder(name);
        var before = Tree();
        var plan = await PlanAsync(UpdateKind.Prefixes);
        using (File.Open(Path.Combine(Films, "B  (2001) IMDB-7.1 Drama", "video.mkv"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal([ApplyOutcome.Done, ApplyOutcome.Failed, ApplyOutcome.Done], Apply(plan).Select(r => r.Outcome));
        Assert.Equal(["B  (2001) IMDB-7.1 Drama", "_A  (2001) IMDB-7.1 Drama", "_C  (2001) IMDB-7.1 Drama"], Names());

        // The same for undo.
        var undo = ChangeUndoer.PrepareAll(LastLog);
        using (File.Open(Path.Combine(Films, "_A  (2001) IMDB-7.1 Drama", "video.mkv"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Contains("in use", Assert.Single(ChangeUndoer.UndoAll(undo), r => r.Problem is not null).Problem);
            Assert.Contains("in use", Assert.Single(ChangeUndoer.PrepareAll(LastLog).Problems).Reason);
        }
        UndoRun();
        Assert.Equal(before, Tree());
        Assert.Contains("already undone", Assert.Throws<ProcessingException>(() => ChangeUndoer.PrepareAll(LastLog)).Message);
    }

    [Fact]
    public async Task Stopped_halfway_leaves_whole_titles()
    {
        for (var i = 0; i < 5; i++)
            Folder($"T{i}  (2001) IMDB-7.1 Drama");
        var before = Tree();
        using var stop = new CancellationTokenSource();
        var done = 0;
        var results = Apply(await PlanAsync(UpdateKind.Prefixes), stop.Token, _ =>
        {
            if (++done == 2)
                stop.Cancel();
        });
        Assert.Equal((2, 2), (results.Count, Names().Count(n => n.StartsWith('_'))));
        UndoRun();
        Assert.Equal(before, Tree());
    }

    // ----------------------------------------------------------------------- //
    // Refresh

    [Fact]
    public async Task A_refresh_writes_the_new_data_and_the_new_rating_in_the_name()
    {
        var path = Put(Movie());
        _lookup.ById["tt0113277"] = Movie(rating: 7.9, votes: 2000);
        var before = Tree();
        var plan = await PlanAsync(UpdateKind.Refresh);
        Assert.Equal(before, Tree());
        var title = Assert.Single(plan.Titles);
        Assert.Equal((8.3, 7.9, 1000L, 2000L), (title.OldRating, title.NewRating, title.OldVotes, title.NewVotes));
        Assert.Equal("_Heat  (1995) IMDB-7.9 Crime,  CAST - Al Primjer,", title.NewName);

        // Exactly the plan, without another lookup, also after it was saved.
        plan.Save(Path.Combine(_root, "plan.json"));
        _lookup.ById.Clear();
        ApplyAll(UpdatePlan.Load(Path.Combine(_root, "plan.json")));
        var text = File.ReadAllText(Path.Combine(Films, title.NewName!, HeatFile));
        Assert.Contains("Rating:    7.9\r\n", text);
        Assert.Contains("Votes:     2000\r\n", text);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Films, title.NewName!)).Length);

        var change = Assert.Single(ChangeHistory.Read(Logs));
        Assert.Equal((true, false, "Heat"), (change.IsRenamed, change.IsUndone, change.Title));
        var undo = ChangeUndoer.Prepare(change);
        Assert.Contains(undo.Steps, s => s.Contains(HeatFile));
        ChangeUndoer.Undo(undo);
        Assert.Equal(before, Tree());
        Assert.True(Assert.Single(ChangeHistory.Read(Logs)).IsUndone);
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public async Task A_refresh_can_keep_the_name_and_undo_restores_old_bytes()
    {
        var path = Put(Movie());
        // As an old version wrote it: cp1252, an id without "tt", and only LF.
        var old = Encoding.Latin1.GetBytes("Heat (1995)\nMovieID:   113277\nTitle:     Heat\nYear:      1995\nRating:    8.3\nVotes:     1000\nGenres:    Crime, \nDirectors: Fran\u00e7ois\nCast:      Al, \nPlot:      One.\nTwo.\nSaved on:  2020-01-01");
        File.WriteAllBytes(Path.Combine(path, HeatFile), old);
        var before = Tree();
        var found = Movie(rating: 7.9);
        found.Directors = "";
        _lookup.ById["tt0113277"] = found;
        var plan = await PlanAsync(UpdateKind.Refresh);
        ApplyAll(plan with { Titles = [.. plan.Titles.Select(t => t.KeepName())] });
        Assert.Equal([Heat], Names());
        // What the services do not know stays.
        Assert.Contains("Directors: François\r\n", File.ReadAllText(Path.Combine(path, HeatFile)));

        // A change of a text file alone is a change that can be undone.
        var change = Assert.Single(ChangeHistory.Read(Logs));
        Assert.False(change.IsRenamed);
        ChangeUndoer.Undo(ChangeUndoer.Prepare(change));
        Assert.Equal(before, Tree());
        Assert.True(Assert.Single(ChangeHistory.Read(Logs)).IsUndone);
    }

    [Fact]
    public async Task Series_are_refreshed_with_their_seasons()
    {
        var path = Put(Series());
        // The first season is better than what will be found, and the second one is not.
        File.WriteAllText(Path.Combine(path, "Season 1.txt"), File.ReadAllText(Path.Combine(path, "Season 1.txt")) + "\r\nEpisode   : Extra\r\nRating    : 8.0\r\n");
        var before = Tree();
        _lookup.ById["tt7000001"] = Series(seasons: 3, rating: 9.1, episode: 8.8);
        var plan = await PlanAsync(UpdateKind.Refresh);
        var title = Assert.Single(plan.Titles);
        Assert.Equal(["Series data - Pošta (2018).txt", "Season 2.txt", "Season 3.txt"], title.Files.Select(f => f.Name));
        Assert.StartsWith("___Pošta  (2018, 2 seasons) IMDB-9.1", title.NewName);
        Assert.Contains("Season 1.txt stays", title.Message);
        Assert.Contains("there are 3", title.Message);
        ApplyAll(plan);
        Assert.Contains("8.8", File.ReadAllText(Path.Combine(Films, title.NewName!, "Season 2.txt")));
        UndoRun();
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task The_age_limits_a_refresh_and_a_second_run_finds_nothing()
    {
        Put(Movie("Old", id: "tt1"));
        Put(Movie("Older", id: "tt2"), saved: new(2020, 1, 1));
        Put(Movie("New", id: "tt3"), saved: DateOnly.FromDateTime(DateTime.Now));
        foreach (var (name, id) in new[] { ("Old", "tt1"), ("Older", "tt2"), ("New", "tt3") })
            _lookup.ById[ImdbId.Normalize(id)!] = Movie(name, rating: 8.4, id: id);
        var order = new List<string>();
        BeforeLookup = order.Add!;
        var plan = await PlanAsync(UpdateKind.Refresh, months: 6);
        Assert.Equal((2, 1), (plan.Titles.Count, plan.UpToDate));
        // The oldest first.
        Assert.Equal([ImdbId.Normalize("tt2")!, ImdbId.Normalize("tt1")!], order);
        ApplyAll(plan);
        plan = await PlanAsync(UpdateKind.Refresh, months: 6);
        Assert.Equal((0, 3, 2), (plan.Titles.Count, plan.UpToDate, _lookups));
        Assert.Empty(PlanApplier.Apply(plan, NewLog(UpdateKind.Refresh)));
    }

    [Theory]
    [InlineData("nothing", "nothing was found")]
    [InlineData("no rating", "without a rating")]
    [InlineData("no cast", "without the cast")]
    [InlineData("service", "did not get through")]
    [InlineData("season", "without all its seasons")]
    [InlineData("unknown line", "does not know")]
    [InlineData("two files", "2 text files")]
    [InlineData("no id", "no IMDb id")]
    [InlineData("binary", "cannot be read")]
    public async Task Good_data_is_never_replaced_with_worse(string what, string message)
    {
        var path = Put(what == "season" ? Series() : Movie());
        var file = Directory.GetFiles(path, "*data*.txt").Single();
        TitleData? found = what == "season" ? Series() : Movie(rating: 9.9);
        switch (what)
        {
            case "nothing": found = null; break;
            case "no rating": found.Rating = 0; break;
            case "no cast": found.CastComplete = ""; break;
            case "service": BeforeLookup = _ => _failed(new LookupException("TMDb does not answer")); break;
            case "season": ((SeriesData)found).Seasons.RemoveAt(1); break;
            case "unknown line": File.WriteAllText(file, File.ReadAllText(file).Replace("Genres:", "My notes: good\r\nGenres:")); break;
            case "two files": File.WriteAllText(Path.Combine(path, "Film data - Other (1995).txt"), "x"); break;
            case "no id": File.WriteAllText(file, File.ReadAllText(file).Replace("tt0113277", "0")); break;
            case "binary": File.WriteAllBytes(file, [1, 0, 2]); break;
        }
        if (found is not null)
            _lookup.ById[found.ImdbId] = found;
        var before = Tree();
        var plan = await PlanAsync(UpdateKind.Refresh);
        var title = Assert.Single(plan.Titles);
        Assert.Equal(UpdateStatus.Skipped, title.Status);
        Assert.Contains(message, title.Message);
        Assert.Empty(Apply(plan));
        Assert.Equal(before, Tree());
        Assert.False(Directory.Exists(Logs));
    }

    [Fact]
    public async Task What_somebody_added_stays()
    {
        var path = Put(Movie());
        var file = Path.Combine(path, HeatFile);
        File.AppendAllText(file, "\r\n\r\nWatched with Đuro, 5 stars");
        _lookup.ById["tt0113277"] = Movie(votes: 5000);
        ApplyAll(await PlanAsync(UpdateKind.Refresh));
        Assert.EndsWith("\r\n\r\nWatched with Đuro, 5 stars", File.ReadAllText(file));
        Assert.Contains("5000", File.ReadAllText(file));
    }

    [Fact]
    public async Task An_id_of_another_title_is_doubtful()
    {
        Put(Movie());
        _lookup.ById["tt0113277"] = Movie("Something else", 2010);
        var plan = await PlanAsync(UpdateKind.Refresh);
        Assert.Equal(UpdateStatus.Doubtful, Assert.Single(plan.Titles).Status);
        Assert.Empty(Apply(plan));
    }

    [Fact]
    public async Task The_daily_limit_ends_a_run_and_the_next_one_goes_on()
    {
        for (var i = 1; i <= 5; i++)
        {
            Put(Movie($"T{i}", id: $"tt000000{i}"));
            _lookup.ById[$"tt000000{i}"] = Movie($"T{i}", rating: 8.4, id: $"tt000000{i}");
        }
        BeforeLookup = _ =>
        {
            if (_lookups == 3)
                _failed(new LookupLimitException("The daily limit is reached."));
        };
        var plan = await PlanAsync(UpdateKind.Refresh, months: 1);
        Assert.Equal((2, 3), (plan.Titles.Count, plan.NotLookedUp));
        Assert.Contains("daily limit", plan.Stopped);
        Assert.Equal(3, _lookups);
        ApplyAll(plan);
        plan = await PlanAsync(UpdateKind.Refresh, months: 1);
        Assert.Equal((3, 0, 2, null), (plan.Titles.Count, plan.NotLookedUp, plan.UpToDate, plan.Stopped));
    }

    [Fact]
    public async Task Without_a_connection_it_does_not_ask_for_every_title()
    {
        for (var i = 1; i <= 9; i++)
            Put(Movie($"T{i}", id: $"tt000000{i}"));
        BeforeLookup = _ => _failed(new LookupException("no network"));
        var plan = await PlanAsync(UpdateKind.Refresh);
        Assert.Equal((3, 3, 6), (_lookups, plan.Titles.Count, plan.NotLookedUp));
        Assert.Contains("in a row", plan.Stopped);
    }

    [Fact]
    public async Task Stopped_lookups_keep_what_was_found()
    {
        for (var i = 1; i <= 4; i++)
        {
            Put(Movie($"T{i}", id: $"tt000000{i}"));
            _lookup.ById[$"tt000000{i}"] = Movie($"T{i}", id: $"tt000000{i}");
        }
        using var stop = new CancellationTokenSource();
        BeforeLookup = _ =>
        {
            if (_lookups == 2)
                stop.Cancel();
        };
        var plan = await PlanAsync(UpdateKind.Refresh, cancel: stop.Token);
        Assert.Equal((2, 2), (plan.Titles.Count, plan.NotLookedUp));
        ApplyAll(plan);
    }

    [Fact]
    public async Task What_changed_after_the_preview_is_left_alone()
    {
        var path = Put(Movie());
        Put(Movie("Ronin", 1998, id: "tt0000002"));
        _lookup.ById["tt0113277"] = Movie(rating: 7.9);
        _lookup.ById["tt0000002"] = Movie("Ronin", 1998, 7.9, id: "tt0000002");
        var plan = await PlanAsync(UpdateKind.Refresh);
        File.AppendAllText(Path.Combine(path, HeatFile), "x");
        Assert.Equal([ApplyOutcome.Changed, ApplyOutcome.Done], Apply(plan).OrderBy(r => r.Plan.Name.Contains("Ronin")).Select(r => r.Outcome));
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public async Task A_rename_that_fails_puts_the_text_back()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var path = Put(Movie());
        _lookup.ById["tt0113277"] = Movie(rating: 7.9);
        var before = Tree();
        var plan = await PlanAsync(UpdateKind.Refresh);
        using (File.Open(Path.Combine(path, "video.mkv"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Contains("in use: video.mkv", Assert.Single(Apply(plan), r => r.Outcome == ApplyOutcome.Failed).Message);
        Assert.Equal(before, Tree());
        Assert.Empty(ChangeHistory.Read(Logs));
    }

    // ----------------------------------------------------------------------- //
    // Missing ids

    [Fact]
    public async Task Finds_ids_for_titles_without_a_file_or_without_an_id()
    {
        Folder("_Heat  (1995) IMDB-7.0 Crime,  CAST - ");
        Put(Movie("Ronin", 1998, id: "0"));
        Put(Movie("Done", 1999));
        _lookup.Known!.Add(Movie(), 1995);
        _lookup.Known.Add(Movie("Ronin", 1998, id: "tt0122690"), 1998);
        var before = Tree();
        var plan = await PlanAsync(UpdateKind.Ids);
        Assert.Equal((2, 1), (plan.Titles.Count, plan.UpToDate));
        Assert.All(plan.Titles, t => Assert.Equal((UpdateStatus.Ready, null), (t.Status, t.Doubt)));
        ApplyAll(plan);
        Assert.Contains("tt0113277", File.ReadAllText(Path.Combine(Films, Heat, HeatFile)));
        Assert.Contains(Names(), n => n.StartsWith("__Ronin", StringComparison.Ordinal));
        Assert.Empty((await PlanAsync(UpdateKind.Ids)).Titles);
        UndoRun();
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task A_new_file_alone_can_be_undone()
    {
        Folder(Heat);
        _lookup.Known!.Add(Movie(), 1995);
        var before = Tree();
        var plan = await PlanAsync(UpdateKind.Ids);
        Assert.Null(Assert.Single(plan.Titles).NewName);
        ApplyAll(plan);
        UndoRun();
        Assert.Equal(before, Tree());
        Assert.True(Assert.Single(ChangeHistory.Read(Logs)).IsUndone);
    }

    [Theory]
    [InlineData("Heat", 1996, "another year")]
    [InlineData("Heat Wave", 1995, "another title")]
    [InlineData("HEAT!", 1995, null)]
    public async Task Another_title_or_year_is_doubtful(string title, int year, string? doubt)
    {
        Folder(Heat);
        var found = Movie(year: year);
        found.ImdbName = title;
        _lookup.Known!.Add(found, 1995);
        var plan = await PlanAsync(UpdateKind.Ids);
        Assert.Equal((doubt, title, year), (Assert.Single(plan.Titles).Doubt, plan.Titles[0].FoundTitle, plan.Titles[0].FoundYear));
        Assert.Equal(doubt is null ? 1 : 0, Apply(plan).Count);
    }

    [Fact]
    public async Task Series_get_ids_too()
    {
        Folder("__Pošta  (2018, 2 seasons) IMDB-8.4 Drama,  CAST - Mia Uzorak,");
        _lookup.Known!.Add(Series(), 0);
        ApplyAll(await PlanAsync(UpdateKind.Ids));
        Assert.Equal(["Season 1.txt", "Season 2.txt", "Series data - Pošta (2018).txt", "video.mkv"], Directory.GetFiles(Path.Combine(Films, Names()[0])).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Nothing_found_changes_nothing()
    {
        Folder(Heat);
        var plan = await PlanAsync(UpdateKind.Ids);
        Assert.Contains("no movie was found for \"Heat\" (1995)", Assert.Single(plan.Titles).Message);
        Assert.Empty(Apply(plan));
    }

    // ----------------------------------------------------------------------- //
    // Undo, and what is refused

    [Fact]
    public async Task One_title_of_a_run_can_be_undone_and_later_changes_stay()
    {
        foreach (var name in new[] { "A", "B", "C" })
        {
            var id = $"tt000000{name[0] - 'A' + 1}";
            Put(Movie(name, id: id));
            _lookup.ById[id] = Movie(name, rating: 7.9, id: id);
        }
        ApplyAll(await PlanAsync(UpdateKind.Refresh));
        ChangeUndoer.Undo(ChangeUndoer.Prepare(ChangeHistory.Read(Logs).Single(c => c.Title == "B")));
        Assert.Equal(2, Names().Count(n => n.Contains("IMDB-7.9")));

        // Somebody writes into the text of C: that stays, and the rest is undone.
        var text = Directory.GetFiles(Path.Combine(Films, Names().Single(n => n.StartsWith("_C", StringComparison.Ordinal))), "*.txt").Single();
        File.AppendAllText(text, "\r\nmine");
        var run = ChangeUndoer.PrepareAll(LastLog);
        Assert.Equal(["C", "A"], run.Titles.Select(t => t.Change.Title));
        Assert.Contains("changed again", Assert.Single(run.Titles[0].Notes));
        Assert.All(ChangeUndoer.UndoAll(run), r => Assert.Null(r.Problem));
        Assert.All(Names(), n => Assert.Contains("IMDB-8.3", n));
        var file = Directory.GetFiles(Path.Combine(Films, Names().Single(n => n.StartsWith("__C", StringComparison.Ordinal))), "*.txt").Single();
        Assert.EndsWith("mine", File.ReadAllText(file));
        Assert.All(ChangeHistory.Read(Logs), c => Assert.True(c.IsUndone));
    }

    [Fact]
    public async Task Two_refreshes_are_undone_one_after_the_other()
    {
        Put(Movie());
        var before = Tree();
        _lookup.ById["tt0113277"] = Movie(rating: 7.9);
        ApplyAll(await PlanAsync(UpdateKind.Refresh));
        var middle = Tree();
        _lookup.ById["tt0113277"] = Movie(rating: 6.5);
        ApplyAll(await PlanAsync(UpdateKind.Refresh));
        ChangeUndoer.Undo(ChangeUndoer.Prepare(ChangeHistory.Read(Logs)[0]));
        Assert.Equal(middle, Tree());
        ChangeUndoer.Undo(ChangeUndoer.Prepare(ChangeHistory.Read(Logs).Single(c => !c.IsUndone)));
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Without_the_copy_of_the_old_text_the_new_one_stays()
    {
        Put(Movie());
        _lookup.ById["tt0113277"] = Movie(rating: 7.9);
        ApplyAll(await PlanAsync(UpdateKind.Refresh));
        Directory.Delete(ChangeLog.BackupFolder(LastLog), recursive: true);
        var undo = ChangeUndoer.Prepare(ChangeHistory.Read(Logs)[0]);
        Assert.Contains("no longer in MoLiM's logs", Assert.Single(undo.Notes));
        ChangeUndoer.Undo(undo);
        Assert.Contains("7.9", File.ReadAllText(Path.Combine(Films, Heat, HeatFile)));
        Assert.True(ChangeHistory.Read(Logs)[0].IsUndone);
    }

    [Fact]
    public async Task A_plan_or_log_cannot_lead_out_of_the_folder()
    {
        Put(Movie());
        _lookup.ById["tt0113277"] = Movie(rating: 7.9);
        var plan = await PlanAsync(UpdateKind.Refresh);
        TitleUpdate[] bad =
        [
            plan.Titles[0] with { Folder = @"..\Other" }, plan.Titles[0] with { NewName = @"..\Other" }, plan.Titles[0] with { Files = [new(@"..\a.txt", "x")] },
            plan.Titles[0] with { Files = [new("a.txt", "x", @"..\a.txt", "hash")] }, plan.Titles[0] with { Status = UpdateStatus.Skipped },
        ];
        Assert.All(bad, t => Assert.Throws<ProcessingException>(() => Apply(plan with { Titles = [t] })));
        await Assert.ThrowsAsync<ProcessingException>(() => Planner.PlanAsync(new(UpdateKind.Prefixes, Films, [Path.Combine(_root, "data")])));
        Assert.Throws<ProcessingException>(() => PlanApplier.Apply(plan, Path.Combine(Films, "log.jsonl")));

        ApplyAll(plan);
        var log = LastLog;
        var text = File.ReadAllText(log);
        foreach (var (from, to) in new[] { ("\"backup\":\"1.txt\"", "\"backup\":\"..\\\\1.txt\""), (HeatFile + "\",\"path\"", "..\\\\" + HeatFile + "\",\"path\"") })
        {
            Assert.Contains(from, text);
            File.WriteAllText(log, text.Replace(from, to));
            Assert.Empty(ChangeHistory.Read(Logs));
        }
    }

    // ----------------------------------------------------------------------- //
    // The window

    private sealed class Desktop : IDesktop
    {
        public Action<UpdateViewModel> Update { get; set; } = _ => Assert.Fail("no update was expected");
        public Action<AnalyzeViewModel> Analyze { get; set; } = _ => Assert.Fail("no lookup was expected");
        public Action<UndoViewModel> Undo { get; set; } = _ => Assert.Fail("no undo was expected");

        public string? PickFile(string title, string filter) => null;
        public void OpenLink(Uri link) => Assert.Fail("no page was expected");
        public void ShowKeys(KeysViewModel keys) => Assert.Fail("no keys were expected");
        public string? PickNewFile(string title, string name) => null;
        public string? PickFolder(string title) => null;
        public void OpenFolder(string path) { }
        public void UseTheme(bool dark) { }
        public void ShowAnalyze(AnalyzeViewModel analyze) => Analyze(analyze);
        public void ShowCovers(CoversViewModel covers) => Assert.Fail("no covers were expected");
        public void ShowUndo(UndoViewModel undo) => Undo(undo);
        public void ShowUpdate(UpdateViewModel update) => Update(update);
    }

    private sealed class Source(UpdateTests test) : ILookupSource
    {
        public ITitleLookup Create(Action<LookupException> failed)
        {
            test._failed = failed;
            return new Failing(test);
        }

        public string Redact(string text) => text;
        public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => Task.FromResult<byte[]?>(null);
    }

    private async Task<(MainViewModel Main, Desktop Desktop)> MainAsync()
    {
        new SettingsStore(Data).Save(new AppSettings { Sources = [Films] });
        var desktop = new Desktop();
        var main = new MainViewModel(Data, desktop, new Source(this)) { Pace = TimeSpan.Zero };
        await main.Pending;
        await main.PendingChanges;
        return (main, desktop);
    }

    private static void Wait(Task task) => task.GetAwaiter().GetResult();

    [Fact]
    public async Task The_dialog_changes_only_what_is_ticked_and_only_after_the_question()
    {
        for (var i = 0; i < 4; i++)
            Folder($"T{i}  (2001) IMDB-7.1 Drama");
        var before = Tree();
        var (main, desktop) = await MainAsync();
        desktop.Update = update =>
        {
            Wait(update.Pending);
            Assert.Equal((4, 4), (update.Rows.Count, update.Ticked));
            update.Rows[1].IsTicked = false;
            Assert.Equal("_Change 3 titles…", update.AskText);
            Assert.False(update.ApplyCommand.CanExecute(null));
            update.AskCommand.Execute(null);
            Assert.Equal($"Rename 3 folders in {Films}? Undo can put it back.", update.Question);
            Assert.False(update.Rows[0].CanTick);
            update.BackCommand.Execute(null);
            Assert.Equal(before, Tree());
            update.AskCommand.Execute(null);
            Wait(update.ApplyCommand.ExecuteAsync(null));
            Assert.Equal(["Done", "", "Done", "Done"], update.Rows.Select(r => r.Status));
            Assert.Equal((0, 3), (update.Ticked, update.Changed));
        };
        await main.UpdateFolderCommand.ExecuteAsync(UpdateKind.Prefixes);
        Assert.Equal(["T1  (2001) IMDB-7.1 Drama", "_T0  (2001) IMDB-7.1 Drama", "_T2  (2001) IMDB-7.1 Drama", "_T3  (2001) IMDB-7.1 Drama"], Names());
        Assert.Contains("3 titles changed", main.Done);
        Assert.Contains("All 3 titles (Prefix fixed)", main.LastChangeText);
        Assert.Equal(4, main.Items.Count);

        // All of them back at once; the single ones are in the list too.
        desktop.Undo = undo =>
        {
            Wait(undo.Pending);
            Assert.Equal(4, undo.Changes.Count);
            Assert.Null(undo.CurrentName);
            Assert.Equal("_Undo 3 titles", undo.ApplyText);
            Wait(undo.ApplyCommand.ExecuteAsync(null));
        };
        await main.UndoCommand.ExecuteAsync(null);
        Assert.Equal(before, Tree());
        Assert.Contains("3 titles are as before", main.Done);
        Assert.Null(main.LastChange);
    }

    [Fact]
    public async Task Selected_titles_or_a_selected_group()
    {
        for (var i = 0; i < 3; i++)
            Folder($"T{i}  (2001) IMDB-7.1 Drama");
        Folder(@"_1990's\Ronin  (1998) IMDB-7.2 Drama");
        Folder("Not.yet.2001");
        var (main, desktop) = await MainAsync();
        var seen = new List<string>();
        desktop.Update = update =>
        {
            Wait(update.Pending);
            seen.Add($"{update.ScopeText}: {string.Join(", ", update.Rows.Select(r => r.Name[..5]))}");
        };
        main.SelectedItem = main.Items.First(i => i.Title == "T0");
        main.SelectedItems = [.. main.Items.Where(i => i.Title is "T0" or "T2")];
        await main.UpdateSelectedCommand.ExecuteAsync(UpdateKind.Prefixes);
        main.SelectedItem = main.Items.First(i => i.Title == "_1990's");
        main.SelectedItems = [main.SelectedItem];
        await main.UpdateSelectedCommand.ExecuteAsync(UpdateKind.Prefixes);
        Assert.Equal(["2 titles that you selected in Films: T0  (, T2  (", "All titles in Films › _1990's: Ronin"], seen);
        main.SelectedItem = main.Items.First(i => i.IsUntitled);
        main.SelectedItems = [main.SelectedItem];
        Assert.False(main.UpdateSelectedCommand.CanExecute(UpdateKind.Prefixes));
    }

    [Fact]
    public async Task A_wrong_match_is_corrected_in_Analyze()
    {
        Folder("_Hat  (1995) IMDB-7.0 Crime,  CAST - ");
        Folder(Heat.Replace("Heat", "Ronin"));
        _lookup.Known!.Add(Movie("Hat", 1994), 1995);
        _lookup.Known.Add(Movie(), 1995);
        _lookup.Known.Add(Movie("Ronin", 1995, id: "tt2"), 1995);
        var (main, desktop) = await MainAsync();
        desktop.Analyze = analyze =>
        {
            Assert.Equal(("Hat", "1995"), (analyze.Title, analyze.Year));
            analyze.Title = "Heat";
            Wait(analyze.LookUpCommand.ExecuteAsync(null));
            Assert.Null(analyze.Problem);
            Assert.Equal(Heat, analyze.NewName);
            Wait(analyze.ApplyCommand.ExecuteAsync(null));
        };
        desktop.Update = update =>
        {
            Assert.Empty(update.Rows);
            Wait(update.LookUpCommand.ExecuteAsync(null));
            Assert.Equal([("Look at it", false), ("", true)], update.Rows.Select(r => (r.Status, r.IsTicked)));
            update.TickAllCommand.Execute(null);
            Assert.Equal(1, update.Ticked);
            update.SelectedRow = update.Rows[0];
            update.AnalyzeCommand.Execute(null);
            Assert.Equal("Done", update.Rows[0].Status);
            update.AskCommand.Execute(null);
            Wait(update.ApplyCommand.ExecuteAsync(null));
            Assert.Equal(2, update.Changed);
        };
        await main.UpdateFolderCommand.ExecuteAsync(UpdateKind.Ids);
        Assert.True(File.Exists(Path.Combine(Films, Heat, HeatFile)));
    }

    [Fact]
    public async Task The_dialog_says_when_the_daily_limit_is_reached()
    {
        for (var i = 1; i <= 3; i++)
        {
            Put(Movie($"T{i}", id: $"tt000000{i}"));
            _lookup.ById[$"tt000000{i}"] = Movie($"T{i}", rating: 7.9, id: $"tt000000{i}");
        }
        BeforeLookup = _ =>
        {
            if (_lookups == 2)
                _failed(new LookupLimitException("The daily limit of OMDb is reached."));
        };
        var (main, desktop) = await MainAsync();
        desktop.Update = update =>
        {
            Wait(update.LookUpCommand.ExecuteAsync(null));
            Assert.Contains("daily limit of OMDb is reached. 2 titles were not looked up. You can change what was found", update.Notice);
            Assert.Equal("8.3 → 7.9", Assert.Single(update.Rows).Rating);
            Assert.StartsWith("_T1", update.Rows[0].NewName);
            update.RenameToo = false;
            Assert.Equal("", update.Rows[0].NewName);
            update.AskCommand.Execute(null);
            Assert.StartsWith("Write the text files of 1 title in ", update.Question);
            Wait(update.ApplyCommand.ExecuteAsync(null));
        };
        await main.UpdateFolderCommand.ExecuteAsync(UpdateKind.Refresh);
        Assert.All(Names(), n => Assert.StartsWith("__", n));
        Assert.Contains("T1", main.LastChangeText);
    }

    [Fact]
    public async Task The_list_in_the_statistics_can_be_fixed()
    {
        Put(Movie(), name: Heat.TrimStart('_'));
        Folder(@"_1990's\Ronin  (1998) IMDB-7.2 Drama");
        var (main, desktop) = await MainAsync();
        main.Screen = 1;
        await main.Statistics.Pending;
        await main.Statistics.UpdateCommand.ExecuteAsync(null);
        var fix = main.Statistics.ToFix;
        main.Statistics.Page = fix;
        await main.Statistics.Pending;
        Assert.False(Assert.Single(fix.List.Rows).Folder is null);
        Assert.Equal("_Find the IMDb ids…", fix.FixText);
        Assert.True(fix.FixCommand.CanExecute(null));
        fix.List = fix.Lists[1];
        Assert.False(fix.OffersFix || fix.FixCommand.CanExecute(null)); // There is nothing in it.
        fix.List = fix.Lists[2];
        Assert.Equal("_Fix the prefixes…", fix.FixText);
        var seen = 0;
        desktop.Update = update =>
        {
            Wait(update.Pending);
            seen = update.Ticked;
            update.AskCommand.Execute(null);
            Wait(update.ApplyCommand.ExecuteAsync(null));
        };
        Assert.True(fix.FixCommand.CanExecute(null));
        await fix.FixCommand.ExecuteAsync(null);
        Assert.Equal(2, seen);
        Assert.Contains(Heat, Names());
        Assert.Contains("out of date", main.Statistics.Notice);
        fix.Root = null;
        Assert.False(fix.FixCommand.CanExecute(null));
        Assert.Contains("Choose one source", fix.FixHint);
    }
}
