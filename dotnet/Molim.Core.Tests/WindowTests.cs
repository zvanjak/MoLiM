using Molim.Core.Lookup;
using Molim.Processing;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>The view models of the window, with made-up folders in a temporary folder and made-up answers.</summary>
public sealed class WindowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly FakeDesktop _desktop = new();
    private readonly FakeLookupSource _lookups = new();

    private string Films => Path.Combine(_root, "Films");
    private string Data => Path.Combine(_root, "data");

    public WindowTests() => Directory.CreateDirectory(Films);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Put(string path, string text = "video")
    {
        var full = Path.Combine(Films, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    private void PutTitled(string title, int year, double rating, string parent = "") => TitleFiles.WriteMovie(
        new MovieData { Name = title, Year = year, Rating = rating, Votes = 1234, Directors = "Ana Anić", Plot = "Žaba krekeće.", ImdbId = "tt0000001" }, Path.Combine(Films, parent),
        Directory.CreateDirectory(Path.Combine(Films, parent, FolderNames.ForMovie(new MovieData { Name = title, Year = year, Rating = rating, Genres = "Drama, ", CastLeads = "Mia, " }))).Name,
        new DateOnly(2026, 1, 2));

    private async Task<MainViewModel> MainAsync(params string[] sources)
    {
        if (sources.Length > 0)
            new SettingsStore(Data).Save(new AppSettings { Sources = sources });
        var main = new MainViewModel(Data, _desktop, _lookups);
        await main.Pending;
        return main;
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    private string[] Snapshot() => [.. Directory.EnumerateFileSystemEntries(Films, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

    // ----------------------------------------------------------------------- //
    // Sources
    // ----------------------------------------------------------------------- //

    [Fact]
    public async Task Sources_are_added_remembered_and_removed_from_the_list_only()
    {
        Put("Heat.1995/a.mkv");
        var other = Directory.CreateDirectory(Path.Combine(_root, "Other")).FullName;
        var main = await MainAsync();
        Assert.True(main.HasNoSources);
        Assert.False(main.RemoveSourceCommand.CanExecute(null));

        foreach (var folder in new[] { Films, other, Films + Path.DirectorySeparatorChar, null })
        {
            _desktop.Picked = folder;
            main.AddSourceCommand.Execute(null);
        }
        await main.Pending;
        Assert.Equal([Films, other], main.Sources.Select(s => s.Path));
        Assert.Equal(Films, main.SelectedSource!.Path);
        Assert.Single(main.Items);

        var again = await MainAsync();
        Assert.Equal((2, Films), (again.Sources.Count, again.SelectedSource!.Path));
        again.RemoveSourceCommand.Execute(null);
        Assert.Equal(other, again.SelectedSource!.Path);
        again.RemoveSourceCommand.Execute(null);
        Assert.True(again.HasNoSources);
        Assert.Null(again.SelectedSource);
        await again.Pending;
        Assert.Empty(again.Items);
        Assert.True(File.Exists(Path.Combine(Films, "Heat.1995", "a.mkv")));
        Assert.True((await MainAsync()).HasNoSources);
    }

    [Theory, InlineData("{"), InlineData("null"), InlineData("""{"sources":[null]}"""), InlineData("""{"sources":null}""")]
    public void Damaged_settings_are_kept_aside(string text)
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "window.json"), text);
        var settings = new SettingsStore(Data).Load(out var problem);
        Assert.Empty(settings.Sources);
        Assert.Contains("damaged", problem);
        Assert.Equal(text, File.ReadAllText(Assert.Single(Directory.GetFiles(Data))));
    }

    [Fact]
    public async Task A_missing_folder_is_explained()
    {
        var main = await MainAsync(Path.Combine(_root, "gone"));
        Assert.Contains("does not exist", main.Problem);
        Assert.Empty(main.Items);
    }

    // ----------------------------------------------------------------------- //
    // Contents
    // ----------------------------------------------------------------------- //

    [Fact]
    public async Task Contents_say_what_needs_a_title()
    {
        PutTitled("Šuma", 1995, 8.1);
        PutTitled("Inner", 1996, 7, Directory.CreateDirectory(Path.Combine(Films, "__Ana Anić")).Name);
        Put("Heat.1995.1080p/a.mkv");
        Put("The Bear/Season 1/e1.mkv");
        Put("Loose.2001.mkv");
        Put("Loose.2001.srt");
        Put("notes.txt");
        var main = await MainAsync(Films);

        Assert.Equal("1 with a title, 3 without", main.Status);
        var rows = main.Items.ToDictionary(r => r.Title);
        Assert.Equal(["__Ana Anić", "Heat.1995.1080p", "Loose.2001", "Šuma", "The Bear"], rows.Keys.Order(StringComparer.CurrentCultureIgnoreCase));
        Assert.Equal(("1995", "8.1", "Drama", "Movie", ""), (rows["Šuma"].Year, rows["Šuma"].Rating, rows["Šuma"].Genres, rows["Šuma"].Kind, rows["Šuma"].Status));
        Assert.Equal(("Needs a title", false), (rows["Heat.1995.1080p"].Status, rows["Heat.1995.1080p"].Item.IsSeries));
        Assert.True(rows["The Bear"].Item.IsSeries);
        Assert.Equal(["Loose.2001.mkv", "Loose.2001.srt"], rows["Loose.2001"].Item.LooseFiles);
        Assert.Equal("Holds titles", rows["__Ana Anić"].Status);

        main.OnlyUntitled = true;
        Assert.Equal(3, main.Items.Count);
        Assert.All(main.Items, r => Assert.True(r.IsUntitled));

        // A folder of titles is no title, but it can be a source.
        main.OnlyUntitled = false;
        main.SelectedItem = main.Items.Single(r => r.Status == "Holds titles");
        Assert.False(main.AnalyzeCommand.CanExecute(null));
        main.AddAsSourceCommand.Execute(null);
        await main.Pending;
        Assert.Equal("Inner", Assert.Single(main.Items).Title);
    }

    [Fact]
    public async Task Details_come_from_the_text_file()
    {
        PutTitled("Šuma", 1995, 8.1);
        Directory.CreateDirectory(Path.Combine(Films, "_No file  (2002) IMDB-7.1 Drama"));
        var main = await MainAsync(Films);
        main.SelectedItem = main.Items.Single(r => r.Title == "Šuma");
        await Until(() => main.Details is not null);
        Assert.Equal(("Šuma", "Žaba krekeće."), (main.Details!.Title, main.Details.Plot));
        Assert.Contains(new Fact("Directors", "Ana Anić"), main.Details.Facts);

        main.SelectedItem = main.Items.Single(r => r.Title == "No file");
        await Until(() => main.Details!.Title == "No file");
        Assert.Contains("no text file", main.Details!.Message);
    }

    [Fact]
    public async Task Sorting_keeps_the_selection_and_puts_the_unknown_last()
    {
        PutTitled("B", 1995, 8);
        PutTitled("A", 2001, 7);
        Put("C.1990/a.mkv");
        var main = await MainAsync(Films);
        main.SelectedItem = main.Items[0];
        main.SortBy(SortColumn.Rating);
        Assert.Equal(["A", "B", "C.1990"], main.Items.Select(r => r.Title));
        main.SortBy(SortColumn.Rating);
        Assert.Equal(["B", "A", "C.1990"], main.Items.Select(r => r.Title));
        Assert.Equal("A", main.SelectedItem!.Title);
        main.SortBy(SortColumn.Year);
        Assert.Equal(["B", "A", "C.1990"], main.Items.Select(r => r.Title));
    }

    [Fact]
    public async Task A_whole_drive_is_a_source_like_any_other()
    {
        Put("Heat.1995/a.mkv");
        Put("$RECYCLE.BIN/a.mkv");
        Molim.Core.Roots.ForTest.Value = new() { Root = Films };
        var main = await MainAsync(Films);
        Assert.Null(main.Notice);
        main.SelectedItem = Assert.Single(main.Items);
        Assert.True(main.AnalyzeCommand.CanExecute(null));
        Assert.Contains("F2", main.AnalyzeHint);
        Assert.True(main.UpdateFolderCommand.CanExecute(Molim.Processing.UpdateKind.Prefixes));
        _desktop.Dialog = analyze =>
        {
            analyze.LookUpCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            analyze.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        };
        await Task.Run(() => main.AnalyzeCommand.ExecuteAsync(null));
        Assert.Contains("has its title now", main.Done);
        Assert.NotNull(main.LastChange);
    }

    [Fact]
    public async Task On_the_drive_of_Windows_the_window_says_why_nothing_can_be_changed()
    {
        Put("Heat.1995/a.mkv");
        Molim.Core.Roots.ForTest.Value = new() { Root = Films, IsWindows = true };
        var main = await MainAsync(Films);
        main.SelectedItem = Assert.Single(main.Items);
        Assert.Contains("Windows is installed", main.Notice);
        Assert.Contains("Windows is installed", main.AnalyzeHint);
        Assert.False(main.AnalyzeCommand.CanExecute(null));
        Assert.False(main.UpdateFolderCommand.CanExecute(Molim.Processing.UpdateKind.Prefixes));
    }

    [Fact]
    public async Task Says_why_Analyze_is_not_available()
    {
        Put("Heat.1995.mkv");
        Put("Heat.1995/readme.txt");
        Put("__Ronin  (1998) IMDB-8.0/a.mkv");
        Put("Actors/__Ronin  (1998) IMDB-8.0/a.mkv");
        var main = await MainAsync(Films);
        Assert.Contains("Select a line", main.AnalyzeHint);
        string Hint(Func<ItemRow, bool> which)
        {
            main.SelectedItem = main.Items.Single(which);
            return main.AnalyzeHint;
        }
        Assert.Contains("folder or file with that name is already here", Hint(r => r.Item.State == ItemState.Blocked));
        Assert.Contains("has its title already", Hint(r => r.Item.State == ItemState.Titled));
        Assert.Contains("holds titles", Hint(r => r.Item.State == ItemState.Group));
        Assert.Contains("F2", Hint(r => r.IsUntitled));
    }

    [Fact]
    public async Task The_same_place_under_two_names_is_added_once()
    {
        Directory.CreateDirectory(Films);
        Molim.Core.Roots.ForTest.Value = new() { Root = Films, Shares = { [Films] = @"\\molim.invalid\video" } };
        var main = await MainAsync(Films);
        _desktop.Picked = @"\\molim.invalid\video";
        main.AddSourceCommand.Execute(null);
        await main.Pending;
        Assert.Single(main.Sources);
        Assert.Contains("is the same place as", main.Done);
    }

    [Fact]
    public async Task A_slow_source_does_not_replace_a_later_one()
    {
        using var slow = new ManualResetEventSlim();
        LibraryItem Item(string name) => new() { Name = name, Title = name, State = ItemState.Untitled };
        new SettingsStore(Data).Save(new AppSettings { Sources = ["slow", "fast"] });
        var main = new MainViewModel(Data, _desktop, _lookups, read: (source, _) =>
        {
            if (source == "slow")
                slow.Wait();
            return [Item(source)];
        });
        var first = main.Pending;
        main.SelectedSource = main.Sources[1];
        await main.Pending;
        slow.Set();
        await first;
        Assert.Equal("fast", Assert.Single(main.Items).Title);
        Assert.False(main.IsReading);
    }

    // ----------------------------------------------------------------------- //
    // Analyze
    // ----------------------------------------------------------------------- //

    private AnalyzeViewModel Analyze(string name, bool series = false) => new(
        Films, LibraryContents.Read(Films).Single(i => i.Name == name) with { IsSeries = series }, _lookups, Path.Combine(Data, "logs"));

    [Fact]
    public async Task Ok_does_what_is_shown_and_the_list_keeps_its_place()
    {
        PutTitled("Aaa", 1990, 7);
        Put("Heat.1995.1080p/a.mkv");
        Put("Inception.2010/b.mkv");
        var main = await MainAsync(Films);
        main.SelectedItem = main.Items.Single(r => r.Title.StartsWith("Heat", StringComparison.Ordinal));
        var before = Snapshot();
        _desktop.Dialog = dialog =>
        {
            Assert.Equal(("Heat", "1995", false), (dialog.Title, dialog.Year, dialog.IsSeries));
            Assert.False(dialog.ApplyCommand.CanExecute(null));
            dialog.LookUpCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert.Equal("__Heat  (1995) IMDB-8.7 Action,  CAST - Keanu Reeves,", dialog.NewName);
            Assert.Equal(["Write Film data - Heat (1995).txt", "Rename the folder"], dialog.Steps);
            Assert.Equal(before, Snapshot());
            dialog.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        };
        await main.AnalyzeCommand.ExecuteAsync(null);

        Assert.Equal(("Heat", "Movie"), (main.SelectedItem!.Title, main.SelectedItem.Kind));
        Assert.Contains("Heat", main.Done);
        Assert.True(File.Exists(Path.Combine(Films, main.SelectedItem.Item.Name, "Film data - Heat (1995).txt")));
        Assert.True(Directory.Exists(Path.Combine(Films, "Inception.2010")));
        Assert.Equal(2, File.ReadAllLines(Assert.Single(Directory.GetFiles(Path.Combine(Data, "logs")))).Length);

        // With the filter on, the next one is selected.
        main.OnlyUntitled = true;
        main.SelectedItem = Assert.Single(main.Items);
        _desktop.Dialog = dialog => dialog.CloseCommand.Execute(null);
        await main.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(Path.Combine(Films, "Inception.2010")));
    }

    [Fact]
    public async Task A_loose_file_gets_a_folder()
    {
        Put("Loose.2001.mkv");
        Put("Loose.2001.srt");
        var analyze = Analyze("Loose.2001");
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.StartsWith("Make the folder and move 2 files into it", analyze.Steps[0]);
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied);
        Assert.Equal(["Film data - Loose (2001).txt", "Loose.2001.mkv", "Loose.2001.srt"],
            Directory.GetFiles(Path.Combine(Films, analyze.NewName!)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_wrong_match_can_be_corrected()
    {
        Put("Some.Junk.1995/a.mkv");
        _lookups.Fake.NotFound.Add("Some Junk");
        var analyze = Analyze("Some.Junk.1995");
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.Contains("No movie was found for \"Some Junk\" (1995)", analyze.Problem);
        Assert.False(analyze.ApplyCommand.CanExecute(null));

        (analyze.Title, analyze.Year) = ("Heat", "1986");
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.StartsWith("__Heat  (1986)", analyze.NewName);
        Assert.True(analyze.ApplyCommand.CanExecute(null));

        // What is shown no longer fits the fields, so it takes another look.
        analyze.Year = "1995";
        Assert.True(analyze.IsStale);
        Assert.False(analyze.ApplyCommand.CanExecute(null));
        analyze.Year = "1986 ";
        Assert.True(analyze.ApplyCommand.CanExecute(null));

        analyze.IsMovie = false;
        Assert.False(analyze.ApplyCommand.CanExecute(null));
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.Contains("(2008, 5 seasons)", analyze.NewName);
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(Path.Combine(Films, analyze.NewName!)));
    }

    [Theory, InlineData("95"), InlineData("abcd")]
    public async Task A_wrong_year_is_said(string year)
    {
        Put("Heat.1995/a.mkv");
        var analyze = Analyze("Heat.1995");
        analyze.Year = year;
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.Contains("four digits", analyze.Problem);
        Assert.Equal(0, _lookups.Fake.Calls);
    }

    [Fact]
    public async Task Failures_get_plain_messages()
    {
        Put("Heat.1995/a.mkv");
        _lookups.Fake.NotFound.Add("Heat");
        var analyze = Analyze("Heat.1995");
        async Task<string> ProblemAsync()
        {
            await analyze.LookUpCommand.ExecuteAsync(null);
            Assert.False(analyze.ApplyCommand.CanExecute(null));
            return analyze.Problem!;
        }

        _lookups.Failure = new LookupException("OMDb request failed: no such host");
        Assert.Contains("Check the internet connection", await ProblemAsync());
        _lookups.Failure = new LookupAuthException("OMDb rejected the API key (401).");
        Assert.Contains("not accepted", await ProblemAsync());
        _lookups.Failure = new LookupNotFoundException("nothing");
        Assert.Contains("No movie was found", await ProblemAsync());
        _lookups.Missing = true;
        Assert.Contains("OMDB_API_KEY", await ProblemAsync());
        (_lookups.Missing, _lookups.Failure) = (false, null);

        // Half an answer is shown with a warning.
        _lookups.Fake.NotFound.Clear();
        _lookups.Failure = new LookupException("TMDb HTTP 500");
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.Contains("Something may be missing", analyze.Note);
        Assert.True(analyze.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_name_that_is_taken_is_said()
    {
        Put("Heat.1995/a.mkv");
        Directory.CreateDirectory(Path.Combine(Films, "__Heat  (1995) IMDB-8.7 Action,  CAST - Keanu Reeves,"));
        var analyze = Analyze("Heat.1995");
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.Contains("another folder", analyze.Problem);
        Assert.False(analyze.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_folder_that_changed_after_the_preview_is_left_alone()
    {
        Put("Heat.1995/a.mkv");
        var analyze = Analyze("Heat.1995");
        await analyze.LookUpCommand.ExecuteAsync(null);
        Put("Heat.1995/new.srt");
        var before = Snapshot();
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.False(analyze.IsApplied);
        Assert.Contains("Nothing was changed", analyze.Problem);
        Assert.False(analyze.ApplyCommand.CanExecute(null));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_lookup_can_be_stopped()
    {
        Put("Heat.1995/a.mkv");
        _lookups.Hang = true;
        var analyze = Analyze("Heat.1995");
        var lookup = analyze.LookUpCommand.ExecuteAsync(null);
        Assert.True(analyze.IsLookingUp);
        Assert.False(analyze.LookUpCommand.CanExecute(null));
        analyze.CancelLookUpCommand.Execute(null);
        await lookup;
        Assert.Contains("stopped", analyze.Problem);
        Assert.False(analyze.IsBusy);
        Assert.True(Directory.Exists(Path.Combine(Films, "Heat.1995")));
    }

    // ----------------------------------------------------------------------- //

    private sealed class FakeDesktop : IDesktop
    {
        public string? Picked { get; set; }
        public Action<AnalyzeViewModel> Dialog { get; set; } = _ => Assert.Fail("no dialog was expected");

        public string? PickFolder(string title) => Picked;
        public string? PickFile(string title, string filter) => null;
        public void OpenLink(Uri link) => Assert.Fail("no page was expected");
        public void ShowKeys(KeysViewModel keys) => Assert.Fail("no keys were expected");
        public string? PickNewFile(string title, string name) => null;
        public void OpenFolder(string path) => Assert.True(Directory.Exists(path));
        public void UseTheme(bool dark) { }
        public void ShowAnalyze(AnalyzeViewModel analyze) => Dialog(analyze);
        public void ShowCovers(CoversViewModel covers) => Assert.Fail("no covers were expected");
        public void ShowUndo(UndoViewModel undo) => Assert.Fail("no undo was expected");
        public void ShowUpdate(UpdateViewModel update) => Assert.Fail("no update was expected");
    }

    private sealed class FakeLookupSource : ILookupSource, ITitleLookup
    {
        private Action<LookupException> _failed = _ => { };

        public FakeLookup Fake { get; } = new();
        public LookupException? Failure { get; set; }
        public bool Missing { get; set; }
        public bool Hang { get; set; }

        public ITitleLookup Create(Action<LookupException> failed)
        {
            _failed = failed;
            return Missing ? throw new MissingKeysException("Missing: OMDB_API_KEY.") : this;
        }

        public async Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default)
        {
            if (Hang)
                await Task.Delay(Timeout.Infinite, cancel);
            if (Failure is not null)
                _failed(Failure);
            return await Fake.FindMovieAsync(title, year, cancel);
        }

        public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => Fake.FindSeriesAsync(title, cancel);
        public Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default) => Fake.RefreshMovieAsync(imdbId, name, cancel);
        public Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default) => Fake.RefreshSeriesAsync(imdbId, name, cancel);
        public string Redact(string text) => text;
        public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => Task.FromResult<byte[]?>(null);
    }
}
