using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Molim.Desktop;

/// <summary>One MoLiM for each data folder. A second one shows the window of the first and ends.</summary>
internal sealed class SingleInstance : IDisposable
{
    /// <summary>Every MoLiM holds this. The setup waits until nobody does: see AppMutex in build/MoLiM.iss, and never change it.</summary>
    private const string Running = "MoLiM-running-7C0B";

    private readonly Mutex _running = new(false, Running);
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _waiting;

    public SingleInstance(string dataFolder)
    {
        // Windows does not tell upper and lower case apart in a path.
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder)).ToUpperInvariant();
        var name = $@"Local\MoLiM-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..24]}";
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, name, out var isNew);
        IsFirst = isNew;
    }

    /// <summary>False when another MoLiM uses the data folder.</summary>
    public bool IsFirst { get; }

    /// <summary>Asks the other MoLiM to show its window.</summary>
    public void ShowOther()
    {
        // Windows lets only the program in front put another one there.
        AllowSetForegroundWindow(-1);
        _show.Set();
    }

    /// <param name="show">Called on another thread.</param>
    public void WhenAsked(Action show) => _waiting = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _waiting?.Unregister(null);
        _show.Dispose();
        _running.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int process);
}
