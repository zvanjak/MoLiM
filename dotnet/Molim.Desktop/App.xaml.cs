using System.IO;
using System.Windows;
using Molim.ViewModels;

namespace Molim.Desktop;

/// <summary>Starts the window. "--data FOLDER" keeps the settings, the logs and the cache somewhere else, for a trial.</summary>
public partial class App : Application
{
    private LookupSource? _lookups;
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var data = e.Args is ["--data", var folder] ? Path.GetFullPath(folder)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoLiM");
        _instance = new SingleInstance(data);
        if (!_instance.IsFirst)
        {
            _instance.ShowOther();
            Shutdown();
            return;
        }
        _lookups = new LookupSource(data, new ApiKeySource(data, new UserProtector(), Path.Combine(Environment.CurrentDirectory, ".env"), Path.Combine(data, ".env")));
        DispatcherUnhandledException += (_, error) =>
        {
            // The work on the disk is recorded step by step, so going on is safe.
            MessageBox.Show(_lookups.Redact($"Something unexpected went wrong ({error.Exception.GetType().Name}): {error.Exception.Message}"), "MoLiM", MessageBoxButton.OK, MessageBoxImage.Error);
            error.Handled = true;
        };

        var window = new MainWindow();
        window.DataContext = new MainViewModel(data, new DesktopServices(window), _lookups) { Version = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}" };
        window.Show();
        _instance.WhenAsked(() => Dispatcher.InvokeAsync(() =>
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
        }));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _lookups?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
