using Molim.Core.Lookup;
using Molim.Processing;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>The thumbnail view: its texts, and which covers are read and asked for. The window itself is in Molim.Screenshots.</summary>
public sealed partial class CoverTests
{
    private async Task<MainViewModel> ThumbnailsAsync(Desktop? desktop = null, TimeSpan stay = default)
    {
        var main = Main(desktop);
        main.Tiles.Stay = stay;
        await main.Pending;
        main.View = 1;
        return main;
    }

    private static async Task ShowAsync(MainViewModel main, params ItemRow[] visible)
    {
        main.ShowTiles(visible, []);
        await main.Tiles.WhenIdleAsync();
    }

    private static ItemRow Row(MainViewModel main, string title) => main.Items.Single(i => i.Title == title);

    [Fact]
    public async Task The_view_is_remembered()
    {
        Directory.CreateDirectory(Films);
        var main = Main();
        Assert.Equal((0, true, false), (main.View, main.IsList, main.IsThumbnails));
        main.View = 1;
        // The list in the window can clear its selection.
        main.View = -1;
        Assert.True(main.IsThumbnails);
        MainViewModel Again() => new(Data, new Desktop(), _source, _clock);
        main = Again();
        Assert.True(main.IsThumbnails);
        main.IsDark = true;
        main = Again();
        Assert.True(main.IsThumbnails && main.IsDark);
        await main.Pending;
        main.View = 0;
        Assert.True(Again().IsList);
        // Settings from before there was a choice.
        await File.WriteAllTextAsync(Path.Combine(Data, "window.json"), """{"sources":[],"darkTheme":true}""");
        Assert.True(Again() is { IsList: true, IsDark: true });
    }

    [Theory]
    [InlineData("Drama, Crime, ", 1995, "112", 8.3, "Drama, Crime", "1995 · 112 min · ★ 8.3")]
    [InlineData("", 1995, "", 8.0, "", "1995 · ★ 8.0")]
    [InlineData("Drama, ", 1995, "95", 0.0, "Drama", "1995 · 95 min")]
    [InlineData("Drama, ", 1995, "", 0.0, "Drama", "1995")]
    public async Task What_is_not_known_is_left_out(string genres, int year, string runtime, double rating, string first, string second)
    {
        var movie = new MovieData { Name = "Luka", ImdbName = "Luka", ImdbId = "tt0000001", Year = year, Rating = rating, Genres = genres, Runtime = runtime, CastLeads = "Mia, " };
        var name = FolderNames.ForMovie(movie).TrimEnd();
        Directory.CreateDirectory(Path.Combine(Films, name));
        TitleFiles.WriteMovie(movie, Films, name, new(2024, 1, 2));
        var main = await ThumbnailsAsync();
        await ShowAsync(main, main.Items[0]);
        var tile = main.Items[0].Tile;
        Assert.Equal((first, second), (tile.Genres, tile.Line));
        Assert.Equal(first.Length > 0 ? $"Luka\n{first}" : "Luka", tile.Hint);
    }

    [Fact]
    public async Task The_name_of_the_folder_says_what_the_text_file_does_not()
    {
        File.Delete(Directory.GetFiles(Path.Combine(Films, PutTitled("Luka", "tt0000001")))[0]);
        PutTitled("Pošta", "tt0000002", isSeries: true);
        Directory.CreateDirectory(Path.Combine(Films, "Most.1995"));
        await File.WriteAllTextAsync(Path.Combine(Films, "Vlak 2001.mkv"), "a video");
        var main = await ThumbnailsAsync();
        // Before anything is read too.
        Assert.Equal("1995 · ★ 7.5", Row(main, "Luka").Tile.Line);
        await ShowAsync(main, [.. main.Items]);
        Assert.Equal(("Drama", "1995 · ★ 7.5"), (Row(main, "Luka").Tile.Genres, Row(main, "Luka").Tile.Line));
        Assert.Equal(("Drama", "1995 · ★ 7.5"), (Row(main, "Pošta").Tile.Genres, Row(main, "Pošta").Tile.Line));
        foreach (var name in new[] { "Most.1995", "Vlak 2001" })
        {
            var row = Row(main, name);
            Assert.Equal(("", "", name, true, null), (row.Tile.Genres, row.Tile.Line, row.Tile.Title, row.Tile.HasNoPicture, row.Tile.Picture));
            Assert.Equal("Needs a title", row.Status);
        }
        // Only the series has an id to ask for.
        Assert.Equal(["tt0000002 True"], _source.Asked);
    }

