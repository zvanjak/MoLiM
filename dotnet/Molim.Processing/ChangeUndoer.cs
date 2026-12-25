namespace Molim.Processing;

/// <summary>What undoing a change will do. Making it changes nothing.</summary>
public sealed record UndoPlan
{
    public required RecordedChange Change { get; init; }

    /// <summary>The name of the folder now.</summary>
    public required string CurrentName { get; init; }

    /// <summary>What will be done, one step a line.</summary>
    public required IReadOnlyList<string> Steps { get; init; }

    /// <summary>What will stay, and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>The steps of the log to put back, the first one first.</summary>
    internal IReadOnlyList<LogStep> Order { get; init; } = [];

    /// <summary>Replaced files that stay, because somebody changed them.</summary>
    internal IReadOnlyList<LogStep> Kept { get; init; } = [];

    /// <summary>What the folder held when the plan was made.</summary>
    internal string Contents { get; init; } = "";
}

/// <summary>What undoing all changes of one run will do. Making it changes nothing.</summary>
/// <param name="Titles">Those that can be undone, the last one first.</param>
/// <param name="Problems">Those that cannot, and why.</param>
public sealed record UndoBatchPlan(string LogPath, IReadOnlyList<UndoPlan> Titles, IReadOnlyList<(RecordedChange Change, string Reason)> Problems);

