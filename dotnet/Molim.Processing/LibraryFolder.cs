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
    /// <exception cref="ProcessingException">It does not exist, or is the root of a drive or of a network share.</exception>
    public static string Require(string folder)
    {
        var full = FullPath(folder);
        if (!Directory.Exists(full))
            throw new ProcessingException($"The folder does not exist: {full}");
        try
        {
            if (Directory.ResolveLinkTarget(full, returnFinalTarget: true) is { } target)
                RefuseRoot(target.FullName);
        }
        catch (IOException e)
        {
            throw new ProcessingException($"The folder cannot be read: {e.Message}");
        }
        return full;
    }

    /// <summary>The full path, without a look at the disk.</summary>
    /// <exception cref="ProcessingException">It is unclear, or the root of a drive or of a network share.</exception>
    internal static string FullPath(string folder)
    {
        var full = Normalize(folder);
        RefuseRoot(full);
        return full;
    }

    /// <summary>The full path, also of a root: enough to look at a folder, but not to change it.</summary>
    /// <exception cref="ProcessingException">It is unclear.</exception>
    internal static string Normalize(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            throw new ProcessingException("No folder was given.");
        // "\\?\Z:\" would get around the check for a root, and "Z:" and "\Movies" depend on the current drive.
        if (folder.Replace('/', '\\') is var p && (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal)))
            throw new ProcessingException($"Write the folder without the prefix: {folder}");
        if (Path.IsPathRooted(folder) && !Path.IsPathFullyQualified(folder))
            throw new ProcessingException($"Write the whole path of the folder: {folder}");

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    private static void RefuseRoot(string path)
    {
        if (IsRoot(path))
            throw new ProcessingException($"Refusing to process the root of a drive or of a network share: {path}");
    }

    internal static bool IsRoot(string path) =>
        Path.GetPathRoot(path) is { } root
        && Path.TrimEndingDirectorySeparator(path).Length <= Path.TrimEndingDirectorySeparator(root).Length;

    /// <summary>A plan or a log must not become a part of the library.</summary>
    public static void RequireOutside(string path, string root, string what)
    {
        if (Names.Equals(Path.GetFullPath(path), root) || Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ProcessingException($"Choose a place for the {what} outside the library folder: {path}");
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

    /// <summary>A mark that changes when a file in the folder is added, removed, renamed or written.</summary>
    public static string ContentsOf(string folder)
    {
        var lines = new List<string>();
        Collect(folder, "");
        return Hash(lines);

        void Collect(string path, string prefix)
        {
            foreach (var entry in Entries(path))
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
