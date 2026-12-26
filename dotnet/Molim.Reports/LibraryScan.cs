using Molim.Core;
using Molim.Processing;

namespace Molim.Reports;

public enum FindingKind
{
    /// <summary>A folder or loose video that still needs a proper title.</summary>
    NoTitle,

    /// <summary>A folder with a title, but without its text file.</summary>
    NoData,

    WrongPrefix,
}

/// <summary>Something in a library that needs a look.</summary>
/// <param name="Folder">The folder that holds the title folder.</param>
/// <param name="Name">The name of the title folder, or for loose files the one that they would get.</param>
public sealed record Finding(FindingKind Kind, string Folder, string Name, bool IsSeries)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Path => System.IO.Path.Combine(Folder, Name);
}

/// <summary>
/// Looks through library folders by name, also in the folders that hold title folders, such as those for directors.
/// It only lists folders, and does not look into the title folders.
/// </summary>
public sealed class LibraryScan
{
    // "Movies\Directors\Ana Anić\Film" has three folders above the title.
    private const int DeepestGroup = 4;

    private readonly HashSet<string> _visited = new(LibraryFolder.Names);
    private readonly Func<string, string> _real = Roots.Resolver();

    /// <summary>The paths of the folders that have a proper title.</summary>
    public List<string> TitleFolders { get; } = [];

    /// <summary>Without <see cref="FindingKind.NoData"/>, which this does not check.</summary>
    public List<Finding> Findings { get; } = [];

    /// <summary>Folders that could not be read, and links, which are not followed.</summary>
    public List<(string Path, string Reason)> Problems { get; } = [];

    private LibraryScan()
    {
    }

    /// <exception cref="OperationCanceledException"/>
    public static LibraryScan Run(IEnumerable<string> folders, CancellationToken cancel = default)
    {
        var scan = new LibraryScan();
        foreach (var folder in folders)
            scan.Visit(folder, 0, cancel);
        return scan;
    }

    private void Visit(string folder, int depth, CancellationToken cancel)
    {
        if (!_visited.Add(_real(folder)))
            return; // one of the folders is inside another, or the same under another name
        IReadOnlyList<LibraryItem> items;
        try
        {
            items = LibraryContents.Read(folder, cancel);
        }
        catch (ProcessingException e)
        {
            Problems.Add((folder, e.Message));
            return;
        }
        foreach (var item in items)
        {
            var path = Path.Combine(folder, item.Name);
            switch (item.State)
            {
                case ItemState.Titled:
                    TitleFolders.Add(path);
                    if (LibraryReports.HasWrongPrefix(item.Name))
                        Findings.Add(new(FindingKind.WrongPrefix, folder, item.Name, item.IsSeries));
                    break;
                case ItemState.Blocked:
                    Problems.Add((path, item.Message ?? ""));
                    break;
                case ItemState.Group:
                case ItemState.Untitled when item.LooseFiles.Count == 0 && depth < DeepestGroup && HoldsTitles(path, DeepestGroup - depth, cancel):
                    Visit(path, depth + 1, cancel);
                    break;
                default:
                    Findings.Add(new(FindingKind.NoTitle, folder, item.Name, item.IsSeries));
                    break;
            }
        }
    }

    private static bool HoldsTitles(string folder, int depth, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            var inside = LibraryFolder.Entries(folder).OfType<DirectoryInfo>().Where(d => !LibraryFolder.IsLink(d)).ToList();
            return inside.Exists(d => LibraryPlanner.IsProcessed(d.Name)) || (depth > 0 && inside.Exists(d => HoldsTitles(d.FullName, depth - 1, cancel)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ----------------------------------------------------------------------- //

    /// <summary>What has no title or no data, as a table.</summary>
    public static Table WithoutData(IEnumerable<Finding> findings)
    {
        var found = findings.Where(f => f.Kind is FindingKind.NoTitle or FindingKind.NoData).OrderBy(f => f.Kind).ThenBy(f => f.Path, LibraryFolder.Names).ToList();
        return new("Without a title or without data", [new("title folder", 80), new("reason"), new("folder")],
            [.. found.Select(f => new object?[] { f.Name, f.Kind == FindingKind.NoTitle ? "needs a title" : "no data file", f.Folder })]) { RowFolders = [.. found.Select(f => f.Path)] };
    }

    public static Table WrongPrefixes(IEnumerable<Finding> findings) =>
        LibraryReports.Prefixes(findings.Where(f => f.Kind == FindingKind.WrongPrefix).Select(f => f.Path).Order(LibraryFolder.Names));
}
