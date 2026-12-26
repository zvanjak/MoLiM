using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Molim.Core;

/// <summary>What is special about the root of a drive or of a network share.</summary>
internal static partial class Roots
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    // Only whole names: a film whose folder has more in its name is not meant.
    private static readonly HashSet<string> SystemNames = new(Names)
    {
        "$RECYCLE.BIN", "RECYCLER", "RECYCLED", "System Volume Information", "Recovery", "Windows", "Windows.old", "Program Files", "Program Files (x86)", "Program Files (Arm)",
        "ProgramData", "Users", "Documents and Settings", "PerfLogs", "MSOCache", "Config.Msi", "WindowsApps", "WpSystem", "WUDownloadCache",
        "$WinREAgent", "$SysReset", "$GetCurrent", "$Windows.~BT", "$Windows.~WS",
        "@eaDir", "#recycle", "@Recycle", "@Recently-Snapshot", "#snapshot", ".snapshot", ".snapshots", ".recycle", "@tmp", "@Transcode", "lost+found",
        ".Trash", ".Trashes", ".Spotlight-V100", ".fseventsd", ".TemporaryItems", ".DocumentRevisions-V100",
    };

    /// <summary>For tests, which must not touch a real drive. What it says holds beside the real rules and never instead of them.</summary>
    internal sealed record Pretend
    {
        /// <summary>A folder that counts as the root of a drive.</summary>
        public string? Root { get; init; }

        /// <summary>It is the drive of Windows.</summary>
        public bool IsWindows { get; init; }

        /// <summary>The network share behind the start of a path.</summary>
        public Dictionary<string, string> Shares { get; init; } = new(Names);
    }

    internal static readonly AsyncLocal<Pretend?> ForTest = new();

    /// <summary>Does not touch the disk.</summary>
    public static bool IsRoot(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        return (Path.GetPathRoot(path) is { } root && path.Length <= Path.TrimEndingDirectorySeparator(root).Length)
            || (ForTest.Value?.Root is { } also && Names.Equals(path, also));
    }

    /// <summary>The root of the drive where Windows is. Does not touch the disk.</summary>
    public static bool IsWindowsDrive(string path) => IsRoot(path)
        && ((ForTest.Value is { IsWindows: true, Root: { } root } && Names.Equals(Path.TrimEndingDirectorySeparator(path), root))
            || (Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } windows && Names.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(windows))));

    /// <summary>A folder of Windows or of a network disk, when it is in a root.</summary>
    public static bool IsSystemName(string name) => SystemNames.Contains(name) || UserTrash().IsMatch(name);

    [GeneratedRegex(@"^\.Trash-[0-9]+$")]
    private static partial Regex UserTrash();

    /// <summary>Something in a root that is never a title.</summary>
    public static bool IsSystem(FileSystemInfo entry) => entry.Attributes.HasFlag(FileAttributes.Hidden) || IsSystemName(entry.Name);

    // ----------------------------------------------------------------------- //
    // A mapped drive and its share are one place

    /// <summary>The path with the network share in the place of a mapped drive letter. Does not touch the network.</summary>
    public static string Real(string path) => Resolver()(path);

    /// <summary>The same for many paths: each drive is asked once.</summary>
    public static Func<string, string> Resolver()
    {
        var shares = new ConcurrentDictionary<string, string?>(Names);
        return path =>
        {
            foreach (var (start, share) in ForTest.Value?.Shares ?? [])
            {
                if (IsInside(path, start))
                    return share + path[start.Length..];
            }
            if (path.Length < 2 || path[1] != ':' || !char.IsAsciiLetter(path[0]) || shares.GetOrAdd(path[..2], ShareOf) is not { } found)
                return path;
            var rest = path[2..].TrimStart('\\', '/');
            return rest.Length == 0 ? found : $@"{found}\{rest}";
        };
    }

    /// <summary>The share where the folder is, or null for a drive of this computer.</summary>
    public static string? Share(string path) => Real(path) is var real && real.StartsWith(@"\\", StringComparison.Ordinal) ? Path.TrimEndingDirectorySeparator(real) : null;

    /// <summary>The same place, also when one is written with a drive letter and the other one with its share.</summary>
    public static bool IsSame(string a, string b) => Names.Equals(Trimmed(a), Trimmed(b));

    /// <summary>
    /// Two shares with one name on servers with two names. They can be one computer under its name and its address, and only
    /// somebody who knows the network can say that.
    /// </summary>
    public static bool MayBeSame(string a, string b)
    {
        var (x, y) = (Trimmed(a), Trimmed(b));
        return !Names.Equals(x, y) && x.StartsWith(@"\\", StringComparison.Ordinal) && y.StartsWith(@"\\", StringComparison.Ordinal)
            && x.IndexOf('\\', 2) is > 0 and var i && y.IndexOf('\\', 2) is > 0 and var j && Names.Equals(x[i..], y[j..]);
    }

    private static string Trimmed(string path) => Path.TrimEndingDirectorySeparator(Real(path));

    /// <summary>True also for the folder itself.</summary>
    public static bool IsInside(string path, string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && (path.Length == folder.Length || Path.EndsInDirectorySeparator(folder) || path[folder.Length] is '\\' or '/');
    }

    private static string? ShareOf(string drive)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var name = new StringBuilder(1024);
        var length = name.Capacity;
        return WNetGetConnection(drive, name, ref length) == 0 && name.Length > 0 ? name.ToString() : null;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetGetConnectionW")]
    private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);
}
