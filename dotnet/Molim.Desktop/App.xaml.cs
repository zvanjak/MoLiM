using System.IO;
using System.Windows;
using Molim.ViewModels;

namespace Molim.Desktop;

/// <summary>Starts the window. "--data FOLDER" keeps the settings, the logs and the cache somewhere else, for a trial.</summary>
public partial class App : Application
{
    private LookupSource? _lookups;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var data = e.Args is ["--data", var folder] ? Path.GetFullPath(folder)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoLiM");
        _lookups = new LookupSource(data, Path.Combine(Environment.CurrentDirectory, ".env"), Path.Combine(data, ".env"));
        DispatcherUnhandledException += (_, error) =>
        {
            // The work on the disk is recorded step by step, so going on is safe.
            MessageBox.Show(_lookups.Redact($"Something unexpected went wrong ({error.Exception.GetType().Name}): {error.Exception.Message}"), "MoLiM", MessageBoxButton.OK, MessageBoxImage.Error);
            error.Handled = true;
        };

        var window = new MainWindow();
        window.DataContext = new MainViewModel(data, new DesktopServices(window), _lookups);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _lookups?.Dispose();
        base.OnExit(e);
    }
}