    [Fact]
    public async Task Covers_come_from_the_folder_the_database_and_then_TMDb_and_are_kept()
    {
        foreach (var (i, title) in new[] { "Luka", "Most", "Otok" }.Index())
            PutTitled(title, $"tt000000{i + 1}");
        await File.WriteAllBytesAsync(CoverOf("Luka"), Picture(60));
        Store.Save("tt0000002", Store_Movie, Picture(2), Address);
        var main = await ThumbnailsAsync();
        await ShowAsync(main, [.. main.Items]);
        Assert.Equal([Picture(60), Picture(2), Picture(3)], main.Items.Select(i => (byte[]?)i.Tile.Picture));
        Assert.All(main.Items, i => Assert.False(i.Tile.HasNoPicture));
        Assert.Equal(["tt0000003 False"], _source.Asked);
        Assert.Equal([Picture(60), Picture(2), Picture(3)], main.Items.Select(i => File.ReadAllBytes(CoverOf(i.Title))));
        // The details have it at once.
        await SelectAsync(main, "Otok");
        Assert.Equal(Picture(3), main.Cover);
        Assert.Single(_source.Asked);
    }

    private const Molim.Store.TitleKind Store_Movie = Molim.Store.TitleKind.Movie;

    [Fact]
    public async Task Scrolling_past_asks_for_nothing()
    {
        for (var i = 1; i <= 30; i++)
            PutTitled($"Film {i:00}", $"tt00001{i:00}");
        var main = await ThumbnailsAsync(stay: TimeSpan.FromMilliseconds(400));
        for (var i = 0; i + 5 <= 30; i += 5)
        {
            main.ShowTiles([.. main.Items.Skip(i).Take(5)], [.. main.Items.Skip(i + 5).Take(5)]);
            await Task.Delay(20);
        }
        await main.Tiles.WhenIdleAsync();
        // Only where it stopped, and not those that come next.
        Assert.Equal(Enumerable.Range(26, 5).Select(i => $"tt00001{i} False"), _source.Asked.Order());
        // Coming back does ask, also when its text was read before.
        await ShowAsync(main, main.Items[0]);
        Assert.Equal(6, _source.Asked.Count);
    }

    [Theory, InlineData("view"), InlineData("screen"), InlineData("folder")]
    public async Task Leaving_cancels_the_waiting_ones_and_three_run_at_most(string how)
    {
        for (var i = 1; i <= 9; i++)
            PutTitled($"Film {i}", $"tt000000{i}");
        var go = new TaskCompletionSource();
        _source.Wait = _ => go.Task;
        var main = await ThumbnailsAsync();
        main.ShowTiles(main.Items, []);
        while (_source.Asked.Count < 3)
            await Task.Delay(5);
        await Task.Delay(100);
        Assert.Equal(3, _source.Asked.Count);
        if (how == "view")
            main.View = 0;
        else if (how == "screen")
            main.Screen = 1;
        else
            main.SelectedSource = null;
        go.SetResult();
        await main.Tiles.WhenIdleAsync();
        Assert.Equal(3, _source.Asked.Count);
        // What was on its way is saved.
        Assert.Equal(3, Directory.GetFiles(Films, "cover.jpg", SearchOption.AllDirectories).Length);
        if (how == "folder")
            return;
        (main.View, main.Screen) = (1, 0);
        await main.Tiles.WhenIdleAsync();
        Assert.Equal(9, _source.Asked.Count);
        Assert.All(main.Items, i => Assert.NotNull(i.Tile.Picture));
    }

