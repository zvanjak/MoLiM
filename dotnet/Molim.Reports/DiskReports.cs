using Molim.Processing;
using Molim.Store;

namespace Molim.Reports;

/// <summary>The reports that look at the library folders. They only list files and read their sizes.</summary>
public static class DiskReports
{
    private const long BigFile = 1_000_000_000;

    /// <summary>The size of each title's folder, the largest first.</summary>
    /// <param name="unread">Receives a line for each folder that cannot be read.</param>
    public static Table Sizes(IReadOnlyList<LibraryTitle> titles, Action<string> unread, CancellationToken cancel = default) => Sizes(titles, unread, BigFile, cancel);

    internal static Table Sizes(IReadOnlyList<LibraryTitle> titles, Action<string> unread, long bigFile, CancellationToken cancel = default)
    {
        var sizes = new List<(string Folder, long Bytes, int Files, int Big)>();
        foreach (var folder in titles.SelectMany(t => t.Folders).Distinct(LibraryFolder.Names))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var files = FilesIn(new DirectoryInfo(folder)).Select(f => f.Length).ToList();
                sizes.Add((folder, files.Sum(), files.Count, files.Count(f => f >= bigFile)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                unread($"Not measured: {folder}: {e.Message}");
            }
        }
        return new("Sizes of the title folders", [new("GB"), new("bytes"), new("files"), new("files of 1 GB or more"), new("folder")],
            [.. sizes.OrderByDescending(s => s.Bytes).ThenBy(s => s.Folder, LibraryFolder.Names).Select(s => new object?[] { Gigabytes(s.Bytes), s.Bytes, s.Files, s.Big, s.Folder })],
            [Gigabytes(sizes.Sum(s => s.Bytes)), sizes.Sum(s => s.Bytes), sizes.Sum(s => s.Files), sizes.Sum(s => s.Big), "TOTAL"]);
    }

    /// <summary>
    /// The title folders without data, directly in the given folders: those that were never processed, and those that
    /// have a rating in their name but no data file. The database cannot know them.
    /// </summary>
    public static Table Unprocessed(IEnumerable<string> folders, Action<string> unread)
    {
        var rows = new List<object?[]>();
        foreach (var folder in folders.Select(Path.GetFullPath).Distinct(LibraryFolder.Names))
        {
            try
            {
                foreach (var title in LibraryFolder.Entries(folder).OfType<DirectoryInfo>().Where(d => !LibraryFolder.IsLink(d)))
                {
                    if (!LibraryPlanner.IsProcessed(title.Name))
                        rows.Add([folder, title.Name, "not processed"]);
                    else if (!LibraryFolder.Entries(title.FullName).OfType<FileInfo>().Any(f => TitleFileReader.IsTitleFile(f.Name)))
                        rows.Add([folder, title.Name, "no data file"]);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                unread($"Not read: {folder}: {e.Message}");
            }
        }
        return new("Title folders without data", [new("folder"), new("title folder", 80), new("reason")], rows);
    }

    private static double Gigabytes(long bytes) => Math.Round(bytes / 1e9, 3);

    private static IEnumerable<FileInfo> FilesIn(DirectoryInfo folder)
    {
        foreach (var entry in LibraryFolder.Entries(folder.FullName))
        {
            if (entry is FileInfo file && file.LinkTarget is null)
                yield return file;
            else if (entry is DirectoryInfo inner && !LibraryFolder.IsLink(inner))
            {
                foreach (var deeper in FilesIn(inner))
                    yield return deeper;
            }
        }
    }
}
