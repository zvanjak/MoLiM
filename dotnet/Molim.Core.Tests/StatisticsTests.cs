using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Molim.Core.Lookup;
using Molim.Reports;
using Molim.Store;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>The statistics screen, with made-up libraries in a temporary folder and a data folder of its own.</summary>
public sealed class StatisticsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly FakeDesktop _desktop = new();
    private int _next;

    private string Films => Path.Combine(_root, "Films");
    private string Series => Path.Combine(_root, "Series");
    private string Data => Path.Combine(_root, "data");

    public StatisticsTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("hr-HR");
        Directory.CreateDirectory(Films);
        Directory.CreateDirectory(Series);
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        Directory.Delete(_root, recursive: true);
    }

    /// <returns>The title folder.</returns>
    private string Put(string group, string title, double rating, string directors = "Đurđa Anić", string cast = "Žarko Ivić, ", string genres = "Drama, ", string? id = null, string? prefix = null)
    {
        var movie = new MovieData
        {
            Name = title, Year = 1995, Rating = rating, Votes = 10, Directors = directors, Genres = genres, CastLeads = "Mia, ", CastComplete = cast, ImdbId = id ?? $"tt{++_next:0000000}",
        };
        var name = FolderNames.ForMovie(movie).TrimEnd();
        if (prefix is not null)
            name = prefix + name.TrimStart('_', 'z');
        var parent = Path.Combine(Films, group);
        Directory.CreateDirectory(Path.Combine(parent, name));
        TitleFiles.WriteMovie(movie, parent, name, new DateOnly(2026, 1, 2));
        return Path.Combine(parent, name);
    }

    private void PutSeries(string title)
    {
        var series = new SeriesData { Name = title, Year = 2018, SeasonCount = 1, Rating = 8.4, Genres = "Comedy, ", CastLeads = "Mia, ", CastComplete = "Žarko Ivić, ", ImdbId = $"tt{++_next:0000000}" };
        var name = FolderNames.ForSeries(series).TrimEnd();
        Directory.CreateDirectory(Path.Combine(Series, name));
        TitleFiles.WriteSeries(series, Series, name, new DateOnly(2026, 1, 2));
    }

    private async Task<MainViewModel> MainAsync(params string[] sources)
    {
        if (sources.Length > 0)
            new SettingsStore(Data).Save(new AppSettings { Sources = sources });
        var main = new MainViewModel(Data, _desktop, new NoLookups());
        await main.Pending;
        await main.PendingChanges;
        main.Screen = 1;
        await main.Statistics.Pending;
        return main;
    }

    private async Task<(MainViewModel Main, StatisticsViewModel Statistics)> UpdatedAsync(params string[] sources)
    {
        var main = await MainAsync(sources);
        await main.Statistics.UpdateCommand.ExecuteAsync(null);
        return (main, main.Statistics);
    }

    private static async Task Show(StatisticsViewModel statistics, StatisticsPage page)
    {
        statistics.Page = page;
        await statistics.Pending;
    }

    private string[] Snapshot() => [.. new[] { Films, Series }.SelectMany(f => new DirectoryInfo(f).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        .Select(e =>
        {
            // A folder listing on Windows can have old times.
            e.Refresh();
            return $"{e.FullName}|{e.LastWriteTimeUtc.Ticks}|{(e as FileInfo)?.Length}";
        }).Order(StringComparer.Ordinal)];

    private static string Tiles(StatisticsViewModel statistics) => string.Join(" ", statistics.Overview.Tiles.Select(t => t.Value));

    // ----------------------------------------------------------------------- //
    // The library data
    // ----------------------------------------------------------------------- //

    [Fact]
    public async Task Nothing_is_read_before_the_user_asks()
    {
        Put("", "Žaba", 7.5);
        var before = Snapshot();
        var main = await MainAsync(Films);
        Assert.True(main.Statistics.IsFirstTime);
        Assert.False(main.Statistics.HasData);
        Assert.Contains("only reads", main.Statistics.FirstTimeText);
        Assert.False(File.Exists(Path.Combine(Data, "library.db")));

        await main.Statistics.UpdateCommand.ExecuteAsync(null);
        Assert.True(main.Statistics.HasData);
        Assert.Null(main.Statistics.Notice);
        Assert.Null(main.Statistics.UpdateProblems);
        Assert.Equal("1 title read, 1 new.", main.Statistics.Done);
        Assert.Equal("1 1 0 7.5 0", Tiles(main.Statistics));
        Assert.Equal(before, Snapshot());

        // After a restart the numbers are there at once.
        var again = (await MainAsync()).Statistics;
        Assert.Equal("1 1 0 7.5 0", Tiles(again));
        Assert.StartsWith("Folders last read", again.LastRead);
        Assert.Null(again.Done);
    }

    [Fact]
    public async Task Without_sources_it_says_what_to_do()
    {
        var main = await MainAsync();
        Assert.False(main.Statistics.UpdateCommand.CanExecute(null));
        Assert.Contains("Folders view", main.Statistics.FirstTimeText);
        _desktop.Picked = Films;
        main.AddSourceCommand.Execute(null);
        Assert.True(main.Statistics.UpdateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Groups_and_a_title_in_several_folders_count_once()
    {
        Put("__Đurđa Anić", "Žaba", 8.1, id: "tt0000100");
        Put(Path.Combine("Genres", "Drama"), "Žaba", 8.1, id: "tt0000100");
        Put(Path.Combine("Genres", "Drama"), "Most", 6.5);
        PutSeries("Pošta");
        Directory.CreateDirectory(Path.Combine(Films, "Genres", "Drama", "Novi.film.2001"));
        Directory.CreateDirectory(Path.Combine(Series, "Susjedi.S01"));
        File.WriteAllText(Path.Combine(Films, "Loose 1999.mkv"), "video");
        var (main, statistics) = await UpdatedAsync(Films, Series);
        Assert.Equal("3 2 1 7.7 3", Tiles(statistics));
        Assert.Equal(["All source folders", "Films", "__Đurđa Anić", "Genres", "Drama", "Series"], statistics.Scopes.Select(s => s.Name));
        Assert.Equal([0, 0, 1, 1, 2, 0], statistics.Scopes.Select(s => s.Level));

        statistics.Scope = statistics.Scopes[4];
        await statistics.Pending;
        Assert.Equal("2 2 0 7.3 1", Tiles(statistics));
        statistics.Scope = statistics.Scopes[0];
        statistics.Kind = statistics.Kinds[2];
        await statistics.Pending;
        Assert.Equal("1 0 1 8.4 1", Tiles(statistics));
        Assert.Equal(["Comedy: 1 title, 100%, average rating 8.4"], statistics.Overview.Genres.Select(g => g.Hint.Replace("\u00a0", "").Replace(" %", "%")));
        // The window clears a selection now and then, and that changes nothing.
        (statistics.Kind, statistics.Scope, statistics.Page) = (null!, null!, null!);
        Assert.Equal(("Series", "All source folders", "Overview"), (statistics.Kind.Name, statistics.Scope.Name, statistics.Page.Name));

        // A source that is taken off the list does not count, and comes back with its numbers.
        statistics.Kind = statistics.Kinds[0];
        main.SelectedSource = main.Sources[1];
        main.RemoveSourceCommand.Execute(null);
        await statistics.Pending;
        Assert.Equal("2 2 0 7.3 2", Tiles(statistics));
    }

    [Fact]
    public async Task What_is_known_about_a_source_that_is_not_connected_stays()
    {
        Put("", "Žaba", 8.1);
        Put("", "Wrong", 8.1, prefix: "_");
        PutSeries("Pošta");
        var (_, statistics) = await UpdatedAsync(Films, Series);
        Directory.Move(Films, Films + "-away");
        await statistics.UpdateCommand.ExecuteAsync(null);
        Assert.Contains("Not connected at the last update: " + Films, statistics.Notice);
        Assert.Contains("Its numbers are from", statistics.Notice);
        Assert.Equal("3 2 1 8.2 0", Tiles(statistics));
        await Show(statistics, statistics.ToFix);
        Assert.Equal(1, statistics.ToFix.Lists[2].Total);

        Directory.Move(Films + "-away", Films);
        Directory.Delete(Directory.GetDirectories(Films, "_Wrong*").Single(), recursive: true);
        await statistics.UpdateCommand.ExecuteAsync(null);
        Assert.Null(statistics.Notice);
        Assert.Contains("1 no longer there", statistics.Done);
        Assert.Equal(0, statistics.ToFix.Lists[2].Total);
        await Show(statistics, statistics.Overview);
        Assert.Equal("2 1 1 8.3 0", Tiles(statistics));
    }

    [Fact]
    public async Task A_source_that_was_never_connected_or_never_read_is_named()
    {
        Put("", "Žaba", 8.1);
        var (main, statistics) = await UpdatedAsync(Films, Path.Combine(_root, "gone"));
        Assert.Contains("Its titles are not counted", statistics.Notice);
        _desktop.Picked = Series;
        main.AddSourceCommand.Execute(null);
        await statistics.Pending;
        Assert.Contains("Not read yet: " + Series, statistics.Notice);
    }

    [Fact]
    public async Task Problems_are_listed_and_the_rest_is_read()
    {
        Put("", "Žaba", 8.1);
        var damaged = Directory.CreateDirectory(Path.Combine(Films, "_Loš  (2001) IMDB-7.2 Drama,  CAST - Mia")).FullName;
        File.WriteAllText(Path.Combine(damaged, "Film data - Loš (2001).txt"), "nothing");
        Directory.CreateDirectory(Path.Combine(Films, "_Prazan  (2001) IMDB-7.2 Drama,  CAST - Mia"));
        Directory.CreateDirectory(Path.Combine(Films, "$RECYCLE.BIN", "_Old  (2001) IMDB-7.2 Drama"));
        var (_, statistics) = await UpdatedAsync(Films, Series);
        Assert.Equal("2 things need a look", statistics.UpdateProblemsTitle);
        Assert.Contains("Film data - Loš (2001).txt", statistics.UpdateProblems);
        Assert.Contains("No titles found in " + Series, statistics.UpdateProblems);
        await Show(statistics, statistics.ToFix);
        // The damaged one has its file, so only the empty one lacks it.
        Assert.Contains("_Prazan", string.Join("|", statistics.ToFix.Lists[0].Rows));
        Assert.DoesNotContain("_Loš", string.Join("|", statistics.ToFix.Lists[0].Rows));
    }

    [Fact]
    public void A_cancelled_update_changes_nothing()
    {
        for (var i = 0; i < 5; i++)
            Put("", $"Film {i}", 7);
        var data = new LibraryData(Data);
        var first = data.Update(new(), [Films], _ => { }, default);
        Put("", "New", 7);
        foreach (var step in new[] { "Looking", "Reading", "Saving" })
        {
            using var cancel = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() => data.Update(first.State, [Films], line =>
            {
                if (line.StartsWith(step, StringComparison.Ordinal))
                    cancel.Cancel();
            }, cancel.Token));
            Assert.Equal(5, data.ReadTitles().Count);
            Assert.Equal(first.State.LastUpdate, data.LoadState().LastUpdate);
        }
    }

    [Fact]
    public async Task Cancel_works_from_the_window()
    {
        Put("", "Žaba", 8.1);
        var statistics = (await MainAsync(Films)).Statistics;
        var update = statistics.UpdateCommand.ExecuteAsync(null);
        Assert.False(statistics.UpdateCommand.CanExecute(null));
        statistics.CancelUpdateCommand.Execute(null);
        await update;
        // It can also be done before the cancel arrives.
        Assert.True(statistics.Done!.StartsWith("Cancelled", StringComparison.Ordinal) ? statistics.IsFirstTime : statistics.HasData);
        Assert.False(statistics.IsUpdating);
        await statistics.UpdateCommand.ExecuteAsync(null);
        Assert.Equal("1 1 0 8.1 0", Tiles(statistics));
    }

    [Fact]
    public async Task A_database_that_cannot_be_used_is_explained_and_not_changed()
    {
        Put("", "Žaba", 8.1);
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "library.db"), "this is no database, but it is somebody's file");
        File.WriteAllText(Path.Combine(Data, "library.json"), "{");
        var statistics = (await MainAsync(Films)).Statistics;
        Assert.Contains("cannot be read", statistics.Problem);
        await statistics.UpdateCommand.ExecuteAsync(null);
        Assert.Contains("The update failed", statistics.Problem);
        Assert.StartsWith("this is no database", File.ReadAllText(Path.Combine(Data, "library.db")));
    }

    [Fact]
    public async Task A_changed_title_makes_the_numbers_out_of_date_until_the_next_update()
    {
        Put("", "Žaba", 8.1);
        var (_, statistics) = await UpdatedAsync(Films);
        await statistics.TitlesChangedAsync();
        Assert.Contains("out of date", statistics.Notice);
        var main = await MainAsync();
        Assert.Contains("out of date", main.Statistics.Notice);

        // A change during an update may have been missed by it.
        var update = main.Statistics.UpdateCommand.ExecuteAsync(null);
        await main.Statistics.TitlesChangedAsync();
        await update;
        Assert.Contains("out of date", main.Statistics.Notice);
        await main.Statistics.UpdateCommand.ExecuteAsync(null);
        Assert.Null(main.Statistics.Notice);
    }

    [Fact]
    public async Task Analyze_and_undo_say_that_the_numbers_are_out_of_date()
    {
        Put("", "Žaba", 8.1);
        var group = Path.Combine(Films, "__Đurđa Anić");
        Put("__Đurđa Anić", "Most", 8.1);
        Directory.CreateDirectory(Path.Combine(group, "Novi.2001"));
        File.WriteAllText(Path.Combine(group, "Novi.2001", "a.mkv"), "video");
        var (main, statistics) = await UpdatedAsync(Films);
        await Show(statistics, statistics.ToFix);
        statistics.ToFix.List.SelectedRow = statistics.ToFix.List.Rows.Single();
        await statistics.ToFix.List.OpenCommand.ExecuteAsync(null);
        Assert.Equal((group, "Novi.2001"), (main.Folder, main.SelectedItem?.Item.Name));

        _desktop.Analyze = analyze =>
        {
            analyze.LookUpCommand.ExecuteAsync(null).Wait();
            analyze.ApplyCommand.ExecuteAsync(null).Wait();
        };
        await Task.Run(() => main.AnalyzeCommand.ExecuteAsync(null));
        Assert.True(Directory.Exists(Path.Combine(group, "_Novi  (2001) IMDB-7.5 Drama,  CAST - Mia,")), string.Join("\n", Directory.GetDirectories(group)));
        Assert.Contains("out of date", statistics.Notice);
        Assert.Equal(group, main.Folder);

        await statistics.UpdateCommand.ExecuteAsync(null);
        Assert.Null(statistics.Notice);
        await main.LeaveGroupCommand.ExecuteAsync(null);
        Assert.Equal((Films, "__Đurđa Anić"), (main.Folder, main.SelectedItem?.Item.Name));
        _desktop.Undo = undo =>
        {
            undo.Pending.Wait();
            undo.ApplyCommand.ExecuteAsync(null).Wait();
        };
        await Task.Run(() => main.UndoCommand.ExecuteAsync(null));
        Assert.True(File.Exists(Path.Combine(group, "Novi.2001", "a.mkv")));
        Assert.Equal((group, "Novi.2001"), (main.Folder, main.SelectedItem?.Item.Name));
        Assert.Contains("out of date", statistics.Notice);
    }

    // ----------------------------------------------------------------------- //
    // The pages
    // ----------------------------------------------------------------------- //

    [Fact]
    public async Task The_overview_counts_ratings_decades_and_genres()
    {
        foreach (var (title, rating) in new[] { ("A", 9.0), ("B", 8.9), ("C", 7.0), ("D", 6.9), ("E", 5.9), ("F", 7.5) })
            Put("", title, rating, genres: title == "F" ? "Drama, Crime, " : "Crime, ");
        var overview = (await UpdatedAsync(Films)).Statistics.Overview;
        Assert.Equal(["1", "1", "2", "1", "1", "0"], overview.Ratings.Select(b => b.Value));
        Assert.Equal([0.5, 0.5, 1, 0.5, 0.5, 0], overview.Ratings.Select(b => b.Fraction));
        Assert.Equal([("1990s", "6")], overview.Decades.Select(b => (b.Label, b.Value)));
        Assert.Equal([("Crime", "6"), ("Drama", "1")], overview.Genres.Select(b => (b.Label, b.Value)));
    }

    [Fact]
    public async Task People_are_ranked_and_their_titles_shown()
    {
        for (var i = 1; i <= 11; i++)
            Put("", $"Good {i}", i == 11 ? 5 : 8, directors: "Đurđa Anić", cast: "Žarko Ivić, ");
        for (var i = 1; i <= 3; i++)
            Put("", $"Other {i}", 6 + i, directors: "Ivo Ivić", cast: "Ana Marić, ");
        Put("", "Bad", 4.9, directors: "Đurđa Anić");
        Put("", "One", 9.5, directors: "Rare Person");
        var (main, statistics) = await UpdatedAsync(Films);
        var directors = statistics.Directors;
        await Show(statistics, directors);
        string[] Lines() => [.. directors.People.Rows.Select(r => string.Join("|", r.Cells))];
        Assert.Equal(["1|Ivo Ivić|8.00|3", "2|Đurđa Anić|8.00|11"], Lines());

        directors.Average = directors.Averages[1];
        await statistics.Pending; // The test has no window thread that keeps two counts apart.
        directors.Least = directors.Leasts[0];
        await statistics.Pending;
        Assert.Equal(["1|Rare Person|9.50|1", "2|Ivo Ivić|8.00|3", "3|Đurđa Anić|7.73|11"], Lines());
        directors.Average = null!;
        Assert.Equal("All titles", directors.Average.Name);
        await statistics.Pending; // A count that ends later would clear the selection below.

        directors.People.Filter = "durda";
        Assert.Equal("1 of 3", directors.People.Shown);
        directors.People.SelectedRow = directors.People.Rows[0];
        Assert.Equal("Đurđa Anić", directors.Selected);
        Assert.Equal(11, directors.Titles.Total);
        Assert.Equal("5.0", directors.Titles.Rows[^1].Cells[0]);
        // The selection stays when the numbers are counted again, and goes when the person is not there.
        directors.Least = directors.Leasts[4];
        await statistics.Pending;
        Assert.Equal("Đurđa Anić", directors.Selected);
        directors.People.Filter = "nobody";
        Assert.Null(directors.Selected);
        Assert.NotNull(directors.People.EmptyText);
        directors.People.Filter = "";

        await Show(statistics, statistics.Actors);
        Assert.Equal(["Žarko Ivić", "Ana Marić"], statistics.Actors.People.Rows.Select(r => r.Cells[1]).OrderDescending(StringComparer.Ordinal));
        statistics.Actors.People.SelectedRow = statistics.Actors.People.Rows.Single(r => r.Cells[1] == "Ana Marić");
        Assert.Equal(["Other 3", "Other 2", "Other 1"], statistics.Actors.Titles.Rows.Select(r => r.Cells[1]));

        // A double click opens the title in the folders, whatever they show now.
        main.OnlyUntitled = true;
        statistics.Actors.Titles.SelectedRow = statistics.Actors.Titles.Rows[1];
        await statistics.Actors.Titles.OpenCommand.ExecuteAsync(null);
        Assert.True(main.IsFolders);
        Assert.Equal(("Other 2", false), (main.SelectedItem?.Title, main.OnlyUntitled));
        Assert.Null(main.Group);
    }

    [Fact]
    public async Task Opening_a_title_that_went_away_is_explained()
    {
        var folder = Put("Drama", "Žaba", 8.1, prefix: "_");
        Put("Drama", "Most", 8.1);
        var (main, statistics) = await UpdatedAsync(Films);
        await Show(statistics, statistics.ToFix);
        var list = statistics.ToFix.List = statistics.ToFix.Lists[2];
        list.SelectedRow = list.Rows.Single();
        Directory.Delete(folder, recursive: true);
        await list.OpenCommand.ExecuteAsync(null);
        Assert.Contains("no longer there", main.Problem);
        Assert.Null(main.SelectedItem);
        Directory.Delete(Path.Combine(Films, "Drama"), recursive: true);
        await list.OpenCommand.ExecuteAsync(null);
        Assert.Contains("does not exist", main.Problem);
    }

    [Fact]
    public async Task Sizes_are_measured_only_when_asked()
    {
        var small = Put("", "Small", 7);
        var large = Put("Drama", "Large", 7);
        File.WriteAllBytes(Path.Combine(large, "a.mkv"), new byte[50_000]);
        var gone = Put("", "Gone", 7);
        var (_, statistics) = await UpdatedAsync(Films);
        var sizes = statistics.Sizes;
        Assert.False(sizes.MeasureCommand.CanExecute(null));
        await Show(statistics, sizes);
        Assert.False(sizes.IsMeasured);
        Directory.Delete(gone, recursive: true);
        await sizes.MeasureCommand.ExecuteAsync(null);
        Assert.True(sizes.IsMeasured);
        Assert.Equal([large, small], sizes.List.Rows.Select(r => r.Folder));
        Assert.Equal(["Films › Drama"], sizes.List.Rows.Take(1).Select(r => r.Cells[^1]));
        Assert.Contains("Not measured", sizes.Problem);
        Assert.StartsWith("2 folders", sizes.Summary);

        // Another selection has other sizes.
        statistics.Kind = statistics.Kinds[2];
        await statistics.Pending;
        Assert.False(sizes.IsMeasured);
        Assert.False(sizes.MeasureCommand.CanExecute(null));
        statistics.Kind = statistics.Kinds[0];
        await statistics.Pending;
        var measuring = sizes.MeasureCommand.ExecuteAsync(null);
        if (sizes.CancelCommand.CanExecute(null))
            sizes.CancelCommand.Execute(null);
        await measuring;
        Assert.False(sizes.IsMeasuring);
    }

    [Fact]
    public void Big_files_are_listed_with_their_title()
    {
        var folder = Put("", "Large", 7);
        Directory.CreateDirectory(Path.Combine(folder, "CD1"));
        File.WriteAllBytes(Path.Combine(folder, "CD1", "a.mkv"), new byte[2000]);
        File.WriteAllBytes(Path.Combine(folder, "b.mkv"), new byte[3000]);
        var done = new List<int>();
        var (folders, files) = DiskReports.Measure([folder, folder], Assert.Fail, done.Add, bigFile: 2000, default);
        Assert.Equal([1], done);
        Assert.Equal(2, folders.Rows.Single()[3]);
        Assert.Equal(["b.mkv", Path.Combine("CD1", "a.mkv")], files.Rows.Select(r => r[2]));
        Assert.Equal([folder, folder], files.RowFolders!);
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => DiskReports.Measure([folder, Films], Assert.Fail, _ => cancel.Cancel(), cancel.Token));
    }

    [Fact]
    public async Task What_needs_a_look_is_listed()
    {
        Put("Drama", "No id", 7, id: "0");
        Put("Drama", "Bad prefix", 5.1, prefix: "");
        var (_, statistics) = await UpdatedAsync(Films);
        await Show(statistics, statistics.ToFix);
        var lists = statistics.ToFix.Lists;
        Assert.Equal([0, 1, 1], lists.Select(l => l.Total));
        Assert.Equal("Everything has a title and its data.", lists[0].EmptyText);
        Assert.Equal(["No id", "1995", "IMDb id", "Films › Drama"], lists[1].Rows[0].Cells);
        Assert.Equal(["5.1", "none", "zzz_"], lists[2].Rows[0].Cells.Skip(1).Take(3));
    }

    // ----------------------------------------------------------------------- //
    // Tables
    // ----------------------------------------------------------------------- //

    [Fact]
    public void Tables_are_sorted_with_unknown_values_last()
    {
        var opened = new List<string>();
        var table = new TableViewModel("T", [new("name", "Name", 1), new("n", "N", 1, Format: "0.0")], "nothing", f => { opened.Add(f); return Task.CompletedTask; }) { FilterColumn = "name" };
        table.Load(new Table("t", [new("name"), new("n")], [["Čuvar", 2.0], ["Cesta", null], ["Žaba", 10.0], ["Dud", 1.5]]) { RowFolders = ["1", "2", "3", "4"] });
        string Names() => string.Join(" ", table.Rows.Select(r => r.Cells[0]));
        table.SortBy("n");
        Assert.Equal("Žaba Čuvar Dud Cesta", Names());
        table.SortBy("n");
        Assert.Equal("Dud Čuvar Žaba Cesta", Names());
        table.SortBy("name");
        Assert.Equal("Cesta Čuvar Dud Žaba", Names());
        Assert.False(table.OpenCommand.CanExecute(null));
        table.SelectedRow = table.Rows[0];
        table.OpenCommand.Execute(null);
        Assert.Equal(["2"], opened);
        table.Filter = "cuv";
        Assert.Equal("Čuvar", Names());
        Assert.Null(table.SelectedRow);
    }

    [Theory, InlineData("hr-HR", "Đuro;\"a;b\"", "8,5"), InlineData("en-US", "Đuro,a;b", "8.5")]
    public async Task A_table_is_saved_as_Excel_expects_it(string culture, string names, string number)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        var statistics = (await UpdatedAsync(Films)).Statistics;
        var table = new TableViewModel("T", [new("a", "A", 1)], "");
        table.Load(new Table("t", [new("a"), new("b"), new("n")], [["Đuro", "a;b", 8.5]]));
        _desktop.File = Path.Combine(_root, "saved.csv");
        statistics.SaveCsvCommand.Execute(table);
        var bytes = File.ReadAllBytes(_desktop.File);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Contains($"{names}{CultureInfo.CurrentCulture.TextInfo.ListSeparator}{number}\r\n", Encoding.UTF8.GetString(bytes));
        Assert.Contains("Saved in", statistics.Done);
    }

    [Fact]
    public async Task Nothing_is_saved_in_a_source_folder()
    {
        Put("", "Žaba", 8.1);
        var before = Snapshot();
        var (_, statistics) = await UpdatedAsync(Films);
        _desktop.File = Path.Combine(Films, "saved.csv");
        statistics.SaveCsvCommand.Execute(statistics.Overview.GenresTable);
        Assert.Contains("outside your source folders", statistics.Problem);
        _desktop.File = null;
        statistics.SaveCsvCommand.Execute(statistics.Overview.GenresTable);
        Assert.Equal(before, Snapshot());
    }

    [Theory, InlineData("Đurđa Šimić", "durda", true), InlineData("Đurđa Šimić", "SIMIC", true), InlineData("Snježana Njegić", "njeg", true), InlineData("Snježana", "n", true), InlineData("Ana", "ž", false)]
    public void Names_are_found_without_their_marks(string name, string part, bool found)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("hr-HR");
        Assert.Equal(found, NameSearch.Contains(name, part));
    }

    // ----------------------------------------------------------------------- //

    private sealed class FakeDesktop : IDesktop
    {
        public string? Picked { get; set; }
        public string? File { get; set; }
        public Action<AnalyzeViewModel> Analyze { get; set; } = _ => Assert.Fail("no dialog was expected");
        public Action<UndoViewModel> Undo { get; set; } = _ => Assert.Fail("no undo was expected");

        public string? PickFolder(string title) => Picked;
        public string? PickFile(string title, string filter) => null;
        public void OpenLink(Uri link) => Assert.Fail("no page was expected");
        public void ShowKeys(KeysViewModel keys) => Assert.Fail("no keys were expected");
        public string? PickNewFile(string title, string name) => File;
        public void OpenFolder(string path) { }
        public void UseTheme(bool dark) { }
        public void ShowAnalyze(AnalyzeViewModel analyze) => Analyze(analyze);
        public void ShowCovers(CoversViewModel covers) => Assert.Fail("no covers were expected");
        public void ShowUndo(UndoViewModel undo) => Undo(undo);
        public Action<UpdateViewModel> Update { get; set; } = _ => Assert.Fail("no update was expected");
        public void ShowUpdate(UpdateViewModel update) => Update(update);
    }

    private sealed class NoLookups : ILookupSource, ITitleLookup
    {
        public ITitleLookup Create(Action<LookupException> failed) => this;
        public string Redact(string text) => text;
        public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => Task.FromResult<byte[]?>(null);
        public Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default) => Task.FromResult<MovieData?>(null);
        public Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default) => Task.FromResult<SeriesData?>(null);
        public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => Task.FromResult<SeriesData?>(null);
        public Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default) => Task.FromResult<MovieData?>(
            new MovieData { Name = "Novi", Year = 2001, Rating = 7.5, Genres = "Drama, ", CastLeads = "Mia, ", CastComplete = "Mia, ", Directors = "Ana", ImdbId = "tt7654321" });
    }
}
