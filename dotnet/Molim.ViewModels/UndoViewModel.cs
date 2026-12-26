using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Processing;

namespace Molim.ViewModels;

/// <summary>A change in the list of recent ones, or all changes of one run.</summary>
/// <param name="Change">For a run its last one.</param>
/// <param name="Run">All changes of the run; null for one change.</param>
public sealed record ChangeRow(RecordedChange Change, IReadOnlyList<RecordedChange>? Run = null)
{
    /// <summary>The rows for the changes: before those of a run with several titles there is one for all of them.</summary>
    internal static IReadOnlyList<ChangeRow> Of(IEnumerable<RecordedChange> changes) =>
        [.. changes.GroupBy(c => c.LogPath).SelectMany(run => run.ToList() is { Count: > 1 } all ? all.Select(c => new ChangeRow(c)).Prepend(new(all[0], all)) : run.Select(c => new ChangeRow(c)))];

    public string Title => Run is null ? Change.Title : $"All {UpdateViewModel.Titles(Run.Count)}";

    /// <summary>What was done; the name of the log starts with it.</summary>
    public string What => Path.GetFileName(Change.LogPath).Split('-')[0] switch
    {
        "movies" or "series" => "Analyzed",
        "prefixes" => "Prefix fixed",
        "ids" => "IMDb id found",
        "refresh" => "Data refreshed",
        _ => "",
    };

    public bool IsUndone => Run?.All(c => c.IsUndone) ?? Change.IsUndone;
    public string Time => Change.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string Folder => Change.Root;
    public string Status => IsUndone ? "Undone" : "";

    public override string ToString() => string.Join(", ", new[] { Title, What, Time, Status }.Where(t => t.Length > 0));
}

/// <summary>Shows exactly what undoing a change will do, and does that when the user says so.</summary>
public sealed partial class UndoViewModel : ObservableObject
{
    private readonly TimeProvider _time;
    private readonly Func<string, bool>? _isOurCover;
    private UndoPlan? _plan;
    private UndoBatchPlan? _run;

    public UndoViewModel(IReadOnlyList<ChangeRow> changes, ChangeRow selected, TimeProvider? time = null, Func<string, bool>? isOurCover = null)
    {
        (Changes, _time, _isOurCover) = (changes, time ?? TimeProvider.System, isOurCover);
        Selected = selected;
    }

    /// <summary>The dialog should close.</summary>
    public event EventHandler? Closed;

    /// <summary>The newest first.</summary>
    public IReadOnlyList<ChangeRow> Changes { get; }

    /// <summary>The look at the disk that runs now, for tests and the screenshots.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    public partial ChangeRow? Selected { get; set; }

    [ObservableProperty]
    public partial string? CurrentName { get; private set; }

    [ObservableProperty]
    public partial string? OldName { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> Steps { get; private set; } = [];

    /// <summary>What will stay, and why.</summary>
    [ObservableProperty]
    public partial string? Notes { get; private set; }

    /// <summary>Why it cannot be undone.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>There is something to say OK to.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool CanUndo { get; private set; }

    [ObservableProperty]
    public partial bool IsLooking { get; private set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(CloseCommand))]
    public partial bool IsApplying { get; private set; }

    /// <summary>What was undone, or null.</summary>
    public UndoPlan? Undone { get; private set; }

    /// <summary>What was tried, for all changes of a run, or null.</summary>
    public IReadOnlyList<(UndoPlan Title, string? Problem)>? UndoneRun { get; private set; }

    /// <summary>"Undo this change"</summary>
    [ObservableProperty]
    public partial string ApplyText { get; private set; } = OneText;

    private const string OneText = "_Undo this change";

    [ObservableProperty]
    public partial string? Progress { get; private set; }

    partial void OnSelectedChanged(ChangeRow? value) => Pending = LookAsync(value);

    // A look opens the files to see whether they are in use, so two at the same time would find each other.
    private readonly Lock _onDisk = new();

    private Task<T> OnDiskAsync<T>(Func<T> work) => Task.Run(() =>
    {
        lock (_onDisk)
            return work();
    });

    private async Task LookAsync(ChangeRow? row)
    {
        Clear();
        Problem = null;
        if (row is null)
            return;
        IsLooking = true;
        UndoPlan? plan = null;
        UndoBatchPlan? run = null;
        string? problem = null;
        try
        {
            if (row.Run is null)
                plan = await OnDiskAsync(() => ChangeUndoer.Prepare(row.Change, _isOurCover));
            else
                run = await OnDiskAsync(() => ChangeUndoer.PrepareAll(row.Change.LogPath, _isOurCover));
        }
        catch (ProcessingException e)
        {
            problem = e.Message;
        }
        if (Selected != row)
            return; // Another one was selected meanwhile.
        IsLooking = false;
        Problem = problem;
        if (run is not null)
            Show(run);
        if (plan is null)
            return;
        _plan = plan;
        (CurrentName, OldName, Steps) = (plan.CurrentName, plan.Change.OldName, plan.Steps);
        Notes = plan.Notes.Count > 0 ? string.Join("\n", plan.Notes) : null;
        CanUndo = true;
    }

    private void Show(UndoBatchPlan run)
    {
        const int shown = 12;
        var notes = run.Problems.Select(p => $"{p.Change.Title} stays: {p.Reason}").Concat(run.Titles.SelectMany(t => t.Notes.Select(n => $"{t.Change.Title}: {n}"))).ToList();
        if (run.Titles.Count == 0)
        {
            Problem = ProblemText.Of(notes);
            return;
        }
        _run = run;
        Steps =
        [
            $"Put back {UpdateViewModel.Titles(run.Titles.Count)}, each with its old name and its old text files:",
            .. run.Titles.Take(shown).Select(t => t.Change.OldName),
            .. run.Titles.Count > shown ? [string.Create(CultureInfo.CurrentCulture, $"and {run.Titles.Count - shown:N0} more")] : Array.Empty<string>(),
        ];
        Notes = ProblemText.Of(notes);
        ApplyText = $"_Undo {UpdateViewModel.Titles(run.Titles.Count)}";
        CanUndo = true;
    }

    private void Clear()
    {
        (_run, ApplyText) = (null, OneText);
        (_plan, CurrentName, OldName, Notes, CanUndo) = (null, null, null, null, false);
        Steps = [];
    }

    /// <summary>After the reason for a problem is gone.</summary>
    [RelayCommand]
    private Task LookAgainAsync() => Pending = LookAsync(Selected);

    private bool CanApply => CanUndo && !IsApplying;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var (plan, run) = (_plan, _run);
        IsApplying = true;
        Problem = null;
        try
        {
            if (run is not null)
            {
                var progress = new Progress<int>(n => Progress = string.Create(CultureInfo.CurrentCulture, $"{n:N0} of {run.Titles.Count:N0} put back"));
                var tried = 0;
                UndoneRun = await OnDiskAsync(() => ChangeUndoer.UndoAll(run, (_, _) => ((IProgress<int>)progress).Report(++tried), _time));
            }
            else
            {
                await OnDiskAsync(() =>
                {
                    ChangeUndoer.Undo(plan!, _time);
                    return true;
                });
                Undone = plan;
            }
        }
        catch (ProcessingException e)
        {
            // What is shown may no longer fit.
            Clear();
            Problem = e.Message;
        }
        finally
        {
            IsApplying = false;
        }
        if (Undone is not null || UndoneRun is not null)
            Closed?.Invoke(this, EventArgs.Empty);
    }

    // A change on the disk is never left half done because a window closed.
    private bool CanClose => !IsApplying;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => Closed?.Invoke(this, EventArgs.Empty);
}
