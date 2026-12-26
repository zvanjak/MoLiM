using System.Net;
using Microsoft.Data.Sqlite;
using Molim.Core.Lookup;
using Molim.Processing;
using Molim.Store;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>Covers: from TMDb, in the database, and in the window. All titles and pictures are made up, and there is no network.</summary>
public sealed partial class CoverTests : IDisposable
{
    private const string Address = "https://image.tmdb.org/t/p/w342/abc.png";

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly Clock _clock = new();
    private readonly Source _source = new();

    private string Films => Path.Combine(_root, "Films");
    private string Data => Path.Combine(_root, "data");
    private string Database => Path.Combine(Data, "library.db");
    private CoverStore Store => new(Database, _clock);

    public void Dispose() => TestFolder.Delete(_root);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>The start of a picture file, which is all that is looked at, and then a number to tell it from others.</summary>
    private static byte[] Picture(int number = 1)
    {
        var file = Jpeg(342, 513);
        file[^1] = (byte)number;
        return file;
    }

    private static byte[] Png(int number = 1, int width = 342, int height = 513)
    {
        var file = new byte[200];
        byte[] start = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height];
        start.CopyTo(file, 0);
        file[^1] = (byte)number;
        return file;
    }

    private static byte[] Jpeg(int width, int height)
    {
        var file = new byte[200];
        byte[] start = [0xff, 0xd8, 0xff, 0xe0, 0, 4, 1, 2, 0xff, 0xc2, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3];
        start.CopyTo(file, 0);
        return file;
    }

    // ----------------------------------------------------------------------- //
    // What is taken for a cover

    [Theory]
    [InlineData("https://image.tmdb.org/t/p/w500/aB_c-1.jpg", "https://image.tmdb.org/t/p/w342/aB_c-1.jpg")]
    [InlineData("https://image.tmdb.org/t/p/original/a.png", "https://image.tmdb.org/t/p/w342/a.png")]
    [InlineData("http://image.tmdb.org/t/p/w500/a.jpg", null), InlineData("https://image.tmdb.org.example.com/t/p/w500/a.jpg", null)]
    [InlineData("https://example.com/t/p/w500/a.jpg", null), InlineData("https://image.tmdb.org:444/t/p/w500/a.jpg", null)]
    [InlineData("https://image.tmdb.org/t/p/w500/../x.jpg", null), InlineData("https://image.tmdb.org/t/p/w500/a.svg", null)]
    [InlineData("https://me@image.tmdb.org/t/p/w500/a.jpg", null), InlineData("https://image.tmdb.org/t/p/w500/a.jpg?x=1", null)]
    [InlineData("", null), InlineData(null, null)]
    public void Only_pictures_of_TMDb_are_asked_for(string? address, string? asked) => Assert.Equal(asked, Cover.AddressOf(address)?.AbsoluteUri);

    [Fact]
    public void Only_real_pictures_of_a_sensible_size_are_taken()
    {
        Assert.Equal((342, 513), Cover.SizeOf(Png()));
        Assert.Equal((342, 512), Cover.SizeOf(Jpeg(342, 512)));
        Assert.Null(Cover.SizeOf(Png(width: 1, height: 1)));
        Assert.Null(Cover.SizeOf(Jpeg(9000, 9000)));
        Assert.Null(Cover.SizeOf([]));
        Assert.Null(Cover.SizeOf(System.Text.Encoding.UTF8.GetBytes(new string('<', 500))));
        Assert.Null(Cover.SizeOf([.. Picture(), .. new byte[Cover.LargestFile]]));
        // Cut off in the middle, or only the start of one.
        Assert.Null(Cover.SizeOf([0xff, 0xd8, .. Enumerable.Repeat((byte)0xff, 200)]));
    }

    // ----------------------------------------------------------------------- //
    // From TMDb

    private CoverSource Lookup(FakeHttp http, string tmdb = "madeup-tmdb") => new(() => new("madeup-omdb", tmdb), Path.Combine(_root, "cache"), http, new ApiOptions
    {
        Throttle = TimeSpan.Zero, Retries = 0, Delay = (_, _) => Task.CompletedTask,
    });

    private static HttpResponseMessage File1(byte[] file) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(file) };

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_cover_is_found_by_id_at_TMDb_alone(bool isSeries)
    {
        var http = new FakeHttp(r => r.RequestUri!.Host == "image.tmdb.org" ? File1(Picture(7))
            : FakeHttp.Json("""{"movie_results":[{"id":1,"poster_path":"/movie.jpg"}],"tv_results":[{"id":2,"poster_path":"/tv.jpg"}]}"""));
        using var lookup = Lookup(http);
        var found = await lookup.FindAsync("tt0000001", isSeries);
        Assert.Equal(CoverAnswer.Found, found.Answer);
        Assert.Equal(Picture(7), found.Image);
        Assert.Equal($"https://image.tmdb.org/t/p/w342/{(isSeries ? "tv" : "movie")}.jpg", found.Address);
        Assert.Equal(["api.themoviedb.org", "image.tmdb.org"], http.Requests.Select(r => r.Host));
        // The picture server gets no key.
        Assert.Empty(http.Requests[1].Query);
    }

    [Fact]
    public async Task An_address_that_is_kept_already_saves_the_question()
    {
        new LookupCache(Path.Combine(_root, "cache"), TimeSpan.FromDays(30), TimeProvider.System, null)
            .Store("tt0000001", new MovieData { Name = "Luka", ImdbId = "tt0000001", CoverUrl = "https://image.tmdb.org/t/p/w500/kept.jpg" });
        var http = new FakeHttp(_ => File1(Picture()));
        using var lookup = Lookup(http, tmdb: "");
        Assert.Equal("https://image.tmdb.org/t/p/w342/kept.jpg", (await lookup.FindAsync("tt0000001", false)).Address);
        Assert.Single(http.Requests);
        // Without it there is no key to ask with.
        Assert.Equal(CoverAnswer.NoKey, (await lookup.FindAsync("tt0000002", false)).Answer);
        Assert.Single(http.Requests);
    }

    [Theory]
    [InlineData("""{"movie_results":[{"id":1,"poster_path":null}]}""", 200, CoverAnswer.None), InlineData("{}", 200, CoverAnswer.None)]
    [InlineData("{}", 401, CoverAnswer.NoKey), InlineData("{}", 500, CoverAnswer.Failed), InlineData("no json", 200, CoverAnswer.Failed)]
    [InlineData("""{"movie_results":[{"id":1,"poster_path":"/page.jpg"}]}""", 200, CoverAnswer.Failed)]
    [InlineData("""{"movie_results":[{"id":1,"poster_path":"@example.com/x.jpg"}]}""", 200, CoverAnswer.Failed)]
    public async Task What_goes_wrong_is_no_error(string answer, int status, CoverAnswer expected)
    {
        var http = new FakeHttp(r => r.RequestUri!.Host == "image.tmdb.org" ? FakeHttp.Json("<html>not a picture, but a page of some length that says so, over and over, until it is long enough</html>") : FakeHttp.Json(answer, (HttpStatusCode)status));
        using var lookup = Lookup(http);
        var found = await lookup.FindAsync("tt0000001", false);
        Assert.Equal(expected, found.Answer);
        Assert.Null(found.Image);
    }

    [Fact]
    public async Task Without_a_network_it_fails_quietly()
    {
        using var lookup = Lookup(new FakeHttp(_ => throw new HttpRequestException("no network")));
        Assert.Equal(CoverAnswer.Failed, (await lookup.FindAsync("tt0000001", false)).Answer);
        Assert.Null(await lookup.LoadAsync(Address));
    }

    // ----------------------------------------------------------------------- //
    // The database

    private static TitleRecord Title(string id = "tt0000001") => new() { Kind = TitleKind.Movie, Name = "Luka", ImdbId = id, Year = 1995, SavedOn = "2024-01-02" };

    [Fact]
    public void A_library_from_before_gets_the_table_after_a_copy_and_keeps_all()
    {
        Directory.CreateDirectory(Data);
        using (var library = new LibraryStore(Database))
        {
            library.Save(Title());
            library.Commit();
        }
        var before = Dump(Database);
        Assert.Null(Store.Read("tt0000001"));
        Assert.Equal(before, Dump(Database));

        Store.Save("tt0000001", TitleKind.Movie, Picture(), Address);
        Store.Save("tt0000002", TitleKind.Series, Picture(2), Address);
        var copy = Assert.Single(Directory.GetFiles(Path.Combine(Data, "backups")));
        Assert.Equal("library.before-covers-20260301-120000.db", Path.GetFileName(copy));
        Assert.Equal(before, Dump(copy));
        Assert.Equal(before, Dump(Database).Where(l => !l.Contains("cover", StringComparison.Ordinal)));
        Assert.Equal(Picture(2), Store.Read("tt0000002")!.Image);
        Assert.Equal((Address, _clock.Now), (Store.Read("tt0000001")!.Address, Store.Read("tt0000001")!.SavedAt));
        // The Python version looks at this number and nothing else.
        Assert.Equal(1L, Scalar("PRAGMA user_version"));
        Assert.Equal("movie 342 513", Scalar("SELECT kind || ' ' || width || ' ' || height FROM covers WHERE imdb_id = 'tt0000001'"));
        Assert.Equal("Luka", Assert.Single(LibraryReader.Read(Database)).Name);
    }

    [Fact]
    public void No_picture_never_takes_the_place_of_one_but_age_does()
    {
        Store.Save("tt0000001", TitleKind.Movie, Picture(), Address);
        Store.Save("tt0000002", TitleKind.Movie, null, null);
        _clock.Now += TimeSpan.FromDays(100);
        Store.Save("tt0000001", TitleKind.Movie, null, null);
        Assert.NotNull(Store.Read("tt0000001")!.Image);
        Assert.Null(Store.Read("tt0000002")!.Image);
        Store.Save("tt0000002", TitleKind.Movie, Picture(3), Address);
        Assert.Equal(Picture(3), Store.Read("tt0000002")!.Image);

        // TMDb allows 6 months.
        _clock.Now += TimeSpan.FromDays(81);
        Assert.Null(Store.Read("tt0000001"));
        Assert.Equal(["tt0000002"], Store.ReadAll().Keys);
        Store.RemoveOld();
        Assert.Equal(1L, Scalar("SELECT count(*) FROM covers"));
        Assert.Throws<ArgumentException>(() => Store.Save("tt0000003", TitleKind.Movie, new byte[300], Address));
    }

    [Fact]
    public async Task A_file_that_is_no_library_stays_as_it_is()
    {
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(Database, "somebody's file");
        Assert.Throws<StoreException>(() => Store.Save("tt0000001", TitleKind.Movie, Picture(), Address));
        var covers = new CoverService(Data, _source, _clock);
        covers.RemoveOld();
        Assert.Null(covers.Read("tt0000001", null).Image);
        await covers.FetchAsync("tt0000001", false, null);
        Assert.False(covers.ShouldFetch("tt0000001", covers.Read("tt0000001", null)));
        Assert.Equal("somebody's file", await File.ReadAllTextAsync(Database));
    }

    [Fact]
    public async Task Reading_the_folders_again_keeps_the_covers_and_covers_alone_are_no_reading()
    {
        PutTitled("Luka", "tt0000001");
        Store.Save("tt0000001", TitleKind.Movie, Picture(), Address);
        Store.Save("tt0000099", TitleKind.Movie, Picture(9), Address);
        var main = Main();
        await main.Pending;
        main.Screen = 1;
        await main.Statistics.Pending;
        Assert.True(main.Statistics.IsFirstTime);

        var library = new LibraryData(Data, _clock);
        library.Update(library.LoadState(), [Films], _ => { }, default);
        library.Update(library.LoadState(), [Films], _ => { }, default);
        Assert.Single(library.ReadTitles());
        Assert.Equal(Picture(), Store.Read("tt0000001")!.Image);
        Assert.Equal(Picture(9), Store.Read("tt0000099")!.Image);
    }

    [Fact]
    public async Task Many_can_make_the_library_and_read_it_at_the_same_time()
    {
        for (var round = 0; round < 10; round++)
        {
            var path = Path.Combine(_root, $"new{round}", "library.db");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await Parallel.ForEachAsync(Enumerable.Range(1, 12), new ParallelOptions { MaxDegreeOfParallelism = 12 }, (i, _) =>
            {
                var store = new CoverStore(path, _clock);
                if (i % 3 == 0)
                    new LibraryStore(path).Dispose();
                else if (i % 3 == 1)
                    store.Save($"tt{i:0000000}", TitleKind.Movie, Picture(i), Address);
                else
                    store.ReadAll();
                return ValueTask.CompletedTask;
            });
            Assert.Equal(4, new CoverStore(path, _clock).ReadAll().Count);
        }
    }

    [Fact]
    public async Task A_broken_library_is_said_when_many_covers_are_wanted()
    {
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(Database, "somebody's file, long enough to be read as something");
        PutTitled("Luka", "tt0000001");
        var covers = new CoversViewModel("Films", _ => new UpdateRequest(UpdateKind.Refresh, Films, Directory.GetDirectories(Films)), new CoverService(Data, _source, _clock));
        await covers.Pending;
        Assert.Contains("library.db", covers.Problem);
        Assert.Null(covers.Done);
        Assert.Empty(_source.Asked);
    }

    // ----------------------------------------------------------------------- //
    // cover.jpg in the folder

    private string CoverOf(string title) => Path.Combine(Directory.GetDirectories(Films).Single(d => LibraryContents.Read(Films).Any(i => i.Title == title && i.Name == Path.GetFileName(d))), "cover.jpg");

    [Fact]
    public async Task A_kept_cover_goes_to_the_folder_without_a_download()
    {
        PutTitled("Luka", "tt0000001");
        PutTitled("Most", "tt0000002");
        Store.Save("tt0000001", TitleKind.Movie, Picture(1), Address);
        Store.Save("tt0000002", TitleKind.Movie, Picture(2), Address);
        var kept = _clock.Now;
        _clock.Now += TimeSpan.FromDays(100);
        CoversViewModel? shown = null;
        var main = Main(new Desktop { Covers = c => shown = c });
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.Equal(Picture(1), File.ReadAllBytes(CoverOf("Luka")));
        await main.FolderCoversCommand.ExecuteAsync(null);
        Assert.Equal("1 cover saved. 1 of them was in MoLiM's database already.", shown!.Done);
        Assert.Equal(Picture(2), File.ReadAllBytes(CoverOf("Most")));
        Assert.Empty(_source.Asked);
        // Its age is that of the picture, not of the file.
        Assert.Equal(kept, Assert.Single(Store.ReadFiles(ChangeUndoer.HashOf(Picture(1)))).SavedAt);
    }

    [Theory, InlineData("other"), InlineData("large"), InlineData("broken"), InlineData("folder"), InlineData("changed")]
    public async Task Somebodys_own_cover_is_never_touched(string kind)
    {
        PutTitled("Luka", "tt0000001");
        var path = CoverOf("Luka");
        byte[] own = kind switch { "large" => [.. Picture(60), .. new byte[Cover.LargestOwnFile]], "broken" => new byte[500], _ => Picture(60) };
        if (kind == "changed")
        {
            var first = Main();
            await first.Pending;
            await SelectAsync(first, "Luka");
        }
        if (kind == "folder")
            Directory.CreateDirectory(path);
        else
            await File.WriteAllBytesAsync(path, own);
        var before = Snapshot();
        for (var i = 0; i < 2; i++)
        {
            var main = Main(new Desktop { Covers = _ => { } });
            await main.Pending;
            await SelectAsync(main, "Luka");
            Assert.Equal(kind is "other" or "changed" ? Picture(60) : Picture(1), main.Cover);
            await main.FolderCoversCommand.ExecuteAsync(null);
            _clock.Now += TimeSpan.FromDays(160);
        }
        Assert.Equal(before, Snapshot());
        if (kind == "other")
            Assert.Empty(_source.Asked);
    }

    [Fact]
    public async Task Our_own_file_is_renewed_and_stays_when_that_fails()
    {
        PutTitled("Luka", "tt0000001");
        var main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        var path = CoverOf("Luka");
        foreach (var answer in new[] { CoverAnswer.Failed, CoverAnswer.None })
        {
            // Longer than the database keeps it.
            _clock.Now += TimeSpan.FromDays(200);
            _source.Answer = _ => new(answer);
            main = Main();
            await main.Pending;
            Assert.Equal(Picture(1), await Shown());
            Assert.Equal(Picture(1), File.ReadAllBytes(path));
            var asked = _source.Asked.Count;
            main.SelectedItem = null;
            await Shown();
            Assert.Equal(asked, _source.Asked.Count);
        }
        _clock.Now += TimeSpan.FromDays(1);
        _source.Answer = _ => new(CoverAnswer.Found, Picture(8), Address);
        Assert.Equal(Picture(8), await Shown());
        Assert.Equal(Picture(8), File.ReadAllBytes(path));
        var count = _source.Asked.Count;
        await Shown();
        Assert.Equal(count, _source.Asked.Count);
        Assert.Equal(["cover.jpg", "Film data - Luka (1995).txt"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName));

        async Task<byte[]?> Shown()
        {
            main.SelectedItem = null;
            await SelectAsync(main, "Luka");
            return main.Cover;
        }
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_uses_the_kept_copy()
    {
        PutTitled("Luka", "tt0000001");
        var path = CoverOf("Luka");
        // The name is taken by a file that nobody may read or write.
        await using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            for (var i = 0; i < 2; i++)
            {
                var main = Main();
                await main.Pending;
                await SelectAsync(main, "Luka");
                Assert.Equal(Picture(1), main.Cover);
                Assert.Null(main.CoverNote);
            }
        }
        Assert.Single(_source.Asked);
    }

    [Fact]
    public async Task A_cover_that_cannot_be_kept_is_said_once_and_not_loaded_again()
    {
        PutTitled("Luka", "tt0000001");
        PutTitled("Most", "tt0000002");
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(Database, "somebody's file, long enough to be read as something");
        var main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.Contains("could not keep", main.CoverNote);
        await SelectAsync(main, "Most");
        Assert.Null(main.CoverNote);
        await SelectAsync(main, "Luka");
        Assert.Equal(Picture(1), main.Cover);
        Assert.Equal(2, _source.Asked.Count);
        Assert.False(File.Exists(CoverOf("Luka")));
    }

    [Fact]
    public void A_cover_is_written_only_in_the_folder_of_a_title()
    {
        var titled = Path.Combine(Films, PutTitled("Luka", "tt0000001"));
        var untitled = Directory.CreateDirectory(Path.Combine(Films, "Most.1995")).FullName;
        File.Copy(Directory.GetFiles(titled)[0], Path.Combine(untitled, "Film data - Most (1995).txt"));
        var noText = Directory.CreateDirectory(Path.Combine(Films, PutTitled("Nema", "tt0000003"))).FullName;
        File.Delete(Directory.GetFiles(noText).Single());
        File.Copy(Directory.GetFiles(titled)[0], Path.Combine(Films, "Film data - Luka (1995).txt"));
        var service = new CoverService(Data, _source, _clock);
        CoverFileResult Save(string root, string folder, byte[]? image = null) => service.SaveInFolder(new(root, folder), "tt0000001", image ?? Picture(), _clock.Now);
        Assert.Equal(CoverFileResult.NotPossible, Save(Films, untitled));
        Assert.Equal(CoverFileResult.NotPossible, Save(Films, noText));
        Assert.Equal(CoverFileResult.NotPossible, Save(Films, Films));
        Assert.Equal(CoverFileResult.NotPossible, Save(titled, titled));
        Assert.Equal(CoverFileResult.NotPossible, Save(untitled, titled));
        Assert.Equal(CoverFileResult.NotPossible, Save(Films, Path.Combine(Films, "gone")));
        Assert.Equal(CoverFileResult.NotOurs, Save(Films, titled, Png()));
        Assert.Empty(Directory.GetFiles(Films, "*.jpg", SearchOption.AllDirectories));
        Assert.Equal(CoverFileResult.Saved, Save(Films, titled));
        Assert.Empty(Directory.GetFiles(Films, "*.molim-new", SearchOption.AllDirectories));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Undo_of_Analyze_takes_our_cover_away_and_no_other(bool isOwn)
    {
        Directory.CreateDirectory(Films);
        await File.WriteAllTextAsync(Path.Combine(Films, "Luka.1995.mkv"), "a video");
        var before = Snapshot();
        var covers = new CoverService(Data, _source, _clock);
        // Without a poster, so that the cover comes when the title is looked at.
        var analyze = new AnalyzeViewModel(Films, LibraryContents.Read(Films).Single(), _source, Path.Combine(Data, "logs"), _clock);
        await analyze.LookUpCommand.ExecuteAsync(null);
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied, analyze.Problem);
        var main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.True(File.Exists(CoverOf("Luka")));
        if (isOwn)
            await File.WriteAllBytesAsync(CoverOf("Luka"), Picture(99));

        var change = ChangeHistory.Read(Path.Combine(Data, "logs")).Single();
        var plan = ChangeUndoer.Prepare(change, covers.IsOurs);
        Assert.Equal(!isOwn, plan.Steps.Any(s => s.Contains("cover.jpg", StringComparison.Ordinal)));
        ChangeUndoer.Undo(plan);
        Assert.True(ChangeHistory.Read(Path.Combine(Data, "logs")).Single().IsUndone);
        if (isOwn)
            Assert.Equal(Picture(99), await File.ReadAllBytesAsync(Path.Combine(Films, "Luka.1995", "cover.jpg")));
        else
            Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_cover_that_comes_between_the_preview_and_the_change_is_no_change()
    {
        PutTitled("Luka", "tt0000005");
        var analyze = new AnalyzeViewModel(Films, LibraryContents.Read(Films).Single(), _source, Path.Combine(Data, "logs"), _clock, new CoverService(Data, _source, _clock));
        await analyze.LookUpCommand.ExecuteAsync(null);
        var main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied, analyze.Problem);
        Assert.Equal(Picture(77), File.ReadAllBytes(CoverOf("Luka")));
        // Undo of an update leaves a title, and so its cover.
        var covers = new CoverService(Data, _source, _clock);
        ChangeUndoer.Undo(ChangeUndoer.Prepare(ChangeHistory.Read(Path.Combine(Data, "logs")).Single(), covers.IsOurs));
        Assert.True(File.Exists(CoverOf("Luka")));
    }

    [Fact]
    public async Task Analyze_does_not_load_a_poster_that_is_kept()
    {
        PutTitled("Luka", "tt0000005");
        for (var i = 0; i < 2; i++)
        {
            var analyze = new AnalyzeViewModel(Films, LibraryContents.Read(Films).Single(), _source, Path.Combine(Data, $"logs{i}"), _clock, new CoverService(Data, _source, _clock));
            await analyze.LookUpCommand.ExecuteAsync(null);
            Assert.Equal(Picture(77), analyze.Poster);
            await analyze.ApplyCommand.ExecuteAsync(null);
            Assert.True(analyze.IsApplied, analyze.Problem);
            Assert.Equal(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero), Store.Read("tt0000005")!.SavedAt);
            _clock.Now += TimeSpan.FromDays(1);
        }
        Assert.Equal(1, _source.Posters);
    }

    [Fact]
    public async Task The_cover_of_a_wrong_match_makes_place_for_the_right_one()
    {
        var folder = Path.Combine(Films, PutTitled("Luka", "tt0000001"));
        Assert.Equal(CoverFileResult.Saved, new CoverService(Data, _source, _clock).SaveInFolder(new(Films, folder), "tt0000002", Picture(2), _clock.Now));
        var main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.Equal(Picture(1), main.Cover);
        Assert.Equal(Picture(1), File.ReadAllBytes(CoverOf("Luka")));
    }

    [Fact]
    public void A_library_of_1_0_3_gets_the_second_table()
    {
        Store.Save("tt0000001", TitleKind.Movie, Picture(), Address);
        using (var connection = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE cover_files";
            command.ExecuteNonQuery();
        }
        Assert.Empty(Store.ReadFiles("x"));
        Store.SaveFile("x", "tt0000001", _clock.Now);
        Assert.Equal("tt0000001", Assert.Single(Store.ReadFiles("x")).ImdbId);
        Assert.Equal(Picture(), Store.Read("tt0000001")!.Image);
        Assert.Equal(1L, Scalar("PRAGMA user_version"));
    }

    [Fact]
    public async Task A_cover_can_be_read_while_others_are_saved()
    {
        Store.Save("tt0000001", TitleKind.Movie, Picture(), Address);
        var saving = Task.Run(() =>
        {
            for (var i = 0; i < 300; i++)
                Store.Save($"tt{i % 7 + 2:0000000}", TitleKind.Movie, Picture(i), Address);
        });
        while (!saving.IsCompleted)
            Assert.NotNull(Store.Read("tt0000001")?.Image);
        await saving;
    }

    private object? Scalar(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Database};Pooling=False;Mode=ReadOnly");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static List<string> Dump(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Mode=ReadOnly");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type || name || coalesce(sql, '') FROM sqlite_master UNION ALL SELECT id || name || imdb_id || import_hash FROM movies ORDER BY 1";
        using var reader = command.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(reader.GetString(0));
        return lines;
    }

    // ----------------------------------------------------------------------- //
    // The window

    private string PutTitled(string title, string id, bool isSeries = false)
    {
        TitleData data = isSeries ? new SeriesData { Name = title, SeasonCount = 1 } : new MovieData { Name = title };
        (data.ImdbName, data.ImdbId, data.Year, data.Rating, data.Genres, data.CastLeads) = (title, id, 1995, 7.5, "Drama, ", "Mia, ");
        var name = (data is SeriesData s ? FolderNames.ForSeries(s) : FolderNames.ForMovie((MovieData)data)).TrimEnd();
        Directory.CreateDirectory(Path.Combine(Films, name));
        if (data is SeriesData series)
            TitleFiles.WriteSeries(series, Films, name, new(2024, 1, 2));
        else
            TitleFiles.WriteMovie((MovieData)data, Films, name, new(2024, 1, 2));
        return name;
    }

    private MainViewModel Main(Desktop? desktop = null)
    {
        new SettingsStore(Data).Save(new AppSettings { Sources = [Films] });
        return new MainViewModel(Data, desktop ?? new Desktop(), _source, _clock) { CoverDelay = TimeSpan.Zero, Pace = TimeSpan.Zero };
    }

    private static async Task SelectAsync(MainViewModel main, string title)
    {
        main.SelectedItem = main.Items.Single(i => i.Title == title);
        await main.PendingCover;
        Assert.Equal(title, main.Details?.Title);
    }

    private string[] Snapshot() => [.. Directory.EnumerateFileSystemEntries(Films, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(p => $"{p} {(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "")}")];

    [Fact]
    public async Task A_title_gets_its_cover_once_and_has_it_without_a_network()
    {
        PutTitled("Luka", "tt0000001");
        PutTitled("Most", "tt0000002", isSeries: true);
        PutTitled("Bez broja", "0");
        var before = Snapshot();
        var main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.Equal(Picture(1), main.Cover);
        Assert.Null(main.CoverNote);
        await SelectAsync(main, "Most");
        Assert.Equal(Picture(2), main.Cover);
        await SelectAsync(main, "Bez broja");
        Assert.Equal((null, "No cover"), (main.Cover, main.CoverText));
        Assert.Equal(["tt0000001 False", "tt0000002 True"], _source.Asked);

        _source.Answer = _ => throw new InvalidOperationException("nobody is to be asked");
        main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.Equal(Picture(1), main.Cover);
        Assert.Equal(2, _source.Asked.Count);
        // One file more in each folder, and nothing else.
        Assert.Equal(before, Snapshot().Where(l => !l.Contains("cover.jpg", StringComparison.Ordinal)));
        Assert.Equal([Picture(1), Picture(2)], new[] { "Luka", "Most" }.Select(t => File.ReadAllBytes(CoverOf(t))));

        // Not even the database is needed any more, nor an id.
        File.Delete(Database);
        main = Main();
        await main.Pending;
        await SelectAsync(main, "Most");
        Assert.Equal(Picture(2), main.Cover);
        await File.WriteAllBytesAsync(CoverOf("Bez broja"), Png(9));
        await SelectAsync(main, "Bez broja");
        Assert.Equal(Png(9), main.Cover);
        Assert.Equal(2, _source.Asked.Count);
    }

    [Fact]
    public async Task None_and_failures_are_remembered_for_a_while()
    {
        PutTitled("Luka", "tt0000001");
        PutTitled("Most", "tt0000002");
        _source.Answer = id => new(id == "tt0000001" ? CoverAnswer.None : CoverAnswer.Failed);
        var main = Main();
        await main.Pending;
        foreach (var title in new[] { "Luka", "Most", "Luka", "Most" })
        {
            await SelectAsync(main, title);
            Assert.Equal((null, "No cover"), (main.Cover, main.CoverText));
        }
        Assert.Equal(2, _source.Asked.Count);
        _clock.Now += TimeSpan.FromMinutes(11);
        await SelectAsync(main, "Luka");
        await SelectAsync(main, "Most");
        Assert.Equal(3, _source.Asked.Count);
        _clock.Now += TimeSpan.FromDays(31);
        await SelectAsync(main, "Luka");
        Assert.Equal(4, _source.Asked.Count);
    }

    [Fact]
    public async Task An_old_cover_is_shown_and_renewed()
    {
        PutTitled("Luka", "tt0000001");
        Store.Save("tt0000001", TitleKind.Movie, Picture(50), Address);
        _clock.Now += TimeSpan.FromDays(160);
        _source.Answer = _ => new(CoverAnswer.Failed);
        var main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.Equal(Picture(50), main.Cover);
        _source.Answer = null;
        _clock.Now += TimeSpan.FromHours(1);
        main = Main();
        await main.Pending;
        await SelectAsync(main, "Luka");
        Assert.Equal(Picture(1), main.Cover);
        Assert.Equal(_clock.Now, Store.Read("tt0000001")!.SavedAt);
    }

    [Fact]
    public async Task A_late_cover_is_saved_but_not_shown_for_another_title()
    {
        PutTitled("Luka", "tt0000001");
        PutTitled("Most", "tt0000002");
        var late = new TaskCompletionSource();
        _source.Wait = id => id == "tt0000001" ? late.Task : Task.CompletedTask;
        var main = Main();
        await main.Pending;
        main.SelectedItem = main.Items.Single(i => i.Title == "Luka");
        for (var i = 0; i < 500 && _source.Asked.Count == 0; i++)
            await Task.Delay(10);
        var first = main.PendingCover;
        await SelectAsync(main, "Most");
        late.SetResult();
        await first;
        Assert.Equal(Picture(2), main.Cover);
        Assert.Equal(Picture(1), Store.Read("tt0000001")!.Image);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Analyze_saves_the_cover_that_it_showed_and_never_fails_for_it(bool isBroken)
    {
        Directory.CreateDirectory(Path.Combine(Films, "Luka.1995"));
        if (isBroken)
        {
            Directory.CreateDirectory(Data);
            await File.WriteAllTextAsync(Database, "somebody's file");
        }
        var analyze = new AnalyzeViewModel(Films, LibraryContents.Read(Films).Single(), _source, Path.Combine(Data, "logs"), _clock, new CoverService(Data, _source, _clock));
        await analyze.LookUpCommand.ExecuteAsync(null);
        Assert.Equal(Picture(77), analyze.Poster);
        Assert.False(File.Exists(Path.Combine(Data, "library.db")) && !isBroken);
        await analyze.ApplyCommand.ExecuteAsync(null);
        Assert.True(analyze.IsApplied, analyze.Problem);
        if (!isBroken)
            Assert.Equal(Picture(77), Store.Read("tt0000005")!.Image);
        Assert.Equal(isBroken ? ["Film data - Luka (1995).txt"] : ["cover.jpg", "Film data - Luka (1995).txt"], Directory.GetFiles(Directory.GetDirectories(Films).Single()).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Refresh_renews_the_covers_of_what_it_changed()
    {
        PutTitled("Luka", "tt0000005");
        var main = Main(new Desktop
        {
            Update = async update =>
            {
                update.Age = update.Ages[^1];
                await update.LookUpCommand.ExecuteAsync(null);
                update.AskCommand.Execute(null);
                await update.ApplyCommand.ExecuteAsync(null);
                Assert.Equal(1, update.Changed);
                Assert.False(update.IsBusy);
            },
        });
        await main.Pending;
        await main.UpdateFolderCommand.ExecuteAsync(UpdateKind.Refresh);
        Assert.Equal(Picture(5), Store.Read("tt0000005")!.Image);
        Assert.Equal(Picture(5), File.ReadAllBytes(CoverOf("Luka")));
    }

    [Fact]
    public async Task Missing_covers_come_for_a_folder_and_for_the_selected_titles()
    {
        PutTitled("Luka", "tt0000001");
        PutTitled("Most", "tt0000002", isSeries: true);
        PutTitled("Nema", "tt0000003");
        PutTitled("Bez broja", "0");
        var before = Snapshot();
        _source.Answer = id => id == "tt0000003" ? new(CoverAnswer.None) : null;
        CoversViewModel? shown = null;
        var main = Main(new Desktop { Covers = c => shown = c });
        await main.Pending;
        main.SelectedItem = main.Items.Single(i => i.Title == "Most");
        await main.PendingCover;
        main.SelectedItems = [main.SelectedItem];
        await main.SelectedCoversCommand.ExecuteAsync(null);
        Assert.NotNull(Store.Read("tt0000002")?.Image);
        Assert.Null(Store.Read("tt0000001"));

        await main.FolderCoversCommand.ExecuteAsync(null);
        Assert.Equal("1 cover saved. TMDb has none for 1 title. 1 title has no IMDb id. Find missing IMDb ids first.", shown!.Done);
        Assert.False(shown.IsBusy);
        var asked = _source.Asked.Count;
        await main.FolderCoversCommand.ExecuteAsync(null);
        Assert.Equal("1 title has no IMDb id. Find missing IMDb ids first.", shown!.Done);
        Assert.Equal(asked, _source.Asked.Count);
        Assert.Equal(before, Snapshot().Where(l => !l.Contains("cover.jpg", StringComparison.Ordinal)));
        Assert.Equal(2, Directory.GetFiles(Films, "*.jpg", SearchOption.AllDirectories).Length);
    }

    [Theory, InlineData(CoverAnswer.NoKey, "TMDb key"), InlineData(CoverAnswer.Failed, "does not answer")]
    public async Task Many_covers_end_early_when_there_is_no_use(CoverAnswer answer, string message)
    {
        _source.Answer = _ => new(answer);
        var run = await new CoverService(Data, _source, _clock).FetchAllAsync([.. Enumerable.Range(1, 50).Select(i => new CoverJob($"tt{i:0000000}", false, [], null))], _ => { }, default);
        Assert.Contains(message, run.Problem);
        Assert.InRange(_source.Asked.Count, 1, 10);
        Assert.Equal(50, run.Failed + run.NotAsked);
    }

    [Fact]
    public async Task Cancel_keeps_what_is_there()
    {
        foreach (var i in Enumerable.Range(1, 9))
            PutTitled($"Film {i}", $"tt{i:0000000}");
        _source.Wait = id => id.CompareTo("tt0000004", StringComparison.Ordinal) > 0 ? new TaskCompletionSource().Task : Task.CompletedTask;
        var covers = new CoversViewModel("Films", _ => new UpdateRequest(UpdateKind.Refresh, Films, Directory.GetDirectories(Films)), new CoverService(Data, _source, _clock));
        for (var i = 0; i < 500 && Store.ReadAll().Count < 4; i++)
            await Task.Delay(10);
        covers.CancelCommand.Execute(null);
        await covers.Pending;
        Assert.Equal("4 covers saved. 5 titles are left for another time.", covers.Done);
        Assert.Equal(4, Store.ReadAll().Count);
    }

    private sealed class Source : ILookupSource, ITitleLookup
    {
        private readonly Lock _lock = new();

        private int _posters;
        public int Posters => _posters;
        public List<string> Asked { get; } = [];

        /// <summary>Null, or an answer of null, gives a picture with the number of the title.</summary>
        public Func<string, FoundCover?>? Answer { get; set; }
        public Func<string, Task> Wait { get; set; } = _ => Task.CompletedTask;

        private static MovieData Movie => new()
        {
            Name = "Luka", ImdbName = "Luka", ImdbId = "tt0000005", Year = 1995, Rating = 8, Votes = 10, Genres = "Drama, ", CastLeads = "Mia, ", CastComplete = "Mia, ", CoverUrl = "https://image.tmdb.org/t/p/w500/abc.png",
        };

        public ITitleLookup Create(Action<LookupException> failed) => this;
        public string Redact(string text) => text;
        public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => Task.FromResult<byte[]?>(Picture(77 + (0 * Interlocked.Increment(ref _posters))));

        public async Task<FoundCover> FindCoverAsync(string imdbId, bool isSeries, CancellationToken cancel)
        {
            lock (_lock)
                Asked.Add($"{imdbId} {isSeries}");
            await Wait(imdbId).WaitAsync(cancel);
            return Answer?.Invoke(imdbId) ?? new(CoverAnswer.Found, Picture(imdbId[^1] - '0'), Address);
        }

        public Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default) => Task.FromResult<MovieData?>(Movie);
        public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => throw new NotSupportedException();
        public Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default) => Task.FromResult<MovieData?>(Movie);
        public Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default) => throw new NotSupportedException();
    }

    private sealed class Desktop : IDesktop
    {
        public Func<UpdateViewModel, Task>? Update { get; init; }
        public Action<CoversViewModel> Covers { get; init; } = _ => Assert.Fail("no covers were expected");
        private Task _update = Task.CompletedTask;

        public string? PickFolder(string title) => null;
        public string? PickNewFile(string title, string name) => null;
        public string? PickFile(string title, string filter) => null;
        public void OpenFolder(string path) { }
        public void OpenLink(Uri link) { }
        public void UseTheme(bool dark) { }
        public void ShowAnalyze(AnalyzeViewModel analyze) => Assert.Fail("no dialog was expected");
        public void ShowUndo(UndoViewModel undo) => Assert.Fail("no undo was expected");
        public void ShowKeys(KeysViewModel keys) => Assert.Fail("no keys were expected");
        public void ShowCovers(CoversViewModel covers) => Covers(covers);

        // The window returns when the dialog is closed.
        public void ShowUpdate(UpdateViewModel update)
        {
            _update = Task.Run(() => Update!(update));
            SpinWait.SpinUntil(() => _update.IsCompleted, TimeSpan.FromSeconds(30));
            Assert.True(_update.IsCompletedSuccessfully, _update.Exception?.ToString());
        }
    }
}
