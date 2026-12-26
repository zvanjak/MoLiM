using System.Globalization;
using Molim.Core.Lookup;
using Molim.Processing;
using Molim.Reports;
using Molim.Store;

namespace Molim.Cli;

/// <summary>Runs a command and returns its exit code. Results go to one writer, problems and progress to the other.</summary>
/// <param name="logFolder">Where the record of an apply goes when no file is given.</param>
internal sealed class Application(TextWriter output, TextWriter errors, Lookups lookups, string logFolder, TimeProvider? time = null)
{
    public const int Done = 0;
    public const int NeedsALook = 1;
    public const int NothingDone = 2;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The pause between two lookups of an update; null for the usual one.</summary>
    internal TimeSpan? Pace { get; init; }

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancel = default)
    {
        try
        {
            switch (Command.Parse(args))
            {
                case ProcessCommand command:
                    return await ProcessAsync(command, cancel).ConfigureAwait(false);
                case UpdateCommand command:
                    return await UpdateAsync(command, cancel).ConfigureAwait(false);
                case ImportCommand command:
                    return Import(command);
                case ReportCommand command:
                    return ReportRunner.Run(command, output, errors, cancel) ? Done : NeedsALook;
                default:
                    output.WriteLine(Command.Help);
                    return Done;
            }
        }
        catch (UsageException e)
        {
            errors.WriteLine($"ERROR: {e.Message}");
            errors.WriteLine("molim --help shows the commands.");
            return NothingDone;
        }
        catch (MissingKeysException e)
        {
            errors.WriteLine($"ERROR: {e.Message} Set them as environment variables, or in a file named .env in the current folder.");
            return NothingDone;
        }
        catch (Exception e) when (e is ChangeLogException or LibraryLostException)
        {
            errors.WriteLine($"ERROR: {e.Message}");
            return NeedsALook;
        }
        catch (Exception e) when (e is ProcessingException or StoreException or ReportException or DirectoryNotFoundException)
        {
            errors.WriteLine($"ERROR: {e.Message}");
            return NothingDone;
        }
        catch (OperationCanceledException)
        {
            errors.WriteLine("Stopped. Nothing in the library was changed.");
            return NothingDone;
        }
        catch (Exception e)
        {
            // The type and the message only, and never a key.
            errors.WriteLine(lookups.Redact($"ERROR: unexpected {e.GetType().Name}: {e.Message}"));
            return NeedsALook;
        }
    }

    // ----------------------------------------------------------------------- //
    // Movies and series
    // ----------------------------------------------------------------------- //

    private async Task<int> ProcessAsync(ProcessCommand command, CancellationToken cancel)
    {
        RequirePlanForRoot(command.Folder, command.Apply, command.PlanFile);
        ProcessingPlan plan;
        if (command is { Apply: true, PlanFile: { } saved })
        {
            plan = ProcessingPlan.Load(saved);
            if (plan.Kind != command.Kind || !SamePath(plan.Root, command.Folder))
                throw new ProcessingException($"The plan is for {Name(plan.Kind)} in {plan.Root}, not for {Name(command.Kind)} in {command.Folder}.");
        }
        else
        {
            // Said now and not after all the lookups.
            var root = LibraryFolder.Require(command.Folder);
            RequireNew(command.PlanFile, root, "plan");
            RequireNew(command.LogFile, root, "log");
            plan = await new LibraryPlanner(lookups.Create(errors.WriteLine), _time)
                .PlanAsync(command.Kind, command.Folder, name => errors.WriteLine($"Looking up: {name}"), cancel).ConfigureAwait(false);
        }

        Show(plan);
        if (command.Apply)
            return Apply(plan, command, cancel);

        if (command.PlanFile is not null)
            plan.Save(command.PlanFile);
        output.WriteLine($"PREVIEW ONLY - nothing was changed. {Counts(plan)}");
        if (command.PlanFile is not null)
            output.WriteLine($"The plan is saved. To do exactly this, run the same command with --apply: it reads {command.PlanFile}");
        else if (plan.Folders.Any(f => f.ChangesSomething))
            output.WriteLine("Run the same command with --apply to do it. To apply exactly this preview, save it first with --plan FILE.");
        return plan.Folders.Any(NeedsAttention) ? NeedsALook : Done;
    }

    /// <summary>A whole drive is a lot to change without having seen it.</summary>
    private static void RequirePlanForRoot(string folder, bool apply, string? plan)
    {
        if (apply && plan is null && LibraryFolder.IsRoot(LibraryFolder.Normalize(folder)))
            throw new ProcessingException($"{folder} is a whole drive or network share. First save a preview with --plan FILE and look at it, and then run the same command with --apply.");
    }

    private static void RequireNew(string? file, string root, string what)
    {
        if (file is null)
            return;
        LibraryFolder.RequireOutside(file, root, what);
        if (LibraryFolder.Exists(file))
            throw new ProcessingException($"The {what} cannot be saved over an existing file: {file}");
    }

    private int Apply(ProcessingPlan plan, ProcessCommand command, CancellationToken cancel)
    {
        var log = Path.GetFullPath(command.LogFile ?? Path.Combine(logFolder, PlanApplier.LogName(command.Kind, _time.GetLocalNow())));
        var todo = plan.Folders.Count(f => f.ChangesSomething);
        if (todo > 0)
        {
            output.WriteLine("APPLYING");
            output.WriteLine($"Every change is recorded in {log}");
        }
        var results = PlanApplier.Apply(plan, log, result => Say(result.Outcome, result.Plan.Name, result.Message), _time, cancel);
        return Finish([.. results.Select(r => r.Outcome)], todo, plan.Folders.Any(NeedsAttention));
    }

    private void Show(ProcessingPlan plan)
    {
        output.WriteLine($"{(plan.Kind == LibraryKind.Movies ? "Movies" : "Series")} in {plan.Root}");
        output.WriteLine($"{plan.Folders.Count} to process, {plan.AlreadyProcessed} already processed");
        output.WriteLine();
        foreach (var folder in plan.Folders)
        {
            foreach (var file in folder.LooseFiles)
                output.WriteLine($"  MOVE:     {file} -> {folder.Name}{Path.DirectorySeparatorChar}");
            if (folder.NewName is not null)
            {
                output.WriteLine($"  FROM:     {folder.Name}");
                output.WriteLine($"  TO:       {folder.NewName}");
                if (folder.Message is not null)
                    output.WriteLine($"  NOTE:     {folder.Message}");
            }
            else if (folder.Status != PlanStatus.MoveOnly)
            {
                output.WriteLine($"  NO CHANGE: {folder.Name}: {folder.Message}");
            }
            output.WriteLine();
        }
    }

    private static string Counts(ProcessingPlan plan) =>
        $"{plan.Folders.Count(f => f.NewName is not null)} folder(s) would be renamed, {plan.Folders.Sum(f => f.LooseFiles.Count)} loose file(s) moved, "
        + $"{plan.Folders.Count(NeedsAttention)} need a look.";

    private static bool NeedsAttention(PlannedFolder folder) => folder.Status is PlanStatus.NotFound or PlanStatus.Blocked;

    private static string Name(LibraryKind kind) => kind == LibraryKind.Movies ? "movies" : "series";

    private static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // ----------------------------------------------------------------------- //
    // Prefixes, ids and refresh
    // ----------------------------------------------------------------------- //

    private async Task<int> UpdateAsync(UpdateCommand command, CancellationToken cancel)
    {
        RequirePlanForRoot(command.Folder, command.Apply, command.PlanFile);
        UpdatePlan plan;
        if (command is { Apply: true, PlanFile: { } saved })
        {
            plan = UpdatePlan.Load(saved);
            if (plan.Kind != command.Kind || !SamePath(plan.Root, command.Folder))
                throw new ProcessingException($"The plan is for {Name(plan.Kind)} in {plan.Root}, not for {Name(command.Kind)} in {command.Folder}.");
        }
        else
        {
            var request = UpdateScope.In(command.Kind, command.Folder, command.Titles, cancel) with { OlderThanMonths = command.OlderThanMonths };
            RequireNew(command.PlanFile, request.Root, "plan");
            RequireNew(command.LogFile, request.Root, "log");
            var planner = new UpdatePlanner(failed => lookups.Create(errors.WriteLine, failed), _time) { Pace = Pace ?? UpdatePlanner.UsualPace };
            plan = await planner.PlanAsync(request, p => errors.WriteLine($"Looking up {p.Done + 1} of {p.Total}: {p.Name}"), cancel).ConfigureAwait(false);
            // Whoever stops an apply does not want the first half of it.
            if (command.Apply)
                cancel.ThrowIfCancellationRequested();
            if (command.KeepNames)
                plan = plan with { Titles = [.. plan.Titles.Select(t => t.KeepName())] };
        }

        Show(plan);
        var ready = plan.Titles.Count(IsReady);
        var needsALook = plan.Stopped is not null || plan.Titles.Any(t => !IsReady(t));
        if (command.Apply)
        {
            var log = Path.GetFullPath(command.LogFile ?? Path.Combine(logFolder, PlanApplier.LogName(command.Kind, _time.GetLocalNow())));
            if (ready > 0)
            {
                output.WriteLine("APPLYING");
                output.WriteLine($"Every change is recorded in {log}");
            }
            var results = PlanApplier.Apply(plan, log, result => Say(result.Outcome, result.Plan.Folder, result.Message), _time, cancel);
            return Finish([.. results.Select(r => r.Outcome)], ready, needsALook);
        }

        if (command.PlanFile is not null)
            plan.Save(command.PlanFile);
        output.WriteLine($"PREVIEW ONLY - nothing was changed. {ready} title(s) would be changed, {plan.Titles.Count(t => t.Status == UpdateStatus.Doubtful)} may be another title, "
            + $"{plan.Titles.Count(t => t.Status == UpdateStatus.Skipped)} skipped, {plan.UpToDate} need nothing.");
        if (command.PlanFile is not null)
            output.WriteLine($"The plan is saved. To do exactly this: molim {Name(command.Kind)} FOLDER --apply --plan {command.PlanFile}");
        else if (ready > 0)
            output.WriteLine("Run the same command with --apply to do it. To apply exactly this preview, save it first with --plan FILE.");
        return needsALook ? NeedsALook : Done;
    }

    private static bool IsReady(TitleUpdate title) => title.Status == UpdateStatus.Ready && title.ChangesSomething;

    private void Show(UpdatePlan plan)
    {
        output.WriteLine($"{Name(plan.Kind)} in {plan.Root}");
        output.WriteLine();
        foreach (var title in plan.Titles)
        {
            output.WriteLine(title.Status switch
            {
                UpdateStatus.Skipped => $"  NO CHANGE: {title.Folder}: {title.Message}",
                UpdateStatus.Doubtful => $"  LOOK AT:  {title.Folder}",
                _ => $"  TITLE:    {title.Folder}",
            });
            if (title.Status != UpdateStatus.Skipped)
            {
                if (title.NewName is not null)
                    output.WriteLine($"  TO:       {title.NewName}");
                if (title.FoundTitle is not null)
                    output.WriteLine($"  FOUND:    {title.FoundTitle} ({title.FoundYear?.ToString(CultureInfo.InvariantCulture) ?? "no year"}) {title.ImdbId}{(title.Doubt is null ? "" : $" - {title.Doubt}")}");
                if (plan.Kind != UpdateKind.Prefixes)
                    output.WriteLine($"  RATING:   {Change(title.OldRating, title.NewRating, "0.0")}, votes {Change(title.OldVotes, title.NewVotes, "#,0")}");
                if (title.Files.Count > 0)
                    output.WriteLine($"  WRITE:    {string.Join(", ", title.Files.Select(f => f.Name))}");
                if (title.Message is not null)
                    output.WriteLine($"  NOTE:     {title.Message}");
            }
            output.WriteLine();
        }
        if (plan.Stopped is not null)
        {
            output.WriteLine($"STOPPED: {plan.Stopped} {plan.NotLookedUp} title(s) were not looked up. Run it again later to go on.");
            output.WriteLine();
        }

        static string Change<T>(T? before, T? after, string format) where T : struct, IFormattable
        {
            string Text(T? value) => value?.ToString(format, CultureInfo.InvariantCulture) ?? "unknown";
            return Nullable.Equals(before, after) ? Text(after) : $"{Text(before)} -> {Text(after)}";
        }
    }

    private static string Name(UpdateKind kind) => kind switch
    {
        UpdateKind.Prefixes => "fix-prefixes",
        UpdateKind.Ids => "find-ids",
        _ => "refresh",
    };

    private void Say(ApplyOutcome outcome, string name, string? message) => output.WriteLine(outcome switch
    {
        ApplyOutcome.Done => $"  done     {name}",
        ApplyOutcome.Changed => $"  SKIPPED  {name}: {message}",
        _ => $"  FAILED   {name}: {message}",
    });

    private int Finish(IReadOnlyList<ApplyOutcome> results, int todo, bool needsALook)
    {
        output.WriteLine();
        int Count(ApplyOutcome outcome) => results.Count(r => r == outcome);
        output.WriteLine(todo == 0
            ? "There was nothing to change."
            : $"{Count(ApplyOutcome.Done)} done, {Count(ApplyOutcome.Changed)} skipped because they changed, {Count(ApplyOutcome.Failed)} failed.");
        if (results.Count < todo)
            output.WriteLine($"Stopped before the other {todo - results.Count}.");
        return results.Count < todo || results.Any(r => r != ApplyOutcome.Done) || needsALook ? NeedsALook : Done;
    }

    // ----------------------------------------------------------------------- //
    // Import
    // ----------------------------------------------------------------------- //

    private int Import(ImportCommand command)
    {
        // A full path is always a file, never one of SQLite's special names.
        var database = Path.GetFullPath(command.Database);
        foreach (var folder in command.Folders)
        {
            if (!Directory.Exists(folder))
                throw new DirectoryNotFoundException($"The folder does not exist: {folder}");
            LibraryFolder.RequireOutside(database, Path.GetFullPath(folder), "database");
        }

        using var store = new LibraryStore(database, _time);
        var report = LibraryImport.Run(store, command.Folders, errors.WriteLine);

        output.WriteLine($"{report.Files} data files read into {database}");
        foreach (var (label, counts) in new[] { ("Movies", report.Movies), ("Series", report.Series) })
        {
            int Count(SaveOutcome outcome) => counts.GetValueOrDefault(outcome);
            output.WriteLine($"{label}: {Count(SaveOutcome.Added)} added, {Count(SaveOutcome.Updated)} updated, "
                + $"{Count(SaveOutcome.Unchanged)} unchanged, {Count(SaveOutcome.Kept)} kept (database has better data)");
        }
        if (report.RemovedLocations > 0)
            output.WriteLine($"{report.RemovedLocations} old locations removed from the database");
        List("files without an IMDb id, matched by name and year:", report.WithoutId);
        List("links to other folders, not read:", report.SkippedLinks);
        List("problems, not imported:", [.. report.Errors.Select(e => $"{e.Path}: {e.Reason}")]);
        return report.Errors.Count > 0 ? NeedsALook : Done;
    }

    private void List(string heading, List<string> lines)
    {
        if (lines.Count == 0)
            return;
        output.WriteLine();
        output.WriteLine($"{lines.Count} {heading}");
        foreach (var line in lines)
            output.WriteLine($"  {line}");
    }
}
