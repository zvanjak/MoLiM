using System.Globalization;
using Molim.Core;

namespace Molim.Processing;

public enum ApplyOutcome
{
    /// <summary>Everything planned for the folder was done.</summary>
    Done,

    /// <summary>The folder is not as it was when the plan was made. Nothing was done to it.</summary>
    Changed,

    /// <summary>A step failed. The message says what, and what was still done.</summary>
    Failed,
}

public sealed record AppliedFolder(PlannedFolder Plan, ApplyOutcome Outcome, string? Message = null);

/// <summary>
/// Does what a plan says. A folder that changed since the plan was made is left alone, and so is anything
/// that would overwrite a file or meet another folder. A failure in one folder does not stop the others.
/// </summary>
public static class PlanApplier
{
    // A virus scanner can hold a new file for a moment, and then its folder cannot be renamed.
    private const int RenameAttempts = 4;
    private static readonly TimeSpan RenamePause = TimeSpan.FromMilliseconds(150);

    /// <summary>A name for the log that no other run has.</summary>
    public static string LogName(LibraryKind kind, DateTimeOffset now) =>
        string.Create(CultureInfo.InvariantCulture, $"{(kind == LibraryKind.Movies ? "movies" : "series")}-{now:yyyyMMdd-HHmmss-fff}.jsonl");

    /// <param name="logPath">A new file, outside the library, for the record of every change; see <see cref="ChangeLog"/>.</param>
    /// <param name="report">Receives each result at once, so that nothing is lost when the run is stopped.</param>
    /// <param name="cancel">Stops between two folders, never inside one.</param>
    /// <exception cref="ProcessingException">Nothing was changed.</exception>
    /// <exception cref="ChangeLogException">The log could not be written any more; the run was stopped.</exception>
    public static IReadOnlyList<AppliedFolder> Apply(
        ProcessingPlan plan, string logPath, Action<AppliedFolder>? report = null, TimeProvider? time = null, CancellationToken cancel = default)
    {
        plan.Check();
        var root = LibraryFolder.Require(plan.Root);
        LibraryFolder.RequireOutside(logPath, root, "log");
        var results = new List<AppliedFolder>();
        if (!plan.Folders.Any(f => f.ChangesSomething))
            return results;

        using var log = new ChangeLog(logPath, time ?? TimeProvider.System);
        foreach (var folder in plan.Folders.Where(f => f.ChangesSomething))
        {
            if (cancel.IsCancellationRequested)
                break;
            var result = Apply(root, folder, log);
            results.Add(result);
            report?.Invoke(result);
        }
        return results;
    }

    private static AppliedFolder Apply(string root, PlannedFolder folder, ChangeLog log)
    {
        var path = Path.Combine(root, folder.Name);
        var moved = false;
        try
        {
            if (WhatChanged(root, folder) is { } change)
                return new(folder, ApplyOutcome.Changed, change);
            if (folder.LooseFiles.Count > 0)
            {
                MoveIntoFolder(root, folder, log);
                moved = true;
            }
            if (folder.NewName is { } newName)
                SaveAndRename(path, Path.Combine(root, newName), folder.DataFiles, log);
            return new(folder, ApplyOutcome.Done);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(folder, ApplyOutcome.Failed, moved ? $"the files were moved into '{folder.Name}', but it was not renamed: {e.Message}" : e.Message);
        }
    }

    /// <summary>Why the folder no longer fits the plan, or null.</summary>
    private static string? WhatChanged(string root, PlannedFolder folder)
    {
        var path = Path.Combine(root, folder.Name);
        if (folder.NewName is { } newName && LibraryFolder.Exists(Path.Combine(root, newName)))
            return $"there is now a folder '{newName}'";
        if (folder.LooseFiles.Count > 0)
        {
            if (LibraryFolder.Exists(path))
                return "there is now a folder or file with this name";
            if (folder.LooseFiles.FirstOrDefault(f => !File.Exists(Path.Combine(root, f))) is { } gone)
                return $"the file '{gone}' is gone";
            return LibraryFolder.ContentsOf(root, folder.LooseFiles) == folder.Contents ? null : "the files changed since the preview";
        }
        if (!Directory.Exists(path))
            return "the folder is gone";
        return !LibraryFolder.IsLink(new DirectoryInfo(path)) && LibraryFolder.ContentsOf(path) == folder.Contents
            ? null : "its contents changed since the preview";
    }

    /// <summary>Moves loose files into a new folder: all of them or, when one fails, none.</summary>
    private static void MoveIntoFolder(string root, PlannedFolder folder, ChangeLog log)
    {
        var path = Path.Combine(root, folder.Name);
        var created = log.Create(path, () => Directory.CreateDirectory(path));
        var moved = new Stack<(int Id, string From, string To)>();
        try
        {
            foreach (var file in folder.LooseFiles)
            {
                var (from, to) = (Path.Combine(root, file), Path.Combine(path, file));
                moved.Push((log.Move(from, to, () => File.Move(from, to, overwrite: false)), from, to));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UndoAll(e, [
                .. moved.Select(m => (Action)(() => log.Undo(m.Id, () => File.Move(m.To, m.From, overwrite: false)))),
                () => log.Undo(created, () => Directory.Delete(path, recursive: false)),
            ]);
            throw;
        }
    }

    /// <summary>
    /// Writes the data files and renames the folder. When the rename fails, the new files are removed again:
    /// without its new name, the folder is found and looked up again in the next run.
    /// </summary>
    private static void SaveAndRename(string path, string newPath, IReadOnlyList<DataFile> files, ChangeLog log)
    {
        var written = new Stack<(int Id, string Path)>();
        try
        {
            foreach (var file in files)
            {
                var filePath = Path.Combine(path, file.Name);
                var content = TitleFiles.Encode(file.Text);
                written.Push((log.WriteFile(filePath, content, () => Write(filePath, content)), filePath));
            }
            log.Rename(path, newPath, () => Rename(path, newPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UndoAll(e, written.Select(w => (Action)(() => log.Undo(w.Id, () => File.Delete(w.Path)))));
            throw;
        }
    }

    /// <summary>Writes a new file: the whole of it or, when that fails, none.</summary>
    internal static void Write(string path, byte[] content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        try
        {
            stream.Write(content);
            stream.Flush();
        }
        catch (IOException)
        {
            // From the disk being full, for example. The file is new, so nothing is lost.
            stream.Dispose();
            File.Delete(path);
            throw;
        }
    }

    internal static void Rename(string path, string newPath)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // Never merges or overwrites: it fails when the new name is taken.
                Directory.Move(path, newPath);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                && attempt < RenameAttempts && Directory.Exists(path) && !LibraryFolder.Exists(newPath))
            {
                Thread.Sleep(RenamePause);
            }
        }
    }

    private static void UndoAll(Exception reason, IEnumerable<Action> steps)
    {
        var problems = new List<string>();
        foreach (var step in steps)
        {
            try
            {
                step();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems.Add(e.Message);
            }
        }
        if (problems.Count > 0)
            throw new IOException($"{reason.Message} Also not everything could be put back, see the log: {string.Join(" ", problems)}", reason);
    }
}
