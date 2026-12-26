using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Molim.Core;
using Molim.Core.Lookup;
using Molim.Desktop;
using Molim.ViewModels;

namespace Molim.Screenshots;

/// <summary>
/// Opens the real windows of MoLiM on a made-up library in a temporary folder, with made-up answers in place of the
/// internet, and saves pictures of them: Molim.Screenshots FOLDER. The windows stay outside the screen. The made-up
/// library is in the public folder, because the pictures show its path and must not show who made them.
/// </summary>
internal static class Program
{
    private static string _pictures = "";
    private static readonly Dictionary<string, string> Problems = [];

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ([_] or [_, "tiles"]))
        {
            Console.Error.WriteLine("Give the folder for the pictures, and \"tiles\" for the thumbnail view alone.");
            return 2;
        }
        _pictures = Directory.CreateDirectory(args[0]).FullName;
        var root = Directory.CreateDirectory(Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? Path.GetTempPath(), $"MoLiM-{Guid.NewGuid():N}"[..12])).FullName;
        try
        {
            // Not the App class: WPF runs its start by itself, and that would open the user's own settings.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (var part in new[] { "Palette.Light", "Controls" })
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/MoLiM;component/Themes/{part}.xaml") });
            app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await TilesAsync(root);
                    if (args.Length == 1)
                        await RunAsync(root);
                }
                catch (Exception e)
                {
                    Problems["run"] = e.ToString();
                }
                app.Dispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
        foreach (var (name, problem) in Problems)
            Console.Error.WriteLine($"{name}: {problem}");
        return Problems.Count == 0 ? 0 : 1;
    }

    /// <summary>The thumbnail view: pictures of it, the keys, and how quick it is with 1,000 titles.</summary>
    private static async Task TilesAsync(string root)
    {
        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "dark" : "light";
            var lookups = new MadeUpLookups { HasOwnColours = true };
            var library = MadeUp.ToShow(Path.Combine(root, "tiles-" + theme, "Films"));
            var data = Path.Combine(root, "tiles-data-" + theme);
            new SettingsStore(data).Save(new AppSettings { Sources = [library], DarkTheme = dark });
            var (window, main, desktop) = Open(data, lookups, dark, 1240, 760);
            await main.Pending;
            main.Tiles.Stay = TimeSpan.Zero;
            main.SelectedItem = main.Items.First(r => r.Title == "Ponoćna pošta");
            main.View = 1;
            await Settle();
            await main.Tiles.WhenIdleAsync();
            await Settle();
            var tiles = (TileList)window.FindName("TileItems");
            Expect(tiles.SelectedItem == main.SelectedItem && Tiles(window) > 5, "tiles", $"the selection is lost, or there are no tiles: {Tiles(window)}");
            Save(window, "thumbnails-" + theme);

            // The keys, and more than one selected tile that the list then has too.
            var columns = tiles.Panel!.Columns;
            main.SelectedItem = main.Items[0];
            tiles.FocusItem(main.Items[0]);
            foreach (var (key, place) in new[] { (Key.Right, 1), (Key.Down, 1 + columns), (Key.Left, columns), (Key.Up, 0), (Key.End, main.Items.Count - 1), (Key.Home, 0) })
            {
                PressDown(tiles, key);
                Expect(main.SelectedItem == main.Items[place], $"key {key}", $"it went to {main.SelectedItem?.Title}, not to {main.Items[place].Title}");
            }
            tiles.Select([main.Items[2], main.Items[4], main.Items[5]]);
            main.View = 0;
            await Settle();
            var list = (DataGrid)window.FindName("ItemList");
            Expect(list.SelectedItems.Count == 3 && main.SelectedItems.Count == 3, "selection", $"{list.SelectedItems.Count} are selected in the list, {main.SelectedItems.Count} in the view model");
            main.View = 1;
            await Settle();
            Expect(tiles.SelectedItems.Count == 3 && main.SelectedItems.Count == 3, "selection back", $"{tiles.SelectedItems.Count} are selected in the thumbnails, {main.SelectedItems.Count} in the view model");

            // Enter opens the dialog for a tile too, and the title gets its cover and its texts.
            desktop.Show = async dialog =>
            {
                await Settle(500);
                await ((AnalyzeViewModel)dialog.DataContext).ApplyCommand.ExecuteAsync(null);
            };
            main.SelectedItem = main.Items.First(r => r.Title.StartsWith("Zvjezdani", StringComparison.Ordinal));
            tiles.FocusItem(main.SelectedItem);
            Press(tiles, Key.Enter);
            await desktop.Closed.Task;
            await main.Pending;
            await Settle();
            await main.Tiles.WhenIdleAsync();
            Expect(main.SelectedItem?.Tile is { Picture: not null, HasNoPicture: false } made && made.Line.Contains("★ 7.8", StringComparison.Ordinal), "tile after ok", $"the tile did not change: {main.SelectedItem?.Tile.Line}");
            Expect(tiles.ItemContainerGenerator.ContainerFromItem(main.SelectedItem) is ListBoxItem { IsSelected: true }, "tile after ok", "it is not selected, or not on the screen");
            var menu = tiles.ContextMenu!;
            (menu.PlacementTarget, menu.DataContext) = (tiles, main);
            menu.IsOpen = true;
            await Settle();
            if (!dark)
                Save(window, "thumbnails-menu-light", menu, new Point(520, 300));
            Expect(menu.Items.Count == 8, "tile menu", $"{menu.Items.Count} commands");
            menu.IsOpen = false;

            // The smallest window, and the end of the list, where there are gaps.
            main.SelectedItem = main.Items[^1];
            (window.Width, window.Height) = (860, 640);
            await Settle();
            tiles.ShowItem(main.Items[^1]);
            await Settle();
            await main.Tiles.WhenIdleAsync();
            await Settle();
            Save(window, "thumbnails-small-" + theme);
            main.OnlyUntitled = true;
            await Settle();
            await main.Tiles.WhenIdleAsync();
            await Settle();
            if (!dark)
                Save(window, "thumbnails-untitled-light");
            (window.Width, window.Height) = (1900, 1000);
            main.OnlyUntitled = false;
            await Settle();
            await main.Tiles.WhenIdleAsync();
            await Settle();
            Save(window, "thumbnails-wide-" + theme);
            window.Close();
        }

        // 1,000 titles with their covers in the folders, and some that have none.
        var many = MadeUp.Many(Path.Combine(root, "Thumbnails"), 1000, groups: 0);
        var folders = Directory.GetDirectories(many);
        var covers = Enumerable.Range(0, 20).Select(i => MadeUpLookups.Draw(MadeUpLookups.Colour(i), Brushes.MidnightBlue, 342, 513)).ToArray();
        foreach (var (i, folder) in folders.Index().Where(f => f.Index % 10 != 3))
            File.WriteAllBytes(Path.Combine(folder, "cover.jpg"), covers[i % covers.Length]);
        new SettingsStore(Path.Combine(root, "data-thumbnails")).Save(new AppSettings { Sources = [many], Thumbnails = true });
        var source = new MadeUpLookups();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (big, bigMain, _) = Open(Path.Combine(root, "data-thumbnails"), source, false, 1240, 760);
        await bigMain.Pending;
        await Settle(0);
        var opened = clock.ElapsedMilliseconds;
        Expect(bigMain.IsThumbnails, "remembered", "it does not start with the thumbnails");
        while (bigMain.Items.Take(8).Any(i => i.Tile is { Picture: null, HasNoPicture: false }))
            await Task.Delay(5);
        var filled = clock.ElapsedMilliseconds;
        var panel = ((TileList)big.FindName("TileItems")).Panel!;
        // From the top to the end as with the wheel, each step drawn.
        var steps = new List<double>();
        while (panel.VerticalOffset + panel.ViewportHeight < panel.ExtentHeight - 1)
        {
            clock.Restart();
            panel.MouseWheelDown();
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);
            steps.Add(clock.Elapsed.TotalMilliseconds);
            await Task.Delay(5);
        }
        steps.Sort();
        await bigMain.Tiles.WhenIdleAsync();
        await Settle(0);
        Save(big, "thumbnails-many-end");
        GC.Collect();
        Console.WriteLine($"1000 thumbnails: shown after {opened} ms, first covers after {filled} ms; {steps.Count} steps to the end: half within {steps[steps.Count / 2]:0.0} ms, 95% within {steps[steps.Count * 95 / 100]:0.0} ms, longest {steps[^1]:0.0} ms; "
            + $"{Tiles(big)} tiles made, {bigMain.Tiles.Pictures} pictures kept, {Environment.WorkingSet / 1_000_000} MB, {source.Asked} covers asked for");
        Expect(Tiles(big) is > 5 and < 60 && bigMain.Tiles.Pictures <= TileLoader.MostPictures && source.Asked < 20, "many thumbnails", "they are not virtual, too many are kept, or scrolling past asks for covers");
        big.Close();
    }

    private static int Tiles(Window window) => FindAll<TilePanel>(window).Sum(p => VisualTreeHelper.GetChildrenCount(p));

    private static void PressDown(UIElement element, Key key) => element.RaiseEvent(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });

    private static async Task RunAsync(string root)
    {
        var films = MadeUp.Library(root);
        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "dark" : "light";
            var data = Path.Combine(root, "data-" + theme);
            var lookups = new MadeUpLookups();

            // The first start, and the keys: entered, tested with made-up answers, and saved with the real encryption.
            var empty = Path.Combine(root, "empty-" + theme);
            var keySource = new ApiKeySource(empty, new UserProtector()) { Environment = _ => null, Handler = new MadeUpKeys() };
            var (window, main, desktop) = Open(empty, new MadeUpLookups { Keys = keySource }, dark, 1240, 760);
            await Settle();
            Save(window, "first-start-" + theme);
            desktop.Keys = async dialog =>
            {
                var keys = (KeysViewModel)dialog.DataContext;
                await Settle();
                if (!dark)
                    Save(dialog, "keys-start-light");
                (keys.Omdb.Entered, keys.Tmdb.Entered) = ("madeup01", "wrong0123456789");
                await keys.TestCommand.ExecuteAsync(null);
                await Settle();
                if (!dark)
                    Save(dialog, "keys-test-light");
                keys.Tmdb.Entered = "madeup0123456789";
                await keys.TestCommand.ExecuteAsync(null);
                keys.SaveCommand.Execute(null);
                await Settle();
                Save(dialog, "keys-saved-" + theme);
                keys.CloseCommand.Execute(null);
            };
            main.SetKeysCommand.Execute(null);
            Expect(main.KeysHint is null, "keys", "the window still asks for keys");
            Expect(keySource.Load() is { Omdb: "madeup01", Tmdb: "madeup0123456789" } && !File.ReadAllText(Path.Combine(empty, "keys.json")).Contains("madeup"), "keys", "they do not come back from the file, or can be read in it");
            window.Close();

            new SettingsStore(data).Save(new AppSettings { Sources = [films, Path.Combine(root, "Series"), Path.Combine(root, "Not connected")], DarkTheme = dark });
            (window, main, desktop) = Open(data, lookups, dark, 1240, 760);
            await main.Pending;
            main.SelectedItem = main.Items.First(r => r.Title == "Šuma u snijegu");
            await Settle();
            await main.PendingCover;
            await Settle();
            Expect(window.FindName("CoverImage") is Image { Source: not null }, "cover", "there is no cover");
            Expect(File.Exists(Path.Combine(main.Folder!, main.SelectedItem!.Item.Name, "cover.jpg")), "cover", "there is no cover.jpg in the folder");
            Save(window, "main-" + theme);
            // Somebody's own cover.jpg, which is another picture than the one of the lookups.
            lookups.Offline = true;
            var other = main.Items.First(r => r.Title == "Crveni bicikl");
            var ownCover = Path.Combine(main.Folder!, other.Item.Name, "cover.jpg");
            File.WriteAllBytes(ownCover, MadeUpLookups.Draw(Colors.DarkSeaGreen, Brushes.DarkGreen));
            main.SelectedItem = other;
            await Settle();
            await main.PendingCover;
            await Settle();
            Expect(main.Cover is not null && main.Cover.AsSpan().SequenceEqual(File.ReadAllBytes(ownCover)), "own cover", "cover.jpg is not shown");
            Save(window, "own-cover-" + theme);
            File.Delete(ownCover);
            // Without a network, one from the database and one that is not there.
            main.SelectedSource = main.Sources[1];
            await main.Pending;
            lookups.Offline = true;
            var post = Path.Combine(root, "Series", main.Items.First(r => r.Kind == "Series").Item.Name);
            var seriesFile = Directory.GetFiles(post, "Series data*")[0];
            var was = File.ReadAllText(seriesFile);
            // From the other theme, which has another database.
            File.Delete(Path.Combine(post, "cover.jpg"));
            File.WriteAllText(seriesFile, was.Replace("tt0000200", "tt0000077"));
            main.SelectedItem = main.Items.First(r => r.Kind == "Series");
            await Settle();
            await main.PendingCover;
            await Settle();
            Expect(main.Cover is null && main.CoverText == "No cover", "no cover", "a cover came from nowhere");
            Save(window, "no-cover-" + theme);
            File.WriteAllText(seriesFile, was);
            lookups.Offline = false;
            main.SelectedSource = main.Sources[0];
            await main.Pending;
            var about = new AboutWindow { DataContext = main, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
            about.Show();
            await Settle();
            Expect(about.FindName("Logo") is Image { ActualWidth: > 100, ActualHeight: > 10 }, "about", "the logo of TMDB is not there");
            Save(about, "about-" + theme);
            about.Close();
            main.SelectedItem = main.Items.First(r => r.Title == "Šuma u snijegu");
            await Settle();

            var list = (DataGrid)window.FindName("ItemList");
            main.SelectedItem = main.Items.First(r => r.Title.StartsWith("Zvjezdani", StringComparison.Ordinal));
            await Settle();
            var menu = list.ContextMenu!;
            var row = (DataGridRow)list.ItemContainerGenerator.ContainerFromItem(main.SelectedItem);
            menu.PlacementTarget = row;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
            (menu.HorizontalOffset, menu.VerticalOffset) = (120, 20);
            menu.DataContext = main;
            menu.IsOpen = true;
            await Settle();
            Save(window, "menu-" + theme, menu, row.TransformToAncestor(window).Transform(new Point(120, 20)));
            menu.IsOpen = false;

            // Found, corrected, not found, no connection.
            desktop.Show = async dialog =>
            {
                await Settle(700);
                Save(dialog, "analyze-" + theme);
                var analyze = (AnalyzeViewModel)dialog.DataContext;
                analyze.Title = "Nepoznat naslov";
                await Settle();
                if (!dark)
                    Save(dialog, "analyze-changed-light");
                await analyze.LookUpCommand.ExecuteAsync(null);
                await Settle();
                Save(dialog, "not-found-" + theme);
                lookups.Offline = true;
                await analyze.LookUpCommand.ExecuteAsync(null);
                await Settle();
                if (!dark)
                    Save(dialog, "no-connection-light");
                lookups.Offline = false;
                lookups.Slow = true;
                var slow = analyze.LookUpCommand.ExecuteAsync(null);
                await Settle();
                if (!dark)
                    Save(dialog, "looking-up-light");
                analyze.CancelLookUpCommand.Execute(null);
                await slow;
                lookups.Slow = false;
                // Finds it again, and says OK with the button.
                analyze.Title = "Zvjezdani brod";
                await analyze.LookUpCommand.ExecuteAsync(null);
                await analyze.ApplyCommand.ExecuteAsync(null);
            };
            // Enter in the list opens the dialog.
            Press(list, Key.Enter);
            await desktop.Closed.Task;
            await main.Pending;
            await Settle();
            Expect(main.SelectedItem?.Title == "Zvjezdani brod" && main.SelectedItem.Kind == "Movie", "after-ok", "the renamed title is not selected");
            Save(window, "after-ok-" + theme);
            await main.PendingChanges;

            // A folder that has its text file already, from another version of the data and with a line of somebody.
            var there = Path.Combine(films, "Prozor.na.istok.1991.DVDRip");
            var older = MadeUp.Movie("Prozor na istok", 1991, 7.4, "Drama, ", "Ana Primjer");
            older.Votes = 41_020;
            TitleFiles.WriteMovie(older, films, Path.GetFileName(there), new DateOnly(2024, 3, 9));
            desktop.Show = async dialog =>
            {
                await Settle(700);
                var analyze = (AnalyzeViewModel)dialog.DataContext;
                Expect(analyze is { IsUpdate: true, Problem: null }, "update", "there is no Update");
                Expect(FindAll<RadioButton>(dialog).Count(b => b.IsChecked == true) == 1, "update", $"neither movie nor series is marked: {string.Join(" ", FindAll<RadioButton>(dialog).Select(b => $"{b.Content}={b.IsChecked} {BindingOperations.GetBindingExpression(b, RadioButton.IsCheckedProperty)?.Status}"))} series={analyze.IsSeries}");
                Expect(!FindAll<Button>(dialog).Single(b => b.Content is "_Update").IsDefault, "update", "Update is the default button");
                Save(dialog, "analyze-update-" + theme);
                Find<ScrollViewer>(dialog)!.ScrollToEnd();
                await Settle();
                Save(dialog, "analyze-update-end-" + theme);
                older.ImdbId = "tt0000009";
                TitleFiles.WriteMovie(older, films, Path.GetFileName(there), new DateOnly(2024, 3, 9));
                File.WriteAllText(Path.Combine(there, "Film data - Prozor (1990).txt"), "made up");
                await analyze.LookUpCommand.ExecuteAsync(null);
                Find<ScrollViewer>(dialog)!.ScrollToTop();
                await Settle();
                Save(dialog, "analyze-update-other-" + theme);
                dialog.Close();
            };
            desktop.Closed = new();
            var selected = main.SelectedItem;
            main.SelectedItem = main.Items.First(r => r.Item.Name == Path.GetFileName(there));
            Press(list, Key.Enter);
            await desktop.Closed.Task;
            main.SelectedItem = selected;
            foreach (var text in Directory.GetFiles(there, "*.txt"))
                File.Delete(text);

            // Undo: a video that is open stands in the way, and then it does not.
            var video = Directory.GetFiles(Path.Combine(films, main.SelectedItem!.Item.Name), "*.mkv")[0];
            desktop.Undo = async dialog =>
            {
                var undo = (UndoViewModel)dialog.DataContext;
                await undo.Pending;
                await Settle();
                Save(dialog, "undo-" + theme);
                Expect(dialog.FindName("CancelButton") is Button { IsDefault: true }, "undo", "Cancel is not the default button");
                using (File.Open(video, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await undo.ApplyCommand.ExecuteAsync(null);
                    await Settle();
                    if (!dark)
                        Save(dialog, "undo-in-use-light");
                }
                await undo.LookAgainCommand.ExecuteAsync(null);
                await undo.ApplyCommand.ExecuteAsync(null);
            };
            await main.UndoCommand.ExecuteAsync(null);
            await Settle();
            Expect(main.SelectedItem?.Item.Name.StartsWith("Zvjezdani.brod", StringComparison.Ordinal) == true && main.LastChange is null, "undone", "the old name is not back or not selected");
            if (!dark)
                Save(window, "after-undo-light");

            main.OnlyUntitled = true;
            await Settle();
            if (!dark)
                Save(window, "only-untitled-light");
            main.OnlyUntitled = false;

            // Series, with the smallest window: a full HD screen at 200%.
            main.SelectedSource = main.Sources[1];
            await main.Pending;
            main.SelectedItem = main.Items.First(r => r.Kind == "Series");
            (window.Width, window.Height) = (960, 540);
            await Settle();
            Save(window, "series-small-" + theme);
            main.SelectedSource = main.Sources[2];
            await main.Pending;
            await Settle();
            if (!dark)
                Save(window, "folder-gone-light");
            window.Close();
            MadeUp.Undo(films);
            await StatisticsAsync(root, theme, dark);
            await UpdatesAsync(root, theme, dark);
        }

        // Many titles: the list must stay quick.
        var many = MadeUp.Many(Path.Combine(root, "Many"), 5000, groups: 0);
        new SettingsStore(Path.Combine(root, "data-many")).Save(new AppSettings { Sources = [many] });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (big, bigMain, _) = Open(Path.Combine(root, "data-many"), new MadeUpLookups(), false, 1240, 760);
        await bigMain.Pending;
        await Settle(0);
        var opened = clock.ElapsedMilliseconds;
        clock.Restart();
        bigMain.SortBy(SortColumn.Rating);
        await Settle(0);
        Console.WriteLine($"5000 titles: shown after {opened} ms, sorted in {clock.ElapsedMilliseconds} ms, {Rows(big)} rows made");
        Expect(Rows(big) < 100, "many", "the list is not virtual");

        // The statistics of as many.
        async Task<long> Time(Action act)
        {
            clock.Restart();
            act();
            await bigMain.Statistics.Pending;
            await Settle(0);
            return clock.ElapsedMilliseconds;
        }
        bigMain.Screen = 1;
        var statistics = bigMain.Statistics;
        await statistics.Pending;
        var update = await Time(() => statistics.UpdateCommand.Execute(null));
        var again = await Time(() => statistics.UpdateCommand.Execute(null));
        var directors = await Time(() => statistics.Page = statistics.Directors);
        var actors = await Time(() => statistics.Page = statistics.Actors);
        var everybody = await Time(() => statistics.Actors.Least = statistics.Actors.Leasts[0]);
        var filter = await Time(() => statistics.Actors.People.Filter = "zarko");
        Console.WriteLine($"5000 titles: first update {update} ms, again {again} ms, directors {directors} ms, actors {actors} ms, all actors {everybody} ms, filter {filter} ms, {Rows(big)} rows made");
        Expect(statistics.Overview.Tiles[0].Value.Length == 5 && Rows(big) < 150, "many statistics", $"{statistics.Overview.Tiles[0].Value} titles, or the list is not virtual");
        big.Close();
        var start = clock.ElapsedMilliseconds;
        (big, bigMain, _) = Open(Path.Combine(root, "data-many"), new MadeUpLookups(), false, 1240, 760);
        clock.Restart();
        bigMain.Screen = 1;
        await bigMain.Statistics.Pending;
        await Settle(0);
        Console.WriteLine($"5000 titles: the statistics open after a restart in {clock.ElapsedMilliseconds} ms");
        big.Close();
    }

    /// <summary>The three updates, with their question, the daily limit and the undo of a whole run.</summary>
    private static async Task UpdatesAsync(string root, string theme, bool dark)
    {
        var lookups = new MadeUpLookups();
        var library = MadeUp.ToUpdate(Path.Combine(root, theme, "Films"), lookups);
        var data = Path.Combine(root, "updates-" + theme);
        new SettingsStore(data).Save(new AppSettings { Sources = [library], DarkTheme = dark });
        var (window, main, desktop) = Open(data, lookups, dark, 1240, 760);
        await main.Pending;
        await Settle();
        var button = (Button)window.FindName("UpdateButton");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Settle();
        var menu = button.ContextMenu!;
        Expect(menu.Items.OfType<MenuItem>().All(i => i.IsEnabled), "update menu", "a command is not enabled");
        Save(window, "update-menu-" + theme, menu, button.TransformToAncestor(window).Transform(new Point(0, button.ActualHeight)));
        menu.IsOpen = false;

        lookups.CoversLeft = 5;
        desktop.Covers = async dialog =>
        {
            var covers = (CoversViewModel)dialog.DataContext;
            await Settle(500);
            Save(dialog, "covers-running-" + theme);
            covers.CancelCommand.Execute(null);
            await covers.Pending;
            await Settle();
            if (!dark)
                Save(dialog, "covers-stopped-light");
            covers.CloseCommand.Execute(null);
        };
        await main.FolderCoversCommand.ExecuteAsync(null);
        lookups.CoversLeft = int.MaxValue;
        desktop.Covers = async dialog =>
        {
            var covers = (CoversViewModel)dialog.DataContext;
            await covers.Pending;
            await Settle();
            Save(dialog, "covers-done-" + theme);
            covers.CloseCommand.Execute(null);
        };
        await main.FolderCoversCommand.ExecuteAsync(null);

        desktop.Update = async dialog =>
        {
            var update = (UpdateViewModel)dialog.DataContext;
            await update.Pending;
            await Settle();
            Save(dialog, "fix-prefixes-" + theme);
            update.AskCommand.Execute(null);
            await Settle();
            Expect(dialog.FindName("BackButton") is Button { IsDefault: true, IsVisible: true } && dialog.FindName("ApplyButton") is Button { IsDefault: false }, "question", "the answer that changes nothing is not the default");
            Save(dialog, "fix-prefixes-question-" + theme);
            await update.ApplyCommand.ExecuteAsync(null);
            await Settle();
            Expect(update.Changed == 4, "prefixes", $"{update.Changed} changed");
            update.CloseCommand.Execute(null);
        };
        await main.UpdateFolderCommand.ExecuteAsync(Processing.UpdateKind.Prefixes);
        await Settle();
        if (!dark)
            Save(window, "after-prefixes-light");

        desktop.Show = async dialog =>
        {
            await Settle(700);
            if (!dark)
                Save(dialog, "find-ids-analyze-light");
            ((AnalyzeViewModel)dialog.DataContext).CloseCommand.Execute(null);
        };
        desktop.Update = async dialog =>
        {
            var update = (UpdateViewModel)dialog.DataContext;
            await update.LookUpCommand.ExecuteAsync(null);
            update.SelectedRow = update.Rows[0];
            await Settle();
            Save(dialog, "find-ids-" + theme);
            update.AnalyzeCommand.Execute(null);
            update.CloseCommand.Execute(null);
        };
        await main.UpdateFolderCommand.ExecuteAsync(Processing.UpdateKind.Ids);

        desktop.Update = async dialog =>
        {
            var update = (UpdateViewModel)dialog.DataContext;
            update.Age = update.Ages[^1];
            await Settle();
            if (!dark)
                Save(dialog, "refresh-start-light");
            (lookups.Slow, lookups.Left) = (true, 8);
            var running = update.LookUpCommand.ExecuteAsync(null);
            await Settle(500);
            if (!dark)
                Save(dialog, "refresh-running-light");
            update.StopCommand.Execute(null);
            await running;
            (lookups.Slow, lookups.Left) = (false, 6);
            await update.LookUpCommand.ExecuteAsync(null);
            await Settle();
            Save(dialog, "refresh-limit-" + theme);
            update.SelectedRow = update.Rows.Last(r => r.IsTicked);
            update.AskCommand.Execute(null);
            var last = Path.Combine(update.Rows.Last(r => r.IsTicked).Path, "video.mkv");
            using (File.Open(last, FileMode.Open, FileAccess.Read, FileShare.Read))
                await update.ApplyCommand.ExecuteAsync(null);
            await Settle();
            Save(dialog, "refresh-done-" + theme);
            (dialog.Width, dialog.Height) = (720, 560);
            await Settle();
            if (!dark)
                Save(dialog, "refresh-small-light");
            update.CloseCommand.Execute(null);
        };
        await main.UpdateFolderCommand.ExecuteAsync(Processing.UpdateKind.Refresh);

        desktop.Undo = async dialog =>
        {
            var undo = (UndoViewModel)dialog.DataContext;
            await undo.Pending;
            await Settle();
            Save(dialog, "undo-all-" + theme);
            await undo.ApplyCommand.ExecuteAsync(null);
        };
        await main.UndoCommand.ExecuteAsync(null);
        await Settle();
        if (!dark)
            Save(window, "after-undo-all-light");
        window.Close();
    }

    /// <summary>Each view of the statistics, with some 240 titles in groups and in two sources.</summary>
    private static async Task StatisticsAsync(string root, string theme, bool dark)
    {
        var library = Path.Combine(root, "Filmoteka");
        if (!Directory.Exists(library))
            MadeUp.Many(library, 240, groups: 6);
        var data = Path.Combine(root, "statistics-" + theme);
        string[] sources = [library, Path.Combine(root, "Series"), Path.Combine(root, "Not connected")];
        new SettingsStore(data).Save(new AppSettings { Sources = sources, DarkTheme = dark });
        var (window, main, desktop) = Open(data, new MadeUpLookups(), dark, 1240, 760);
        await main.Pending;
        main.Screen = 1;
        var statistics = main.Statistics;
        async Task Picture(string name, bool always = true)
        {
            await statistics.Pending;
            await Settle();
            if (always || !dark)
                Save(window, $"{name}-{theme}");
        }
        await Picture("statistics-first-time", always: false);

        await statistics.UpdateCommand.ExecuteAsync(null);
        Expect(statistics.HasData && statistics.Problem is null, "statistics", $"no data after the update: {statistics.Problem}");
        Find<Expander>(window)!.IsExpanded = true;
        await Picture("statistics-after-update");
        // As after a restart.
        window.Close();
        (window, main, desktop) = Open(data, new MadeUpLookups(), dark, 1240, 860);
        await main.Pending;
        main.Screen = 1;
        statistics = main.Statistics;
        await Picture("statistics-overview");

        var scopes = Find<ComboBox>(window)!;
        scopes.IsDropDownOpen = true;
        await Settle();
        var popup = (System.Windows.Controls.Primitives.Popup)scopes.Template.FindName("PART_Popup", scopes);
        var list = (FrameworkElement)popup.Child;
        if (!dark)
            Save(window, "statistics-choose-folder-light", list, scopes.TransformToAncestor(window).Transform(new Point(0, scopes.ActualHeight + 3)));
        scopes.IsDropDownOpen = false;

        (window.Width, window.Height) = (1240, 760);
        foreach (var people in new[] { statistics.Directors, statistics.Actors })
        {
            statistics.Page = people;
            await statistics.Pending;
            people.People.SelectedRow = people.People.Rows[1];
            await Picture("statistics-" + people.Name.ToLowerInvariant());
        }
        statistics.Actors.People.Filter = "durd";
        await Settle();
        Expect(statistics.Actors.People.Rows.Count > 0 && statistics.Actors.People.Rows.All(r => r.Cells[1].StartsWith("Đurđ", StringComparison.Ordinal)), "filter", "\"durd\" does not find the names with Đ");
        statistics.Actors.People.Filter = "";

        statistics.Page = statistics.Sizes;
        await Picture("statistics-sizes-before", always: false);
        await statistics.Sizes.MeasureCommand.ExecuteAsync(null);
        await Picture("statistics-sizes");

        statistics.Page = statistics.ToFix;
        await Picture("statistics-to-fix");
        statistics.Scope = statistics.Scopes[1];
        statistics.ToFix.List = statistics.ToFix.Lists[2];
        await Picture("statistics-wrong-prefix", always: false);
        statistics.Scope = statistics.Scopes[0];
        await statistics.Pending;

        // Small, and with a notice.
        (window.Width, window.Height) = (960, 540);
        await statistics.TitlesChangedAsync();
        statistics.Page = statistics.Overview;
        await Picture("statistics-small");
        statistics.Page = statistics.Directors;
        await Picture("statistics-directors-small", always: false);

        // Enter on a title in a group shows it in the folders.
        (window.Width, window.Height) = (1240, 760);
        statistics.Page = statistics.ToFix;
        statistics.ToFix.List = statistics.ToFix.Lists[2];
        await statistics.Pending;
        await Settle();
        var row = statistics.ToFix.List.Rows[0];
        statistics.ToFix.List.SelectedRow = row;
        Press(Find<DataGrid>((DependencyObject)window.FindName("StatisticsPane"))!, Key.Enter);
        await Settle();
        await main.Pending;
        await Settle();
        Expect(main.IsFolders && main.Group is not null && Path.Combine(main.Folder!, main.SelectedItem?.Item.Name ?? "") == row.Folder, "open", "the title is not shown in the folders");
        Save(window, "opened-from-statistics-" + theme);
        window.Close();
        Expect(desktop.Saved is null, "save", "a file was saved");
    }

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child as T is { } found || (found = Find<T>(child)) is not null)
                return found;
        }
        return null;
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject parent) where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i))
            .SelectMany(c => c is T found ? FindAll<T>(c).Prepend(found) : FindAll<T>(c));

    private static int Rows(DependencyObject parent) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent))
        .Select(i => VisualTreeHelper.GetChild(parent, i)).Sum(c => c is DataGridRow ? 1 : Rows(c));

    private static (MainWindow Window, MainViewModel Main, HiddenDesktop Desktop) Open(string data, ILookupSource lookups, bool dark, double width, double height)
    {
        var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = width, Height = height, ShowInTaskbar = false, ShowActivated = false };
        var desktop = new HiddenDesktop();
        var main = new MainViewModel(data, desktop, lookups) { Version = "Version 1.0.5", IsDark = dark, Pace = TimeSpan.Zero, CoverDelay = TimeSpan.Zero };
        window.DataContext = main;
        window.Show();
        return (window, main, desktop);
    }

    private static async Task Settle(int milliseconds = 250)
    {
        await Task.Delay(milliseconds);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Expect(bool ok, string name, string problem)
    {
        if (!ok)
            Problems[name] = problem;
    }

    private static void Press(UIElement element, Key key) => element.RaiseEvent(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    // By its own corner: a brush otherwise centres what it draws, with what is scrolled out of sight.
    private static VisualBrush Picture(FrameworkElement element) => new(element)
    {
        ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect((Point)VisualTreeHelper.GetOffset(element), element.RenderSize),
    };

    /// <summary>What is inside the frame of the window, at twice the size, with a menu drawn where it opened.</summary>
    private static void Save(Window window, string name, FrameworkElement? popup = null, Point at = default)
    {
        var content = (FrameworkElement)window.Content;
        var size = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, new Rect(size));
            context.DrawRectangle(Picture(content), null, new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
            if (popup is not null)
                context.DrawRectangle(Picture(popup), null, new Rect(at, new Size(popup.ActualWidth, popup.ActualHeight)));
        }
        var bitmap = new RenderTargetBitmap((int)(size.Width * 1.5), (int)(size.Height * 1.5), 144, 144, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(_pictures, name + ".png"));
        png.Save(file);
    }

    private sealed class HiddenDesktop : IDesktop
    {
        public Func<AnalyzeWindow, Task> Show { get; set; } = _ => Task.CompletedTask;
        public TaskCompletionSource Closed { get; set; } = new();

        public string? PickFolder(string title) => null;
        public string? Saved { get; set; }
        public string? PickNewFile(string title, string name) => Saved;
        public void OpenFolder(string path) { }
        public string? PickFile(string title, string filter) => null;
        public void OpenLink(Uri link) { }

        public Func<KeysWindow, Task> Keys { get; set; } = _ => Task.CompletedTask;

        public void ShowKeys(KeysViewModel keys) => ShowHidden(new KeysWindow { DataContext = keys }, Keys, () => keys.Problem);
        public void UseTheme(bool dark) => Theme.Use(dark);
        public object? MakeThumbnail(byte[] image) => Pictures.Thumbnail(image);

        public Func<UpdateWindow, Task> Update { get; set; } = _ => Task.CompletedTask;

        public void ShowUpdate(UpdateViewModel update) => ShowHidden(new UpdateWindow { DataContext = update }, Update, () => update.Problem);

        public Func<UndoWindow, Task> Undo { get; set; } = _ => Task.CompletedTask;

        public void ShowUndo(UndoViewModel undo) => ShowHidden(new UndoWindow { DataContext = undo }, Undo, () => undo.Problem);

        public Func<CoversWindow, Task> Covers { get; set; } = _ => Task.CompletedTask;

        public void ShowCovers(CoversViewModel covers) => ShowHidden(new CoversWindow { DataContext = covers }, Covers, () => covers.Problem);

        public void ShowAnalyze(AnalyzeViewModel analyze)
        {
            ShowHidden(new AnalyzeWindow { DataContext = analyze }, Show, () => analyze.Problem);
            Closed.TrySetResult();
        }

        private static void ShowHidden<T>(T dialog, Func<T, Task> show, Func<string?> problem) where T : Window
        {
            (dialog.WindowStartupLocation, dialog.Left, dialog.Top, dialog.ShowActivated) = (WindowStartupLocation.Manual, -20000, 0, false);
            dialog.Loaded += async (_, _) =>
            {
                try
                {
                    await show(dialog);
                }
                catch (Exception e)
                {
                    Problems["dialog"] = e.ToString();
                }
                if (dialog.IsVisible)
                {
                    Problems.TryAdd("dialog", $"it did not close after OK: {problem()}");
                    dialog.Close();
                }
            };
            dialog.ShowDialog();
        }
    }
}
