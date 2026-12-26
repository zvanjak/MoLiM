using Molim.Core;

namespace Molim.Processing;

public enum ItemState
{
    /// <summary>MoLiM gave the folder its name.</summary>
    Titled,

    /// <summary>A folder or loose video that still needs its title.</summary>
    Untitled,

    /// <summary>A folder that holds titles, such as one for a director. It is no title itself.</summary>
    Group,

    /// <summary>Something is in the way; <see cref="LibraryItem.Message"/> says what.</summary>
    Blocked,
}

/// <summary>A title in a library folder, or something else that is directly in it. Null means unknown.</summary>
public sealed record LibraryItem
{
    /// <summary>The name of the folder, or for loose files the one that they would get.</summary>
    public required string Name { get; init; }

    public required ItemState State { get; init; }

    /// <summary>A video at the top of the library, with the files that share its name; empty for a folder.</summary>
    public IReadOnlyList<string> LooseFiles { get; init; } = [];

    /// <summary>From the name that MoLiM gave; otherwise the name itself.</summary>
    public required string Title { get; init; }

    public int? Year { get; init; }
    public double? Rating { get; init; }
    public string Genres { get; init; } = "";

    /// <summary>For an untitled one this is a guess.</summary>
    public bool IsSeries { get; init; }

    public string? Message { get; init; }
}

/// <summary>Lists what is in a library folder. It only reads names, and no file.</summary>
public static class LibraryContents
{
    /// <summary>True for the root of a drive or of a network share. Does not touch the disk.</summary>
    public static bool IsRoot(string folder) => LibraryFolder.IsRoot(folder);

    /// <summary>True for the root of the drive where Windows is, where nothing may be changed. Does not touch the disk.</summary>
    public static bool IsWindowsDrive(string folder) => Roots.IsWindowsDrive(folder);

    /// <summary>A loose video whose name cannot be the name of a folder.</summary>
    public static bool IsNameless(LibraryItem item) => item.LooseFiles.Count > 0 && WindowsNames.TrimEnd(WindowsNames.Split(item.LooseFiles[0]).Stem).Length == 0;

    /// <exception cref="ProcessingException">The folder does not exist or cannot be read.</exception>
    public static IReadOnlyList<LibraryItem> Read(string folder, CancellationToken cancel = default)
    {
        var root = LibraryFolder.Normalize(folder);
        try
        {
            if (!Directory.Exists(root))
                throw new ProcessingException($"The folder does not exist, or its drive is not connected: {root}");
            var entries = LibraryFolder.Entries(root).ToList();
            var taken = entries.Select(e => e.Name).ToHashSet(LibraryFolder.Names);
            if (LibraryFolder.IsRoot(root))
                entries.RemoveAll(Roots.IsSystem);
            var items = new List<LibraryItem>();
            // Hidden folders are the recycle bin and the like.
            foreach (var entry in entries.OfType<DirectoryInfo>().Where(d => !d.Attributes.HasFlag(FileAttributes.Hidden)))
            {
                cancel.ThrowIfCancellationRequested();
                items.Add(LibraryPlanner.IsProcessed(entry.Name) ? Titled(entry.Name) : Untitled(entry));
            }
            foreach (var loose in LibraryPlanner.LooseVideos(entries, taken))
            {
                items.Add(new LibraryItem
                {
                    Name = loose.Name, Title = loose.Name, State = loose.Status == PlanStatus.Blocked ? ItemState.Blocked : ItemState.Untitled,
                    LooseFiles = loose.Status == PlanStatus.Blocked ? [loose.Name] : loose.LooseFiles, Message = loose.Message, IsSeries = FolderNames.HasSeason(loose.Name),
                });
            }
            return items;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The folder cannot be read: {e.Message}");
        }
    }

    internal static LibraryItem Titled(string name)
    {
        var (saved, year) = FolderNames.ParseSaved(name);
        var title = saved.Trim();
        double? rating = null;
        try
        {
            rating = FolderNames.SavedRating(name);
        }
        catch (FormatException)
        {
            // Somebody changed the name by hand.
        }
        return new LibraryItem
        {
            Name = name, State = ItemState.Titled, Title = title.Length > 0 ? title : name, Year = PythonText.DigitsOnly(year.Split(',')[0], 4), Rating = rating,
            Genres = FolderNames.SavedGenres(name), IsSeries = FolderNames.IsSeries(name),
        };
    }

    private static LibraryItem Untitled(DirectoryInfo folder)
    {
        var item = new LibraryItem { Name = folder.Name, Title = folder.Name, State = ItemState.Untitled, IsSeries = FolderNames.HasSeason(folder.Name) };
        if (LibraryFolder.IsLink(folder))
            return item with { State = ItemState.Blocked, Message = "a link to another folder is not processed" };
        try
        {
            var inside = LibraryFolder.Entries(folder.FullName).ToList();
            if (inside.Any(e => e is DirectoryInfo && LibraryPlanner.IsProcessed(e.Name)))
                return item with { State = ItemState.Group };
            return item with { IsSeries = item.IsSeries || inside.Any(e => FolderNames.HasSeason(e.Name)) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return item with { State = ItemState.Blocked, Message = $"cannot be read: {e.Message}" };
        }
    }
}
