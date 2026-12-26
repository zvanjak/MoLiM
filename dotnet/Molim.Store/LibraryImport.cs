using Molim.Core;
using System.Globalization;

namespace Molim.Store;

/// <summary>What an import did.</summary>
public sealed class ImportReport
{
    /// <summary>The data files found, readable or not.</summary>
    public int Files { get; internal set; }

    public Dictionary<SaveOutcome, int> Movies { get; } = [];
    public Dictionary<SaveOutcome, int> Series { get; } = [];

    /// <summary>Files without an IMDb id; they were matched by name and year.</summary>
    public List<string> WithoutId { get; } = [];

    /// <summary>Files and folders that could not be read. What the database knew about them stays.</summary>
    public List<(string Path, string Reason)> Errors { get; } = [];

    /// <summary>Links to other folders. They are not followed, and what the database knew about them stays.</summary>
    public List<string> SkippedLinks { get; } = [];

    /// <summary>Folders without any data file. What the database knew about them stays.</summary>
    public List<string> FoldersWithoutFiles { get; } = [];

    public int RemovedLocations { get; internal set; }
}

/// <summary>
/// Reads the text files of a library into a database. The library is only read: no file or folder in it is
/// written, moved, renamed or deleted. A repeated import updates the database and never adds a title twice.
/// </summary>
public static class LibraryImport
{
    private const int ProgressEvery = 100;

    // The recycle bins of Windows and of a network disk, and a folder that Windows lets nobody read.
    private static readonly HashSet<string> NotLibrary = new(["$RECYCLE.BIN", "#recycle", "System Volume Information"], StringComparer.OrdinalIgnoreCase);

