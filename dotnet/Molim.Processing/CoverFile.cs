using Molim.Core;
using Molim.Core.Lookup;

namespace Molim.Processing;

/// <param name="Exists">Something with the name is there, also when it is no usable picture.</param>
/// <param name="Image">Null when there is no picture that can be shown.</param>
/// <param name="Hash">Of the picture.</param>
internal sealed record CoverFileContent(bool Exists, byte[]? Image = null, string Hash = "");

internal enum CoverFileResult
{
    /// <summary>The picture is in the folder now.</summary>
    Saved,

    /// <summary>Somebody else's file is there, or the picture is no JPEG. The folder stays as it is.</summary>
    NotOurs,

    /// <summary>The folder cannot be written, or it is not the folder of a title.</summary>
    NotPossible,
}

/// <summary>
/// The file cover.jpg in the folder of a title. MoLiM replaces and deletes only one that it wrote itself and that nobody
/// changed since; the caller knows those by their hash.
/// </summary>
internal static class CoverFile
{
    public const string Name = "cover.jpg";

    private const string Temporary = ".molim-new";

    /// <summary>
    /// Held while a title's folder is changed, and here: a cover that arrives late must not meet a folder that is just being renamed.
    /// </summary>
    internal static readonly Lock Changing = new();

    /// <summary>The cover and the file that becomes it. They are no reason to say that a folder changed.</summary>
    public static bool IsCover(string name) =>
        LibraryFolder.Names.Equals(name, Name)
        || (name.StartsWith(Name + ".", StringComparison.OrdinalIgnoreCase) && name.EndsWith(Temporary, StringComparison.OrdinalIgnoreCase));

    public static bool Exists(string folder) => LibraryFolder.Exists(Path.Combine(folder, Name));

    public static CoverFileContent Read(string folder)
    {
        var path = Path.Combine(folder, Name);
        try
        {
            lock (Changing)
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                    return new(Directory.Exists(path));
                if (file.LinkTarget is not null || file.Length > Cover.LargestOwnFile)
                    return new(true);
                var image = File.ReadAllBytes(path);
                return Cover.IsShowable(image) ? new(true, image, ChangeLog.HashOf(image)) : new(true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(true);
        }
    }

    /// <summary>Puts the picture in the folder of a title: the whole of it, or nothing.</summary>
    /// <param name="root">The library folder that the title is in.</param>
    /// <param name="isOurs">Tells by its hash whether MoLiM wrote a file.</param>
    public static CoverFileResult Save(string root, string folder, byte[] image, Func<string, bool> isOurs)
    {
        if (!Cover.IsJpeg(image))
            return CoverFileResult.NotOurs;
        try
        {
            lock (Changing)
            {
                if (!IsTitle(root, folder))
                    return CoverFileResult.NotPossible;
                var path = Path.Combine(folder, Name);
                if (!LibraryFolder.Exists(path))
                {
                    Write(path, image, overwrite: false);
                    return CoverFileResult.Saved;
                }
                if (Read(folder) is not { Image: not null } now)
                    return CoverFileResult.NotOurs;
                if (now.Hash == ChangeLog.HashOf(image))
                    return isOurs(now.Hash) ? CoverFileResult.Saved : CoverFileResult.NotOurs;
                if (!isOurs(now.Hash))
                    return CoverFileResult.NotOurs;
                Write(path, image, overwrite: true);
                return CoverFileResult.Saved;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ProcessingException)
        {
            return CoverFileResult.NotPossible;
        }
    }

    /// <summary>The folder has a name and a text file from MoLiM, is inside the library, and is not reached through a link.</summary>
    private static bool IsTitle(string root, string folder)
    {
        root = LibraryFolder.Require(root);
        folder = LibraryFolder.Normalize(folder);
        if (!Roots.IsInside(folder, root) || LibraryFolder.IsRoot(folder) || LibraryFolder.Names.Equals(folder, root) || !LibraryPlanner.IsProcessed(Path.GetFileName(folder)))
            return false;
        LibraryFolder.RequireNoSystem(root, [Path.GetRelativePath(root, folder)]);
        for (var part = folder; part.Length > root.Length; part = Path.GetDirectoryName(part)!)
        {
            if (LibraryFolder.IsLink(new DirectoryInfo(part)))
                return false;
        }
        return new DirectoryInfo(folder).EnumerateFiles("*.txt").Any(f => IsTitleText(f.Name));
    }

    /// <summary>The text file of a title, and not that of a season.</summary>
    internal static bool IsTitleText(string name) =>
        name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
        && (name.StartsWith("Film data - ", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Series data - ", StringComparison.OrdinalIgnoreCase));

    private static void Write(string path, byte[] image, bool overwrite)
    {
        var temporary = $"{path}.{Path.GetRandomFileName()[..8]}{Temporary}";
        PlanApplier.Write(temporary, image);
        try
        {
            File.Move(temporary, path, overwrite);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
