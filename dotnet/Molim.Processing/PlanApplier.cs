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

public sealed record AppliedUpdate(TitleUpdate Plan, ApplyOutcome Outcome, string? Message = null);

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

    /// <summary>The same for an update of titles.</summary>
    public static string LogName(UpdateKind kind, DateTimeOffset now) =>
        string.Create(CultureInfo.InvariantCulture, $"{kind.ToString().ToLowerInvariant()}-{now:yyyyMMdd-HHmmss-fff}.jsonl");

    /// <summary>Does what is ready in the plan. What is doubtful is left alone.</summary>
    /// <inheritdoc cref="Apply(ProcessingPlan, string, Action{AppliedFolder}?, TimeProvider?, CancellationToken)"/>
    public static IReadOnlyList<AppliedUpdate> Apply(
        UpdatePlan plan, string logPath, Action<AppliedUpdate>? report = null, TimeProvider? time = null, CancellationToken cancel = default)
    {
        plan.Check();
        var root = LibraryFolder.Require(plan.Root);
        LibraryFolder.RequireNoSystem(root, plan.Titles.Select(t => t.Folder));
        LibraryFolder.RequireOutside(logPath, root, "log", plan.Titles.Select(t => t.Folder));
        var results = new List<AppliedUpdate>();
        var todo = plan.Titles.Where(t => t.Status == UpdateStatus.Ready && t.ChangesSomething).ToList();
        if (todo.Count == 0)
            return results;

        using var log = new ChangeLog(logPath, time ?? TimeProvider.System) { Root = root };
        foreach (var title in todo)
        {
            if (cancel.IsCancellationRequested)
                break;
            AppliedUpdate result;
            lock (CoverFile.Changing)
                result = Apply(root, title, log);
            results.Add(result);
            report?.Invoke(result);
            RequireConnected(root, title.Name, result.Outcome);
        }
        return results;
    }

    /// <summary>When the drive went away, the other titles would only fail one by one.</summary>
    private static void RequireConnected(string root, string name, ApplyOutcome outcome)
    {
        if (outcome != ApplyOutcome.Done && !Directory.Exists(root))
            throw new LibraryLostException(
                $"The connection to {root} was lost, so MoLiM stopped at '{name}'. What was done before that is done. Connect the drive again. If this title is then in Undo, undo it there first: MoLiM finds out how far it came.");
    }

    private static AppliedUpdate Apply(string root, TitleUpdate title, ChangeLog log)
    {
        var path = Path.Combine(root, title.Folder);
        var newPath = title.NewName is { } newName ? Path.Combine(Path.GetDirectoryName(path)!, newName) : null;
        try
        {
            if (!Directory.Exists(path))
                return new(title, ApplyOutcome.Changed, "the folder is gone");
            for (var part = path; part.Length > root.Length; part = Path.GetDirectoryName(part)!)
            {
                if (LibraryFolder.IsLink(new DirectoryInfo(part)))
                    return new(title, ApplyOutcome.Changed, "it is now behind a link to another folder");
            }
            if (LibraryFolder.ContentsOf(path) != title.Contents)
                return new(title, ApplyOutcome.Changed, "its contents changed since the preview");
            if (newPath is not null && LibraryFolder.Exists(newPath))
                return new(title, ApplyOutcome.Changed, $"there is now a folder '{title.NewName}'");
            SaveAndRename(path, newPath, title.Files, log);
            return new(title, ApplyOutcome.Done);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(title, ApplyOutcome.Failed, UsedFile(path) is { } used ? $"a file is in use: {used}. Close the program that has it open, and try again" : e.Message);
        }
    }

    private static string? UsedFile(string folder)
    {
        try
        {
            return ChangeUndoer.FileInUse(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="logPath">A new file, outside the library, for the record of every change; see <see cref="ChangeLog"/>.</param>
    /// <param name="report">Receives each result at once, so that nothing is lost when the run is stopped.</param>
    /// <param name="cancel">Stops between two folders, never inside one.</param>
    /// <exception cref="ProcessingException">Nothing was changed.</exception>
    /// <exception cref="LibraryLostException">The drive went away in the middle of the run. What was done was reported.</exception>
    /// <exception cref="ChangeLogException">The log could not be written any more; the run was stopped.</exception>
    public static IReadOnlyList<AppliedFolder> Apply(
        ProcessingPlan plan, string logPath, Action<AppliedFolder>? report = null, TimeProvider? time = null, CancellationToken cancel = default)
    {
        plan.Check();
        var root = LibraryFolder.Require(plan.Root);
        LibraryFolder.RequireNoSystem(root, plan.Folders.Select(f => f.Name));
        LibraryFolder.RequireOutside(logPath, root, "log", plan.Folders.Select(f => f.Name));
        var results = new List<AppliedFolder>();
        if (!plan.Folders.Any(f => f.ChangesSomething))
            return results;

        using var log = new ChangeLog(logPath, time ?? TimeProvider.System) { Root = root };
        foreach (var folder in plan.Folders.Where(f => f.ChangesSomething))
        {
            if (cancel.IsCancellationRequested)
                break;
            AppliedFolder result;
            lock (CoverFile.Changing)
                result = Apply(root, folder, log);
            results.Add(result);
            report?.Invoke(result);
            RequireConnected(root, folder.Name, result.Outcome);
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
                SaveAndRename(path, Path.Combine(root, newName), [.. folder.DataFiles.Select(f => new FileChange(f.Name, f.Text, f.OldSha256 is null ? null : f.Name, f.OldSha256))], log);
            return new(folder, ApplyOutcome.Done);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(folder, ApplyOutcome.Failed, moved ? $"the files were moved into '{folder.Name}', but it was not renamed: {e.Message}"
                : UsedFile(path) is { } used ? $"a file is in use: {used}. Close the program that has it open, and try again" : e.Message);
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
        var created = log.Create(path, () =>
        {
            // It would make the library folder too, when that is gone.
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException($"The folder is gone: {root}");
            Directory.CreateDirectory(path);
        });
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
    /// Writes the data files and renames the folder. When a step fails, the files are again as they were: a new title
    /// without its new name is found and looked up again in the next run.
    /// </summary>
    private static void SaveAndRename(string path, string? newPath, IReadOnlyList<FileChange> files, ChangeLog log)
    {
        var undo = new Stack<Action>();
        try
        {
            foreach (var file in files)
            {
                var filePath = Path.Combine(path, file.Name);
                var content = TitleFiles.Encode(file.Text);
                if (file.Replaces is null)
                {
                    var id = log.WriteFile(filePath, content, () => Write(filePath, content));
                    undo.Push(() => log.Undo(id, () => File.Delete(filePath)));
                }
                else
                {
                    var oldPath = Path.Combine(path, file.Replaces);
                    var (old, time) = (File.ReadAllBytes(oldPath), File.GetLastWriteTimeUtc(oldPath));
                    if (ChangeLog.HashOf(old) != file.OldSha256)
                        throw new IOException($"The file changed since the preview: {file.Replaces}");
                    var id = log.Replace(oldPath, filePath, old, time, content, () => Replace(oldPath, filePath, content));
                    undo.Push(() => log.Undo(id, () => Replace(filePath, oldPath, old, time)));
                }
            }
            if (newPath is not null)
                log.Rename(path, newPath, () => Rename(path, newPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UndoAll(e, undo);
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

    /// <summary>
    /// Puts new content in the place of a file, also under another name. The file is never half written: at every moment
    /// the old one or the new one is there.
    /// </summary>
    /// <param name="time">When the content was written, for one that is put back.</param>
    internal static void Replace(string oldPath, string newPath, byte[] content, DateTime? time = null)
    {
        var temporary = $"{newPath}.{Path.GetRandomFileName()[..8]}.molim-new";
        Write(temporary, content);
        try
        {
            if (time is { } written)
                File.SetLastWriteTimeUtc(temporary, written);
            File.Move(temporary, newPath, overwrite: oldPath == newPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(temporary);
            throw;
        }
        if (oldPath == newPath)
            return;
        try
        {
            File.Delete(oldPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(newPath);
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
            catch (Exception e) when (e is IOException && attempt == 1 && !Directory.Exists(path) && Directory.Exists(newPath))
            {
                // The network lost only the answer.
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
