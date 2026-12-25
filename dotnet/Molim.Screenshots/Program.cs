using System.IO;
using System.Windows;
using System.Windows.Controls;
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
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Give the folder for the pictures.");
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

    private static async Task RunAsync(string root)
    {
        var films = MadeUp.Library(root);
        foreach (var dark in new[] { false, true })
        {
            var theme = dark ? "dark" : "light";
            var data = Path.Combine(root, "data-" + theme);
            var lookups = new MadeUpLookups();

            // The first start.
            var (window, main, _) = Open(Path.Combine(root, "empty-" + theme), lookups, dark, 1240, 760);
            await Settle();
            if (!dark)
                Save(window, "first-start-light");
            window.Close();

            new SettingsStore(data).Save(new AppSettings { Sources = [films, Path.Combine(root, "Series"), Path.Combine(root, "Not connected")], DarkTheme = dark });
            (window, main, var desktop) = Open(data, lookups, dark, 1240, 760);
            await main.Pending;
            main.SelectedItem = main.Items.First(r => r.Title == "Šuma u snijegu");
            await Settle();
            Save(window, "main-" + theme);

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
        }

        // Many titles: the list must stay quick.
        var many = Directory.CreateDirectory(Path.Combine(root, "Many")).FullName;
        for (var i = 0; i < 5000; i++)
            Directory.CreateDirectory(Path.Combine(many, $"_Naslov {i}  (1990) IMDB-7.{i % 10} Drama,  CAST - Mia,"));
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
        big.Close();
    }

    private static int Rows(DependencyObject parent) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent))
        .Select(i => VisualTreeHelper.GetChild(parent, i)).Sum(c => c is DataGridRow ? 1 : Rows(c));

    private static (MainWindow Window, MainViewModel Main, HiddenDesktop Desktop) Open(string data, ILookupSource lookups, bool dark, double width, double height)
    {
        var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Width = width, Height = height, ShowInTaskbar = false, ShowActivated = false };
        var desktop = new HiddenDesktop();
        var main = new MainViewModel(data, desktop, lookups) { IsDark = dark };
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
        public TaskCompletionSource Closed { get; } = new();

        public string? PickFolder(string title) => null;
        public void OpenFolder(string path) { }
        public void UseTheme(bool dark) => Theme.Use(dark);

        public Func<UndoWindow, Task> Undo { get; set; } = _ => Task.CompletedTask;

        public void ShowUndo(UndoViewModel undo) => ShowHidden(new UndoWindow { DataContext = undo }, Undo, () => undo.Problem);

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
