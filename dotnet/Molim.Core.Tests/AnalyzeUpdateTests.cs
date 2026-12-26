using Molim.Core.Lookup;
using Molim.Processing;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>Analyze for a folder that has its text file already. All titles and people are made up.</summary>
public sealed class AnalyzeUpdateTests : IDisposable
{
    private const string Folder = "Luka.1995.1080p";
    private const string File1 = "Film data - Luka (1995).txt";
    private static readonly DateOnly Old = new(2024, 1, 2);

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly Source _source = new();

    private string Films => Path.Combine(_root, "Films");
    private string Logs => Path.Combine(_root, "logs");

    public AnalyzeUpdateTests() => Put($"{Folder}/a.mkv", "video");

    public void Dispose()
    {
        Roots.ForTest.Value = null;
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private static MovieData Movie(double rating = 8.3, int votes = 1300, string id = "tt0000001") => new()
    {
        Name = "Luka", ImdbName = "Luka", Year = 1995, Rating = rating, Votes = votes, ImdbId = id, Genres = "Drama, ", Directors = "Ana Uzorak", CastLeads = "Mia, ", CastComplete = "Mia, ", Plot = "Žaba krekeće.",
    };

    private static SeriesData Series(double episode = 8, int episodes = 2) => new()
    {
        Name = "Pošta", ImdbName = "Pošta", Year = 2018, SeasonCount = 2, Rating = 8.4, Votes = 90, ImdbId = "tt0000002", Genres = "Drama, ", CastLeads = "Mia, ", CastComplete = "Mia, ", Plot = "P",
        Seasons = [.. Enumerable.Range(1, 2).Select(n => new SeasonData
        {
            Number = n, EpisodeCount = episodes, Episodes = [.. Enumerable.Range(1, episodes).Select(e => new EpisodeData { Number = e, Title = $"Žuta {e}", Rating = n == 1 ? episode : 7, Year = 2018 })],
        })],
    };

    private sealed class Source : ILookupSource, ITitleLookup
    {
        public MovieData Movie { get; set; } = AnalyzeUpdateTests.Movie();
        public SeriesData Series { get; set; } = AnalyzeUpdateTests.Series();

        public ITitleLookup Create(Action<LookupException> failed) => this;
        public Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default) => Task.FromResult<MovieData?>(Movie);
        public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => Task.FromResult<SeriesData?>(Series);
        public Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default) => throw new NotSupportedException();
        public string Redact(string text) => text;
        public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => Task.FromResult<byte[]?>(null);
    }

    private string Put(string path, string text)
    {
        path = Path.Combine(Films, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        return path;
    }

    private string PutOld(MovieData movie, string more = "") => Put($"{Folder}/{File1}", TitleFiles.ForMovie(movie, Old).Text + more);

    /// <summary>Every file with its bytes and its time.</summary>
    private string[] Tree() => [.. Directory.EnumerateFileSystemEntries(Films, "*", SearchOption.AllDirectories)
        .Select(p => $"{Path.GetRelativePath(Films, p)}|{(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) + File.GetLastWriteTimeUtc(p).Ticks : "")}").Order(StringComparer.Ordinal)];

    private async Task<AnalyzeViewModel> LookUpAsync(string name = Folder, bool series = false)
    {
        var analyze = new AnalyzeViewModel(Films, LibraryContents.Read(Films).Single(i => i.Name == name) with { IsSeries = series }, _source, Logs);
        await analyze.LookUpCommand.ExecuteAsync(null);
        return analyze;
    }

    private void Undo() => ChangeUndoer.Undo(ChangeUndoer.Prepare(ChangeHistory.Read(Logs)[0]));

    // ----------------------------------------------------------------------- //

    [Theory, InlineData(false), InlineData(true)]
    public async Task Update_replaces_the_file_and_Undo_brings_it_back_exactly(bool isRoot)
    {
        if (isRoot)
            Roots.ForTest.Value = new() { Root = Films };
        PutOld(Movie(8.1, 1200));
        var before = Tree();
        var analyze = await LookUpAsync();
        Assert.Null(analyze.Problem);
        Assert.Null(analyze.Note);
        Assert.Equal((true, "_Update", "What Update will do"), (analyze.IsUpdate, analyze.ApplyText, analyze.StepsLabel));
        Assert.Contains($"Replace {File1} with the fresh data", analyze.Steps[0]);
        Assert.Equal(2, analyze.Steps.Count);
        Assert.Equal(["Rating", "Votes", "Saved on"], analyze.Differences.Select(d => d.Split(':')[0]));
        Assert.Equal(before, Tree());

        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied, analyze.Problem);
        var folder = Assert.Single(Directory.GetDirectories(Films));
        Assert.Contains("Luka  (1995) IMDB-8.3", folder);
        Assert.Contains("1300", File.ReadAllText(Path.Combine(folder, File1)));
        Assert.Equal(2, Directory.GetFiles(folder).Length);

        Undo();
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Another_IMDb_id_and_other_lines_are_warned_about()
    {
        PutOld(Movie(8.1, 1200, "tt0000009"), "\r\nWatched with Iva");
        var path = Path.Combine(Films, Folder, File1);
        File.WriteAllText(path, File.ReadAllText(path).Replace("MovieID:", "Watched: 2024\r\nMovieID:", StringComparison.Ordinal));
        Put($"{Folder}/Film data - Luka 2 (1999).txt", "older");
        var analyze = await LookUpAsync();
        Assert.Contains("about another title: tt0000009, and this one is tt0000001", analyze.Note);
        Assert.Contains("will be lost: \"Watched: 2024\"", analyze.Note);
        Assert.Contains("at the end of the old text file is kept", analyze.Note);
        Assert.Contains("Another text file stays as it is: Film data - Luka 2 (1999).txt", analyze.Note);
        Assert.Contains("IMDb id: tt0000009 → tt0000001", analyze.Differences);
        await analyze.ApplyCommand.ExecuteAsync(null);
        var folder = Assert.Single(Directory.GetDirectories(Films));
        Assert.EndsWith("Watched with Iva", File.ReadAllText(Path.Combine(folder, File1)));
        Assert.Equal("older", File.ReadAllText(Path.Combine(folder, "Film data - Luka 2 (1999).txt")));
    }

    [Fact]
    public async Task What_only_the_old_file_knows_stays_when_it_is_the_same_title()
    {
        PutOld(Movie());
        _source.Movie.Plot = null;
        _source.Movie.Directors = "";
        var analyze = await LookUpAsync();
        Assert.Null(analyze.Note);
        await analyze.ApplyCommand.ExecuteAsync(null);
        var text = File.ReadAllText(Path.Combine(Directory.GetDirectories(Films)[0], File1));
        Assert.Contains("Žaba krekeće.", text);
        Assert.Contains("Ana Uzorak", text);
    }

    [Fact]
    public async Task All_files_of_a_series_are_replaced_and_come_back()
    {
        Put("Pošta.S01-S02/a.mkv", "video");
        foreach (var (name, text) in TitleFiles.ForSeries(Series(episode: 6, episodes: 3), Old))
            Put($"Pošta.S01-S02/{name}", text);
        Put("Pošta.S01-S02/Season 7.txt", "SeasonID:    7\r\n");
        var before = Tree();
        var analyze = await LookUpAsync("Pošta.S01-S02", series: true);
        Assert.Null(analyze.Problem);
        Assert.Contains("Replace Series data - Pošta (2018).txt, Season 1.txt, Season 2.txt", analyze.Steps[0]);
        Assert.Contains("Season 1.txt will lose something: it has more episodes than were found", analyze.Note);
        Assert.Contains("stays as it is: Season 7.txt", analyze.Note);
        Assert.Contains("Other data about the episodes: Season 1.txt, Season 2.txt", analyze.Differences);
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied, analyze.Problem);
        Undo();
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task Only_the_season_that_differs_is_replaced()
    {
        Put("Pošta.S01-S02/a.mkv", "video");
        foreach (var (name, text) in TitleFiles.ForSeries(Series(episode: 6), Old).Skip(1))
            Put($"Pošta.S01-S02/{name}", text);
        var analyze = await LookUpAsync("Pošta.S01-S02", series: true);
        Assert.StartsWith("Replace Season 1.txt with", analyze.Steps[0]);
        Assert.Equal("Write Series data - Pošta (2018).txt", analyze.Steps[1]);
    }

    [Theory]
    [InlineData("foreign", "not from MoLiM"), InlineData("binary", "not from MoLiM"), InlineData("read-only", "read-only"), InlineData("folder", "there is a folder")]
    public async Task What_is_not_to_be_replaced_still_blocks(string what, string message)
    {
        switch (what)
        {
            case "foreign": Put($"{Folder}/{File1}", "my notes"); break;
            case "binary": Put($"{Folder}/{File1}", "MovieID:\0"); break;
            case "read-only": File.SetAttributes(PutOld(Movie()), FileAttributes.ReadOnly); break;
            default: Directory.CreateDirectory(Path.Combine(Films, Folder, File1)); break;
        }
        var before = Tree();
        var analyze = await LookUpAsync();
        Assert.Contains(message, analyze.Problem);
        Assert.False(analyze.IsUpdate);
        Assert.False(analyze.ApplyCommand.CanExecute(null));
        Assert.Equal(before, Tree());
    }

    [Theory, InlineData(File1), InlineData("a.mkv")]
    public async Task With_an_open_file_everything_stays_as_it_was(string open)
    {
        if (!OperatingSystem.IsWindows())
            return;
        // With the video open only the last step fails, and the text file is put back.
        var path = PutOld(Movie(8.1));
        var before = Tree();
        var analyze = await LookUpAsync();
        using (File.Open(Path.Combine(Films, Folder, open), FileMode.Open, FileAccess.Read, FileShare.Read))
            await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.False(analyze.IsApplied);
        Assert.Contains($"in use: {open}", analyze.Problem);
        Assert.Equal(before, Tree());
        Assert.True(File.Exists(path));
        Assert.Empty(ChangeHistory.Read(Logs));

        await analyze.LookUpCommand.ExecuteAsync(null);
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied, analyze.Problem);
    }

    [Fact]
    public async Task A_file_that_changed_after_the_preview_is_left_alone()
    {
        PutOld(Movie(8.1));
        var analyze = await LookUpAsync();
        PutOld(Movie(8.1), "\r\nnew");
        var before = Tree();
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("Nothing was changed", analyze.Problem);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task It_works_after_the_undo_of_an_older_change_that_left_the_file()
    {
        var first = await LookUpAsync();
        await first.ApplyCommand.ExecuteAsync(null);
        // An older log does not say what was written.
        var log = Directory.GetFiles(Logs, "*.jsonl").Single();
        File.WriteAllText(log, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(log), ",\"sha256\":\"[^\"]*\"", ""));
        Undo();
        Assert.True(File.Exists(Path.Combine(Films, Folder, File1)));
        _source.Movie = Movie(8.6);
        var left = Tree();
        var again = await LookUpAsync();
        Assert.True(again.IsUpdate, again.Problem);
        Thread.Sleep(2);
        await again.ApplyCommand.ExecuteAsync(null);
        Assert.True(again.IsApplied, again.Problem);
        Undo();
        Assert.Equal(left, Tree());
    }

    [Fact]
    public async Task A_plan_for_many_titles_still_reports_the_folder()
    {
        PutOld(Movie(8.1));
        var folder = Assert.Single((await new LibraryPlanner(_source).PlanAsync(LibraryKind.Movies, Films)).Folders);
        Assert.Equal(PlanStatus.Blocked, folder.Status);
        Assert.Contains("would be overwritten", folder.Message);
    }

    [Fact]
    public async Task Without_a_text_file_it_is_the_usual_OK()
    {
        var analyze = await LookUpAsync();
        Assert.Equal((false, "_OK, rename it"), (analyze.IsUpdate, analyze.ApplyText));
        Assert.Empty(analyze.Differences);
        // The same data of today needs no change either.
        Put($"{Folder}/{File1}", TitleFiles.ForMovie(Movie(), DateOnly.FromDateTime(DateTime.Now)).Text);
        analyze = await LookUpAsync();
        Assert.False(analyze.IsUpdate);
        Assert.Equal("Rename the folder", Assert.Single(analyze.Steps));
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied, analyze.Problem);
    }
}
