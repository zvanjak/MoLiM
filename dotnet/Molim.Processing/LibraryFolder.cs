using Molim.Core;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Molim.Processing;

/// <summary>Reads a library folder. Nothing here changes it.</summary>
internal static class LibraryFolder
{
    // Links are followed nowhere: what is behind them is not part of the library.
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Compares names as Windows does.</summary>
    public static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>The full path of a folder that may be processed.</summary>
    /// <exception cref="ProcessingException">It does not exist, or is the root of the drive where Windows is.</exception>
    public static string Require(string folder)
    {
        var full = FullPath(folder);
        if (!Directory.Exists(full))
            throw new ProcessingException($"The folder does not exist, or its drive is not connected: {full}");
        if (IsRoot(full))
        {
            // Also under another letter or as a share.
            if (Directory.Exists(Path.Combine(full, "Windows", "System32")))
                RefuseWindows(full);
            return full;
        }
        try
        {
            if (Directory.ResolveLinkTarget(full, returnFinalTarget: true) is { } target && IsRoot(target.FullName))
                throw new ProcessingException($"The folder is a link to a whole drive. Choose the drive itself: {full}");
        }
        catch (IOException e)
        {
            throw new ProcessingException($"The folder cannot be read: {e.Message}");
        }
        return full;
    }

    /// <summary>The full path, without a look at the disk.</summary>
    /// <exception cref="ProcessingException">It is unclear, or the root of the drive where Windows is.</exception>
    internal static string FullPath(string folder)
    {
        var full = Normalize(folder);
        if (Roots.IsWindowsDrive(full))
            RefuseWindows(full);
        return full;
    }

    /// <summary>The full path, also of the drive of Windows: enough to look at a folder, but not to change it.</summary>
    /// <exception cref="ProcessingException">It is unclear.</exception>
    internal static string Normalize(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            throw new ProcessingException("No folder was given.");
        // "\\?\Z:\" would get around the checks for a root, and "Z:" and "\Movies" depend on the current drive.
        if (folder.Replace('/', '\\') is var p && (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal)))
            throw new ProcessingException($"Write the folder without the prefix: {folder}");
        if (Path.IsPathRooted(folder) && !Path.IsPathFullyQualified(folder))
            throw new ProcessingException($"Write the whole path of the folder: {folder}");

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    private static void RefuseWindows(string path) =>
        throw new ProcessingException($"Windows is installed on this drive, so MoLiM changes nothing directly in {path}. Choose the folder in it that has the movies or series.");

    internal static bool IsRoot(string path) => Roots.IsRoot(path);

    /// <summary>A plan can come from a file: in a root it must not name a folder of Windows or of the disk.</summary>
    /// <param name="names">Paths inside the root.</param>
    /// <exception cref="ProcessingException">It does.</exception>
    public static void RequireNoSystem(string root, IEnumerable<string> names)
    {
        if (IsRoot(root) && names.FirstOrDefault(n => Roots.IsSystemName(n.Split('\\', '/')[0])) is { } name)
            throw new ProcessingException($"'{name}' belongs to Windows or to the disk, and is no title.");
    }

    /// <summary>A plan or a log must not become a part of the library.</summary>
    /// <param name="titles">The folders inside the root that will be changed.</param>
    public static void RequireOutside(string path, string root, string what, IEnumerable<string>? titles = null)
    {
        path = Path.GetFullPath(path);
        if (IsInLibrary(path, root) || (titles ?? []).Any(t => Roots.IsInside(path, Path.Combine(root, t))))
            throw new ProcessingException($"Choose a place for the {what} outside the library folder{(IsRoot(root) ? ", or in a folder of its own" : "")}: {path}");
    }

    /// <summary>
    /// Whether a file would be among the titles. When a whole drive is the library, other folders on it are not: only what is
    /// directly on the drive or in the folder of a title.
    /// </summary>
    public static bool IsInLibrary(string path, string root)
    {
        if (!Roots.IsInside(path, root))
            return false;
        if (!IsRoot(root))
            return true;
        var parts = path[Path.TrimEndingDirectorySeparator(root).Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 || parts[..^1].Any(LibraryPlanner.IsProcessed);
    }

    public static IEnumerable<FileSystemInfo> Entries(string folder) =>
        new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Everything).OrderBy(e => e.Name, Names).ThenBy(e => e.Name, StringComparer.Ordinal);

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>
    /// True for a symbolic link or a junction. Other special folders, such as those of OneDrive, are ordinary here.
    /// </summary>
    public static bool IsLink(DirectoryInfo folder)
    {
        try
        {
            return folder.LinkTarget is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Reading the folder will fail too, and that is reported.
            return false;
        }
    }

    /// <summary>A mark that changes when a file in the folder is added, removed, renamed or written. The cover does not count.</summary>
    public static string ContentsOf(string folder)
    {
        var lines = new List<string>();
        Collect(folder, "");
        return Hash(lines);

        void Collect(string path, string prefix)
        {
            foreach (var entry in Entries(path).Where(e => prefix.Length > 0 || !CoverFile.IsCover(e.Name)))
            {
                var name = prefix + entry.Name;
                if (entry is DirectoryInfo directory)
                {
                    lines.Add($"{name}/");
                    if (!IsLink(directory))
                        Collect(directory.FullName, name + "/");
                }
                else
                {
                    lines.Add(Describe(entry.FullName, name));
                }
            }
        }
    }

    /// <summary>The same for some files at the top of the library folder.</summary>
    public static string ContentsOf(string folder, IEnumerable<string> files) => Hash(files.Select(f => Describe(Path.Combine(folder, f), f)));

    // Asked of the file itself: the size and time in a folder listing can be out of date on Windows.
    private static string Describe(string path, string name)
    {
        var file = new FileInfo(path);
        return string.Create(CultureInfo.InvariantCulture, $"{name}|{file.Length}|{file.LastWriteTimeUtc.Ticks}");
    }

    private static string Hash(IEnumerable<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.Unicode.GetBytes(string.Join('\n', lines))));
}