    [Theory, InlineData(CoverAnswer.NoKey), InlineData(CoverAnswer.Failed)]
    public async Task When_it_is_of_no_use_it_stops_and_says_so_once(CoverAnswer answer)
    {
        for (var i = 1; i <= 30; i++)
            PutTitled($"Film {i:00}", $"tt00001{i:00}");
        _source.Answer = _ => new(answer);
        var main = await ThumbnailsAsync();
        var said = new List<string?>();
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CoversNote) && main.CoversNote is not null)
                said.Add(main.CoversNote);
        };
        await ShowAsync(main, [.. main.Items]);
        Assert.InRange(_source.Asked.Count, answer == CoverAnswer.NoKey ? 1 : 5, answer == CoverAnswer.NoKey ? 3 : 7);
        Assert.Contains(answer == CoverAnswer.NoKey ? "TMDb key" : "does not answer", Assert.Single(said));
        // Refresh tries all of them again.
        _source.Answer = null;
        _source.Asked.Clear();
        await main.RefreshCommand.ExecuteAsync(null);
        Assert.Null(main.CoversNote);
        await ShowAsync(main, [.. main.Items]);
        Assert.Equal(30, _source.Asked.Count);
        Assert.Single(said);
    }

    [Fact]
    public async Task A_change_shows_in_the_tile_and_the_old_picture_stays_until_then()
    {
        PutTitled("Luka", "tt0000005");
        PutTitled("Most", "tt0000002");
        var main = await ThumbnailsAsync();
        await ShowAsync(main, [.. main.Items]);
        var before = Row(main, "Luka");
        await main.RefreshCommand.ExecuteAsync(null);
        var after = Row(main, "Luka");
        Assert.NotSame(before, after);
        Assert.Equal(before.Tile.Line, after.Tile.Line);
        Assert.Equal(Picture(5), (byte[]?)after.Tile.Picture);

        // Somebody's own picture, seen after the next reading.
        await File.WriteAllBytesAsync(CoverOf("Luka"), Picture(60));
        await main.RefreshCommand.ExecuteAsync(null);
        await ShowAsync(main, [.. main.Items]);
        Assert.Equal(Picture(60), (byte[]?)Row(main, "Luka").Tile.Picture);
        Assert.Equal(2, _source.Asked.Count);
    }

    [Fact]
    public async Task Get_missing_covers_shows_them_in_the_tiles()
    {
        PutTitled("Luka", "tt0000001");
        _source.Answer = _ => new(CoverAnswer.Failed);
        var main = await ThumbnailsAsync(new Desktop { Covers = _ => { } });
        await ShowAsync(main, [.. main.Items]);
        Assert.True(main.Items[0].Tile.HasNoPicture);
        _source.Answer = null;
        await main.FolderCoversCommand.ExecuteAsync(null);
        await main.Tiles.WhenIdleAsync();
        Assert.Equal(Picture(1), (byte[]?)main.Items[0].Tile.Picture);
        Assert.False(main.Items[0].Tile.HasNoPicture);
    }

    [Fact]
    public async Task Only_so_many_pictures_stay_in_memory()
    {
        var name = PutTitled("Film 000", "0");
        var text = await File.ReadAllBytesAsync(Directory.GetFiles(Path.Combine(Films, name))[0]);
        for (var i = 0; i < 260; i++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(Films, name.Replace("000", $"{i:000}", StringComparison.Ordinal))).FullName;
            await File.WriteAllBytesAsync(Path.Combine(folder, "Film data - Film 000 (1995).txt"), text);
            await File.WriteAllBytesAsync(Path.Combine(folder, "cover.jpg"), Picture(i % 200));
        }
        var main = await ThumbnailsAsync();
        for (var i = 0; i < 260; i += 20)
            await ShowAsync(main, [.. main.Items.Skip(i).Take(20)]);
        Assert.InRange(main.Tiles.Pictures, 100, TileLoader.MostPictures);
        Assert.Equal(main.Tiles.Pictures, main.Items.Count(i => i.Tile.Picture is not null));
        Assert.Null(main.Items[0].Tile.Picture);
        await ShowAsync(main, main.Items[0]);
        Assert.NotNull(main.Items[0].Tile.Picture);
        Assert.Empty(_source.Asked);
    }

    [Fact]
    public async Task Both_views_have_the_same_titles_in_the_same_order()
    {
        PutTitled("Most", "tt0000002");
        PutTitled("Luka", "tt0000001");
        Directory.CreateDirectory(Path.Combine(Films, "Vlak.1995"));
        var main = Main();
        await main.Pending;
        main.SortBy(SortColumn.Title);
        await SelectAsync(main, "Most");
        main.SelectedItems = [Row(main, "Most"), Row(main, "Luka")];
        var (items, selected) = (main.Items, main.SelectedItem);
        main.View = 1;
        Assert.Same(items, main.Items);
        Assert.Same(selected, main.SelectedItem);
        Assert.Equal(2, main.SelectedItems.Count);
        main.OnlyUntitled = true;
        Assert.Equal("Vlak.1995", Assert.Single(main.Items).Title);
        Assert.True(main.AnalyzeCommand.CanExecute(null));
    }
}
