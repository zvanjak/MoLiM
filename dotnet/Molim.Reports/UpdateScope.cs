using Molim.Processing;

namespace Molim.Reports;

/// <summary>Lists the title folders for an update. It only lists folders.</summary>
public static class UpdateScope
{
    /// <summary>All titles in a folder, also those in the groups in it.</summary>
    /// <param name="names">Only the title folders with these names; null for all.</param>
    /// <exception cref="ProcessingException">The folder may not be changed, or a name is not in it.</exception>
    /// <exception cref="OperationCanceledException"/>
    public static UpdateRequest In(UpdateKind kind, string folder, IReadOnlyCollection<string>? names = null, CancellationToken cancel = default)
    {
        var root = LibraryFolder.Require(folder);
        var scan = LibraryScan.Run([root], cancel);
        if (scan.Problems.Find(p => p.Path == root) is { Reason: { } reason })
            throw new ProcessingException(reason);
        if (!Directory.Exists(root))
            throw new LibraryLostException($"The connection to {root} was lost. Nothing was changed.");
        if (names is null)
            return new(kind, root, scan.TitleFolders) { Problems = scan.Problems };
        var titles = scan.TitleFolders.Where(t => names.Contains(Path.GetFileName(t), LibraryFolder.Names)).ToList();
        var missing = names.Where(n => !titles.Exists(t => LibraryFolder.Names.Equals(Path.GetFileName(t), n))).ToList();
        return missing.Count == 0 ? new(kind, root, titles) : throw new ProcessingException($"There is no title folder with this name in {root}: {string.Join(", ", missing)}");
    }
}
