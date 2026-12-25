using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Processing;

namespace Molim.ViewModels;

/// <summary>A change in the list of recent ones.</summary>
public sealed record ChangeRow(RecordedChange Change)
{
    public string Title => Change.Title;
    public string Time => Change.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string Folder => Change.Root;
    public string Status => Change.IsUndone ? "Undone" : "";

    public override string ToString() => $"{Title}, {Time}{(Change.IsUndone ? ", undone" : "")}";
}

/// <summary>Shows exactly what undoing a change will do, and does that when the user says so.</summary>
public sealed partial class UndoViewModel : ObservableObject
{
    private readonly TimeProvider _time;
    private UndoPlan? _plan;

    public UndoViewModel(IReadOnlyList<ChangeRow> changes, ChangeRow selected, TimeProvider? time = null)
    {
        (Changes, _time) = (changes, time ?? TimeProvider.System);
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

    partial void OnSelectedChanged(ChangeRow? value) => Pending = LookAsync(value);

    private async Task LookAsync(ChangeRow? row)
    {
        Clear();
        Problem = null;
        if (row is null)
            return;
        IsLooking = true;
        UndoPlan? plan = null;
        string? problem = null;
        try
        {
            plan = await Task.Run(() => ChangeUndoer.Prepare(row.Change));
        }
        catch (ProcessingException e)
        {
            problem = e.Message;
        }
        if (Selected != row)
            return; // Another one was selected meanwhile.
        IsLooking = false;
        Problem = problem;
        if (plan is null)
            return;
        _plan = plan;
        (CurrentName, OldName, Steps) = (plan.CurrentName, plan.Change.OldName, plan.Steps);
        Notes = plan.Notes.Count > 0 ? string.Join("\n", plan.Notes) : null;
        CanUndo = true;
    }

    private void Clear()
    {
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
        var plan = _plan!;
        IsApplying = true;
        Problem = null;
        try
        {
            await Task.Run(() => ChangeUndoer.Undo(plan, _time));
            Undone = plan;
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
        if (Undone is not null)
            Closed?.Invoke(this, EventArgs.Empty);
    }

    // A change on the disk is never left half done because a window closed.
    private bool CanClose => !IsApplying;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => Closed?.Invoke(this, EventArgs.Empty);
}
