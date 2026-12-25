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

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancel = default)
    {
        try
        {
            switch (Command.Parse(args))
            {
                case ProcessCommand command:
                    return await ProcessAsync(command, cancel).ConfigureAwait(false);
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
        catch (Exception e) when (e is ProcessingException or StoreException or ReportException or DirectoryNotFoundException)
        {
            errors.WriteLine($"ERROR: {e.Message}");
            return NothingDone;
        }
        catch (ChangeLogException e)
        {
            errors.WriteLine($"ERROR: {e.Message}");
            return NeedsALook;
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
        var results = PlanApplier.Apply(plan, log, result =>
        {
            output.WriteLine(result.Outcome switch
            {
                ApplyOutcome.Done => $"  done     {result.Plan.Name}",
                ApplyOutcome.Changed => $"  SKIPPED  {result.Plan.Name}: {result.Message}",
                _ => $"  FAILED   {result.Plan.Name}: {result.Message}",
            });
        }, _time, cancel);

        output.WriteLine();
        int Count(ApplyOutcome outcome) => results.Count(r => r.Outcome == outcome);
        output.WriteLine(todo == 0
            ? "There was nothing to change."
            : $"{Count(ApplyOutcome.Done)} done, {Count(ApplyOutcome.Changed)} skipped because they changed, {Count(ApplyOutcome.Failed)} failed.");
        if (results.Count < todo)
            output.WriteLine($"Stopped before the other {todo - results.Count}.");
        return results.Count < todo || results.Any(r => r.Outcome != ApplyOutcome.Done) || plan.Folders.Any(NeedsAttention) ? NeedsALook : Done;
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