    // Paths are compared as the file system does, so that "z:\" and "Z:\" are one place on Windows.
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Reads every data file under the folders and commits the result.</summary>
    /// <param name="progress">Receives a line now and then.</param>
    /// <exception cref="DirectoryNotFoundException">One of the folders does not exist. Nothing was done.</exception>
    /// <exception cref="StoreException">The database failed. It is as it was before.</exception>
    /// <exception cref="OperationCanceledException">The database is as it was before.</exception>
    public static ImportReport Run(LibraryStore store, IEnumerable<string> folders, Action<string>? progress = null, CancellationToken cancel = default)
    {
        List<string> roots = [.. folders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))];
        if (roots.Find(root => !Directory.Exists(root)) is { } missing)
            throw new DirectoryNotFoundException($"not a folder: {missing}");
        try
        {
            var report = new ImportReport();
            var (seen, scanned, unread, copies) = Read(roots, report, progress, cancel);
            progress?.Invoke("Saving");
            Save(store, copies, report, cancel);
            Forget(store, seen, scanned, unread, report);
            store.RemoveUnusedNames();
            store.Commit();
            return report;
        }
        catch
        {
            store.Rollback();
            throw;
        }
    }

    private sealed record Copy(TitleRecord Record, string Path);

    private static (HashSet<string> Seen, List<string> Scanned, List<string> Unread, List<List<Copy>> Copies) Read(
        List<string> roots, ImportReport report, Action<string>? progress, CancellationToken cancel)
    {
        var seen = new HashSet<string>(Paths);
        var scanned = new List<string>();
        var unread = new List<string>();
        var titles = new Dictionary<(TitleKind, string?, string?, long?), List<Copy>>();
        var copies = new List<List<Copy>>();
        foreach (var root in roots)
        {
            progress?.Invoke($"Reading {root}");
            var found = false;
            foreach (var path in DataFiles(root, report, unread, cancel))
            {
                cancel.ThrowIfCancellationRequested();
                found = true;
                if (!seen.Add(path))
                    continue; // one of the folders is inside another
                report.Files++;
                if (report.Files % ProgressEvery == 0)
                    progress?.Invoke(string.Create(CultureInfo.InvariantCulture, $"  {report.Files} files read"));
                TitleRecord record;
                try
                {
                    record = TitleFileReader.Read(path);
                }
                catch (Exception e) when (e is TextFileException or IOException or UnauthorizedAccessException)
                {
                    report.Errors.Add((path, e.Message));
                    continue;
                }
                if (record.ImdbId is null)
                    report.WithoutId.Add(path);
                var key = record.ImdbId is { } id ? (record.Kind, id, null, (long?)null) : (record.Kind, (string?)null, record.Name, record.Year);
                if (!titles.TryGetValue(key, out var group))
                {
                    titles[key] = group = [];
                    copies.Add(group);
                }
                group.Add(new Copy(record, path));
            }
            if (found)
                scanned.Add(root);
            else
                report.FoldersWithoutFiles.Add(root);
        }
        return (seen, scanned, unread, copies);
    }

    /// <summary>
    /// The same title is often in several folders (director, actor, decade). It is stored once, from the copy
    /// saved last, with every place.
    /// </summary>
    private static void Save(LibraryStore store, List<List<Copy>> copies, ImportReport report, CancellationToken cancel)
    {
        var known = Enum.GetValues<TitleKind>().ToDictionary(
            kind => kind, kind => store.Locations(kind).Keys.GroupBy(p => p, Paths).ToDictionary(g => g.Key, g => g.Last(), Paths));

        // Titles with an id go first, so that copies without one can join them.
        foreach (var group in copies.OrderBy(g => g[0].Record.ImdbId is null))
        {
            cancel.ThrowIfCancellationRequested();
            var newest = group.MaxBy(c => (c.Record.SavedOn ?? "", c.Path), Comparer<(string SavedOn, string Path)>.Create((a, b) =>
                CodePoints.Compare(a.SavedOn, b.SavedOn) is var order and not 0 ? order : CodePoints.Compare(a.Path, b.Path)))!.Record;
            var (id, outcome) = store.Save(newest);
            var counts = newest.Kind == TitleKind.Movie ? report.Movies : report.Series;
            counts[outcome] = counts.GetValueOrDefault(outcome) + 1;
            foreach (var copy in group)
            {
                var path = known[newest.Kind].GetValueOrDefault(copy.Path, copy.Path);
                store.SaveLocation(newest.Kind, id, path, Path.GetDirectoryName(path)!);
            }
        }
    }

    /// <summary>
    /// Removes the places that are gone, for example after a folder was renamed. A folder without any data file
    /// is more likely a drive that is not connected, so nothing is removed for it.
    /// </summary>
    private static void Forget(LibraryStore store, HashSet<string> seen, List<string> scanned, List<string> unread, ImportReport report)
    {
        foreach (var kind in Enum.GetValues<TitleKind>())
        {
            foreach (var path in store.Locations(kind).Keys)
            {
                if (seen.Contains(path) || !scanned.Exists(f => IsInside(path, f)) || unread.Exists(f => IsInside(path, f)))
                    continue;
                store.RemoveLocation(kind, path);
                report.RemovedLocations++;
            }
        }
    }

    /// <summary>The data files in a folder, then those in its subfolders, both by name.</summary>
    private static IEnumerable<string> DataFiles(string folder, ImportReport report, List<string> unread, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        List<FileSystemInfo> entries;
        try
        {
            entries = [.. new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unread.Add(folder);
            report.Errors.Add((folder, e.Message));
            yield break;
        }
        var isRoot = Roots.IsRoot(folder);
        entries.Sort((a, b) => CodePoints.Compare(a.Name, b.Name));

        foreach (var file in entries.Where(e => e is FileInfo && TitleFileReader.IsTitleFile(e.Name)))
            yield return Path.Combine(folder, file.Name);
        foreach (var subfolder in entries.OfType<DirectoryInfo>().Where(d => !NotLibrary.Contains(d.Name) && !(isRoot && Roots.IsSystem(d))))
        {
            var path = Path.Combine(folder, subfolder.Name);
            if (subfolder.LinkTarget is not null)
            {
                // It could lead back to a folder above it.
                unread.Add(path);
                report.SkippedLinks.Add(path);
                continue;
            }
            foreach (var file in DataFiles(path, report, unread, cancel))
                yield return file;
        }
    }

    private static bool IsInside(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>Compares texts by code point, as Python sorts them; .NET's ordinal order puts emoji before some other characters.</summary>
internal static class CodePoints
{
    public static int Compare(string a, string b)
    {
        for (var i = 0; i < a.Length && i < b.Length; i++)
        {
            if (a[i] == b[i])
                continue;
            var (first, second) = (char.IsSurrogate(a[i]), char.IsSurrogate(b[i]));
            return first == second ? a[i].CompareTo(b[i]) : first ? 1 : -1;
        }
        return a.Length.CompareTo(b.Length);
    }
}
