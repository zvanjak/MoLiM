using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Molim.ViewModels;

namespace Molim.Desktop;

/// <summary>What the view models ask of Windows.</summary>
internal sealed class DesktopServices(Window owner) : IDesktop
{
    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    public string? PickNewFile(string title, string name)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = name, DefaultExt = ".csv", Filter = "CSV file (*.csv)|*.csv", OverwritePrompt = true };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public void OpenFolder(string path) => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path } })?.Dispose();

    public void UseTheme(bool dark) => Theme.Use(dark);

    public void ShowAnalyze(AnalyzeViewModel analyze) => new AnalyzeWindow { DataContext = analyze, Owner = Front }.ShowDialog();

    public void ShowUndo(UndoViewModel undo) => new UndoWindow { DataContext = undo, Owner = owner }.ShowDialog();

    public void ShowUpdate(UpdateViewModel update) => new UpdateWindow { DataContext = update, Owner = owner }.ShowDialog();

    /// <summary>The dialog from which another one is opened, or the main window.</summary>
    private Window Front => owner.OwnedWindows.OfType<UpdateWindow>().FirstOrDefault() ?? owner;
}

/// <summary>Light or dark, also while the window is open.</summary>
internal static class Theme
{
    private const int UseImmersiveDarkMode = 20;

    public static bool IsDark { get; private set; }

    public static void Use(bool dark)
    {
        IsDark = dark;
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/MoLiM;component/Themes/Palette.{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute),
        };
        foreach (Window window in Application.Current.Windows)
            ColourTitleBar(window);
    }

    /// <summary>Call when the window has its handle.</summary>
    public static void ColourTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var on = IsDark ? 1 : 0;
        // An older Windows just refuses.
        if (handle != 0)
            _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