/// <summary>
/// Puts back what a log says that was done with one title. Everything is checked before the first change. It overwrites
/// and merges nothing, and deletes only text files that are still as MoLiM wrote them, and its own folder when that is empty.
/// </summary>
public static class ChangeUndoer
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <exception cref="ProcessingException">It cannot be undone; the message says why.</exception>
    public static UndoPlan Prepare(RecordedChange change)
    {
        // The log again: the change may have been undone meanwhile, also from another window.
        change = ChangeHistory.ReadLog(change.LogPath).FirstOrDefault(c => c.Root == change.Root && c.OldName == change.OldName)
            ?? throw new ProcessingException("The change is no longer in its log.");
        if (change.IsUndone)
            throw new ProcessingException("This change was already undone.");
        return PrepareChecked(change);
    }

    /// <summary>The same for everything that one run did and that is not undone yet.</summary>
    /// <exception cref="ProcessingException">The log cannot be read, or everything in it is undone.</exception>
    public static UndoBatchPlan PrepareAll(string logPath, CancellationToken cancel = default)
    {
        var changes = ChangeHistory.ReadLog(logPath).Where(c => !c.IsUndone).Reverse().ToList();
        if (changes.Count == 0)
            throw new ProcessingException("These changes were already undone.");
        var (plans, problems) = (new List<UndoPlan>(), new List<(RecordedChange, string)>());
        foreach (var change in changes)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                plans.Add(PrepareChecked(change));
            }
            catch (ProcessingException e)
            {
                problems.Add((change, e.Message));
            }
        }
        return new(logPath, plans, problems);
    }

    private static UndoPlan PrepareChecked(RecordedChange change)
    {
        var root = LibraryFolder.Require(change.Root);
        try
        {
            return Prepare(change, root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The folder cannot be read, so nothing was changed: {e.Message}");
        }
    }

    private static UndoPlan Prepare(RecordedChange change, string root)
    {
        var rename = change.Steps.FirstOrDefault(s => s.Action == "rename");
        var moves = change.Steps.Where(s => s.Action == "move").Reverse().ToList();
        var create = change.Steps.FirstOrDefault(s => s.Action == "create");
        var name = rename is null ? change.OldName : change.NewName;
        var folder = Path.Combine(root, name);

        if (!Directory.Exists(folder))
            throw new ProcessingException($"The folder is gone or has another name now: {name}");
        if (LibraryFolder.IsLink(new DirectoryInfo(folder)))
            throw new ProcessingException($"The folder is now a link to another folder: {name}");
        if (rename is not null && LibraryFolder.Exists(rename.From))
            throw new ProcessingException($"The old name is taken. There is another folder or file '{change.OldName}'.");
        foreach (var file in moves.Select(m => Path.GetFileName(m.To)))
        {
            if (!File.Exists(Path.Combine(folder, file)))
                throw new ProcessingException($"A file is no longer in the folder: {file}");
            if (LibraryFolder.Exists(Path.Combine(root, file)))
                throw new ProcessingException($"There is another file '{file}' in the place where it was.");
        }
        if (FileInUse(folder) is { } used)
            throw new ProcessingException($"A file is in use: {used}. Close the program that has it open, and try again.");

        var (delete, notes) = (new List<LogStep>(), new List<string>());
        var (restore, kept) = (new List<LogStep>(), new List<LogStep>());
        foreach (var replace in change.Steps.Where(s => s.Action == "replace"))
        {
            var (file, old) = (Path.GetFileName(replace.Path), Path.GetFileName(replace.From));
            var backup = Path.Combine(ChangeLog.BackupFolder(change.LogPath), replace.Backup);
            string? why = !File.Exists(Path.Combine(folder, file)) ? $"{file} is gone, and the old one is not put back."
                : ChangeLog.HashOf(File.ReadAllBytes(Path.Combine(folder, file))) != replace.Sha256 ? $"{file} stays, because it was changed again after that."
                : file != old && LibraryFolder.Exists(Path.Combine(folder, old)) ? $"{file} stays, because there is another file {old}."
                : null;
            if (!File.Exists(backup) || ChangeLog.HashOf(File.ReadAllBytes(backup)) != replace.OldSha256)
                notes.Add($"{file} stays, because the copy of the old one is no longer in MoLiM's logs folder, or it is damaged.");
            else if (why is not null)
                notes.Add($"{why} The old one is in {backup}");
            else
            {
                restore.Add(replace);
                continue;
            }
            kept.Add(replace);
        }
        foreach (var write in change.Steps.Where(s => s.Action == "write"))
        {
            var file = Path.GetFileName(write.Path);
            if (!File.Exists(Path.Combine(folder, file)))
                notes.Add($"{file} is already gone.");
            else if (write.Sha256 is null)
                notes.Add($"{file} stays. The change is from before MoLiM recorded what it wrote, so it cannot know whether somebody changed the file. Delete it yourself before you analyze this title again.");
            else if (ChangeLog.HashOf(File.ReadAllBytes(Path.Combine(folder, file))) != write.Sha256)
                notes.Add($"{file} stays, because somebody changed it.");
            else
                delete.Add(write);
        }
        if (create is not null)
        {
            var goes = moves.Select(m => m.To).Concat(delete.Select(d => d.Path)).Select(p => Path.GetFileName(p)!).ToHashSet(LibraryFolder.Names);
            var stays = LibraryFolder.Entries(folder).Select(e => e.Name).Where(n => !goes.Contains(n)).ToList();
            if (stays.Count > 0)
            {
                notes.Add($"The folder '{change.OldName}' stays, because it still has something in it: {string.Join(", ", stays.Take(3))}{(stays.Count > 3 ? ", …" : "")}");
                create = null;
            }
        }

        if (rename is null && moves.Count == 0 && restore.Count == 0 && delete.Count == 0)
            throw new ProcessingException($"There is nothing left to undo. {string.Join(" ", notes)}");

        var steps = new List<string>();
        if (rename is not null)
            steps.Add($"Give the folder its old name: {change.OldName}");
        if (moves.Count > 0)
            steps.Add($"Move back out of the folder: {string.Join(", ", moves.AsEnumerable().Reverse().Select(m => Path.GetFileName(m.To)))}");
        if (restore.Count > 0)
            steps.Add($"Put back the old text as it was: {string.Join(", ", restore.Select(r => Path.GetFileName(r.From)))}");
        if (delete.Count > 0)
            steps.Add($"Delete what MoLiM wrote: {string.Join(", ", delete.Select(d => Path.GetFileName(d.Path)))}");
        if (create is not null)
            steps.Add($"Remove the folder that MoLiM made, which is empty then: {change.OldName}");

        return new UndoPlan
        {
            Change = change, CurrentName = name, Steps = steps, Notes = notes, Contents = LibraryFolder.ContentsOf(folder), Kept = kept,
            // What cannot be put back by a rename comes last.
            Order = [.. rename is null ? [] : new[] { rename }, .. moves, .. restore, .. delete, .. create is null ? [] : new[] { create }],
        };
    }

    /// <summary>Does what the plan says: all of it or, when a step fails, none. Each step is recorded in the log of the change.</summary>
    /// <exception cref="ProcessingException">It was not undone. The message says why, and whether something could not be put back.</exception>
    public static void Undo(UndoPlan shown, TimeProvider? time = null)
    {
        using var log = ChangeLog.Reopen(shown.Change.LogPath, time ?? TimeProvider.System);
        var plan = Prepare(shown.Change);
        RequireSame(plan, shown);
        Undo(plan, log);
    }

    /// <summary>
    /// Undoes all that the plan says, title by title. One that fails is as it was before, and does not stop the others.
    /// </summary>
    /// <param name="report">Receives each title at once, with what went wrong or null.</param>
    /// <param name="cancel">Stops between two titles, never inside one.</param>
    /// <returns>Every title that was tried.</returns>
    /// <exception cref="ProcessingException">Nothing was undone.</exception>
    public static IReadOnlyList<(UndoPlan Title, string? Problem)> UndoAll(
        UndoBatchPlan shown, Action<UndoPlan, string?>? report = null, TimeProvider? time = null, CancellationToken cancel = default)
    {
        using var log = ChangeLog.Reopen(shown.LogPath, time ?? TimeProvider.System);
        // Nobody else can write to the log now, so that one look at it is enough.
        var changes = ChangeHistory.ReadLog(shown.LogPath).Where(c => !c.IsUndone).ToDictionary(c => (c.Root, c.OldName));
        var results = new List<(UndoPlan, string?)>();
        foreach (var title in shown.Titles)
        {
            if (cancel.IsCancellationRequested)
                break;
            string? problem = null;
            try
            {
                var plan = PrepareChecked(changes.GetValueOrDefault((title.Change.Root, title.Change.OldName)) ?? throw new ProcessingException("This change was already undone."));
                RequireSame(plan, title);
                Undo(plan, log);
            }
            catch (ProcessingException e)
            {
                problem = e.Message;
            }
            results.Add((title, problem));
            report?.Invoke(title, problem);
        }
        return results;
    }

    private static void RequireSame(UndoPlan plan, UndoPlan shown)
    {
        if (plan.Contents != shown.Contents || !plan.Steps.SequenceEqual(shown.Steps) || !plan.Notes.SequenceEqual(shown.Notes))
            throw new ProcessingException("Something in the folder changed since this was shown, so nothing was undone. Look again.");
    }

    private static void Undo(UndoPlan plan, ChangeLog log)
    {
        var done = new Stack<Action>();
        try
        {
            foreach (var step in plan.Order)
                done.Push(PutBack(step, plan.Change.LogPath, log));
            foreach (var step in plan.Kept)
                log.TakeBack(step.Id, "keep", step.Path, () => { });
        }
        catch (Exception e) when (IsExpected(e))
        {
            var problems = new List<string>();
            foreach (var action in done)
            {
                try
                {
                    action();
                }
                catch (Exception problem) when (IsExpected(problem))
                {
                    problems.Add(problem.Message);
                }
            }
            throw new ProcessingException(problems.Count == 0
                ? $"It could not be undone, and everything is as it was before: {e.Message}"
                : $"It could not be undone: {e.Message} Also not everything could be put back, see the log {plan.Change.LogPath}: {string.Join(" ", problems)}");
        }
    }

    private static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or ChangeLogException;

    /// <returns>What does the step again, for when a later one fails.</returns>
    private static Action PutBack(LogStep step, string logPath, ChangeLog log)
    {
        switch (step.Action)
        {
            case "rename":
                var renamed = log.MoveBack(step.Id, "rename", step.To, step.From, () => PlanApplier.Rename(step.To, step.From));
                return () => log.Undo(renamed, () => PlanApplier.Rename(step.From, step.To));
            case "move":
                var moved = log.MoveBack(step.Id, "move", step.To, step.From, () => File.Move(step.To, step.From, overwrite: false));
                return () => log.Undo(moved, () => File.Move(step.From, step.To, overwrite: false));
            case "replace":
                var (now, since) = (File.ReadAllBytes(step.Path), File.GetLastWriteTimeUtc(step.Path));
                if (ChangeLog.HashOf(now) != step.Sha256)
                    throw new IOException($"The file was changed just now: {step.Path}");
                var old = File.ReadAllBytes(Path.Combine(ChangeLog.BackupFolder(logPath), step.Backup));
                if (ChangeLog.HashOf(old) != step.OldSha256)
                    throw new IOException($"The copy of the old file is damaged: {step.Backup}");
                var restored = log.MoveBack(step.Id, "restore", step.Path, step.From, () => PlanApplier.Replace(step.Path, step.From, old, step.Written));
                return () => log.Undo(restored, () => PlanApplier.Replace(step.From, step.Path, now, since));
            case "write":
                var content = File.ReadAllBytes(step.Path);
                if (ChangeLog.HashOf(content) != step.Sha256)
                    throw new IOException($"The file was changed just now: {step.Path}");
                var written = File.GetLastWriteTimeUtc(step.Path);
                var deleted = log.TakeBack(step.Id, "delete", step.Path, () => File.Delete(step.Path));
                return () => log.Undo(deleted, () =>
                {
                    PlanApplier.Write(step.Path, content);
                    File.SetLastWriteTimeUtc(step.Path, written);
                });
            default:
                // Not recursive: it fails when something is in it.
                var removed = log.TakeBack(step.Id, "remove", step.Path, () => Directory.Delete(step.Path, recursive: false));
                return () => log.Undo(removed, () => Directory.CreateDirectory(step.Path));
        }
    }

    /// <summary>A file that another program has open: Windows would not rename its folder.</summary>
    internal static string? FileInUse(string folder)
    {
        var files = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var path in Directory.EnumerateFiles(folder, "*", files))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            catch (IOException e) when (e.HResult is SharingViolation or LockViolation)
            {
                return Path.GetFileName(path);
            }
            catch (UnauthorizedAccessException)
            {
                // Not readable is not the same as in use.
            }
        }
        return null;
    }
}
