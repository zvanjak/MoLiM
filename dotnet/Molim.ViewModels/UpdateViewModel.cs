using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Core;
using Molim.Core.Lookup;
using Molim.Processing;

namespace Molim.ViewModels;

/// <summary>A title in the preview of an update.</summary>
public sealed partial class UpdateRow : ObservableObject
{
    private readonly UpdateViewModel _owner;

    internal UpdateRow(UpdateViewModel owner, string root, TitleUpdate update)
    {
        (_owner, Update, Path) = (owner, update, System.IO.Path.Combine(root, update.Folder));
        IsTicked = update.ChangesSomething && update.Status == UpdateStatus.Ready;
    }

    public TitleUpdate Update { get; }

    /// <summary>The whole path of the folder.</summary>
    public string Path { get; }

    public string Name => Update.Name;

    /// <summary>Whether it will be changed.</summary>
    [ObservableProperty]
    public partial bool IsTicked { get; set; }

    partial void OnIsTickedChanged(bool value) => _owner.TicksChanged();

    /// <summary>There is something to tick, and it was not done yet.</summary>
    public bool HasTick => Update.ChangesSomething && Outcome is null;

    public bool CanTick => Update.ChangesSomething && !_owner.IsLocked && Outcome is null;

    /// <summary>Empty when the folder keeps its name.</summary>
    public string NewName => _owner.RenameToo ? Update.NewName ?? "" : "";

    /// <summary>"Heat (1995)"</summary>
    public string Found => Update.FoundTitle is null ? "" : $"{Update.FoundTitle} ({Update.FoundYear?.ToString(CultureInfo.InvariantCulture) ?? "no year"})";

    public string Rating => Change(Update.OldRating, Update.NewRating, "0.0", CultureInfo.InvariantCulture);

    public string Votes => Change(Update.OldVotes, Update.NewVotes, "N0", CultureInfo.CurrentCulture);

    /// <summary>What to know about it, and in the end how it went.</summary>
    public string Note
    {
        get
        {
            var fresh = Update.Files.Count(f => f.Replaces is null);
            string[] parts =
            [
                OutcomeMessage ?? "",
                Update.Doubt ?? "",
                Update.Message ?? "",
                _owner.Kind == UpdateKind.Prefixes || Update.Files.Count == 0 ? "" : fresh == Update.Files.Count ? "New text file" : fresh > 0 ? $"New: {string.Join(", ", Update.Files.Where(f => f.Replaces is null).Select(f => f.Name))}" : "",
            ];
            return string.Join(". ", parts.Where(p => p.Length > 0).Select(p => char.ToUpper(p[0], CultureInfo.CurrentCulture) + p[1..]));
        }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Status), nameof(IsWarning), nameof(CanTick), nameof(HasTick))]
    public partial ApplyOutcome? Outcome { get; private set; }

    private string? OutcomeMessage { get; set; }

    public string Status => Outcome switch
    {
        ApplyOutcome.Done => "Done",
        ApplyOutcome.Changed => "Not done",
        ApplyOutcome.Failed => "Failed",
        _ => Update.Status switch { UpdateStatus.Doubtful => "Look at it", UpdateStatus.Skipped => "Skipped", _ => "" },
    };

    public bool IsWarning => Outcome is ApplyOutcome.Changed or ApplyOutcome.Failed || (Outcome is null && Update.Status == UpdateStatus.Doubtful);

    internal void Finish(ApplyOutcome outcome, string? message)
    {
        (OutcomeMessage, Outcome) = (message, outcome);
        OnPropertyChanged(nameof(Note));
    }

    internal void Again()
    {
        OnPropertyChanged(nameof(CanTick));
        OnPropertyChanged(nameof(NewName));
    }

    private static string Change<T>(T? before, T? after, string format, CultureInfo culture) where T : struct, IFormattable
    {
        string Text(T? value) => value?.ToString(format, culture) ?? "none";
        return after is null || Nullable.Equals(before, after) ? before is null ? "" : Text(before) : $"{Text(before)} → {Text(after)}";
    }

    /// <summary>What a screen reader says for the line.</summary>
    public override string ToString() => string.Join(", ", new[] { Name, Status, Found, NewName, Note }.Where(t => t.Length > 0));
}

/// <summary>
/// Changes many titles at once: first the lookups, then a list with what would change, then a question, and only then
/// exactly what is ticked in the list.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly Func<CancellationToken, UpdateRequest> _scope;
    private readonly ILookupSource _lookups;
    private readonly IDesktop _desktop;
    private readonly string _logFolder;
    private readonly TimeProvider _time;
    private readonly CoverService? _covers;
    private UpdatePlan? _plan;
    private CancellationTokenSource? _stop;
    private bool _ticking;
    private int _found;

    /// <param name="root">The folder that the question names.</param>
    /// <param name="scopeText">"Films, 3 selected titles"</param>
    /// <param name="scope">Lists the titles; runs in the background.</param>
    internal UpdateViewModel(
        UpdateKind kind, string root, string scopeText, Func<CancellationToken, UpdateRequest> scope, ILookupSource lookups, IDesktop desktop, string logFolder, TimeProvider? time = null, CoverService? covers = null)
    {
        (Kind, Root, ScopeText, _scope, _lookups, _desktop, _logFolder, _time, _covers) = (kind, root, scopeText, scope, lookups, desktop, logFolder, time ?? TimeProvider.System, covers);
        Age = Ages[2];
        if (kind == UpdateKind.Prefixes)
            Pending = LookUpAsync();
    }

    /// <summary>The dialog should close.</summary>
    public event EventHandler? Closed;

    public UpdateKind Kind { get; }
    public string Root { get; }
    public string ScopeText { get; }

    internal TimeSpan Pace { get; init; } = UpdatePlanner.UsualPace;

    /// <summary>It is for all titles of a whole drive or network share.</summary>
    internal bool IsWholeDrive { get; init; }

    /// <summary>What runs now, for tests and the screenshots.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public string Heading => NameOf(Kind);

    internal static string NameOf(UpdateKind kind) => kind switch
    {
        UpdateKind.Prefixes => "Fix prefixes",
        UpdateKind.Ids => "Find missing IMDb ids",
        _ => "Refresh data",
    };

    /// <summary>"Refresh data: all titles in Films"</summary>
    public string Title => $"{Heading}: {char.ToLowerInvariant(ScopeText[0])}{ScopeText[1..]}";

    public string Explanation => Kind switch
    {
        UpdateKind.Prefixes => "The prefix in the name of a folder (___, __, _, none or zzz_) should fit the rating in the name. Only the prefix changes, and nothing is looked up.",
        UpdateKind.Ids => "Looks up the titles whose text file is missing or has no IMDb id. What may be the wrong title is marked and not ticked: open it in Analyze to correct it.",
        _ => "Gets rating, votes and the other data again by IMDb id, the oldest first. A free OMDb key has 1,000 lookups a day; what is left can be done another day.",
    };

    public bool IsLookup => Kind != UpdateKind.Prefixes;
    public bool IsRefresh => Kind == UpdateKind.Refresh;
    public bool IsIds => Kind == UpdateKind.Ids;

    // ----------------------------------------------------------------------- //
    // What to look up

    public IReadOnlyList<Choice<int?>> Ages { get; } =
        [new(1, "More than a month ago"), new(3, "More than 3 months ago"), new(6, "More than 6 months ago"), new(12, "More than a year ago"), new(null, "At any time")];

    /// <summary>For a refresh: when the data was last saved.</summary>
    [ObservableProperty]
    public partial Choice<int?> Age { get; set; }

    // The list in the window can clear its selection.
    partial void OnAgeChanged(Choice<int?> oldValue, Choice<int?> newValue)
    {
        if (newValue is null)
            Age = oldValue;
    }

    /// <summary>Whether a folder gets a new name when its rating changed.</summary>
    [ObservableProperty]
    public partial bool RenameToo { get; set; } = true;

    partial void OnRenameTooChanged(bool value)
    {
        foreach (var row in Rows)
            row.Again();
        TicksChanged();
    }

    // ----------------------------------------------------------------------- //
    // Where it is

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsLocked), nameof(CanChoose))]
    [NotifyCanExecuteChangedFor(nameof(LookUpCommand), nameof(StopCommand), nameof(AskCommand), nameof(TickAllCommand), nameof(TickNoneCommand), nameof(AnalyzeCommand))]
    public partial bool IsLookingUp { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsLocked), nameof(CanChoose))]
    [NotifyCanExecuteChangedFor(nameof(LookUpCommand), nameof(StopCommand), nameof(AskCommand), nameof(TickAllCommand), nameof(TickNoneCommand), nameof(AnalyzeCommand), nameof(CloseCommand), nameof(ApplyCommand))]
    public partial bool IsApplying { get; private set; }

    /// <summary>The question is shown.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLocked), nameof(CanChoose))]
    [NotifyCanExecuteChangedFor(nameof(LookUpCommand), nameof(AskCommand), nameof(TickAllCommand), nameof(TickNoneCommand), nameof(AnalyzeCommand), nameof(ApplyCommand))]
    public partial bool IsAsking { get; private set; }

    public bool IsBusy => IsLookingUp || IsApplying;

    /// <summary>What the question or the run is about must not change meanwhile.</summary>
    public bool IsLocked => IsBusy || IsAsking;

    public bool CanChoose => !IsLocked;

    partial void OnIsLookingUpChanged(bool value) => LockChanged();
    partial void OnIsApplyingChanged(bool value) => LockChanged();
    partial void OnIsAskingChanged(bool value) => LockChanged();

    private void LockChanged()
    {
        foreach (var row in Rows)
            row.Again();
    }

    [ObservableProperty]
    public partial string Progress { get; private set; } = "";

    /// <summary>From 0 to <see cref="ProgressTotal"/>, which is 0 when nobody knows yet.</summary>
    [ObservableProperty]
    public partial int ProgressDone { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCounting))]
    public partial int ProgressTotal { get; private set; }

    public bool IsCounting => ProgressTotal == 0;

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>Why not every title was looked up.</summary>
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    [ObservableProperty]
    public partial string? Done { get; private set; }

    // ----------------------------------------------------------------------- //
    // The preview

    [ObservableProperty]
    public partial IReadOnlyList<UpdateRow> Rows { get; private set; } = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))]
    public partial UpdateRow? SelectedRow { get; set; }

    /// <summary>There is a preview.</summary>
    [ObservableProperty]
    public partial bool HasPreview { get; private set; }

    /// <summary>"12 can be changed, 3 to look at, 1 skipped, 220 need nothing"</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    /// <summary>Instead of an empty list.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    private bool CanLookUp => CanChoose;

    [RelayCommand(CanExecute = nameof(CanLookUp))]
    private Task LookUpAsync() => Pending = RunLookUpAsync();

    private async Task RunLookUpAsync()
    {
        using var stop = _stop = new CancellationTokenSource();
        (Rows, HasPreview, Summary, EmptyText, _plan) = ([], false, "", null, null);
        (Problem, Notice, Done, Progress, ProgressDone, ProgressTotal) = (null, null, null, "Reading the folders…", 0, 0);
        IsLookingUp = true;
        var progress = new Progress<UpdateProgress>(p => (Progress, ProgressDone, ProgressTotal) = (string.Create(CultureInfo.CurrentCulture, $"Looking up {p.Done + 1:N0} of {p.Total:N0}: {p.Name}"), p.Done, p.Total));
        try
        {
            var age = Age.Value;
            var plan = await Task.Run(() =>
            {
                var request = _scope(stop.Token) with { OlderThanMonths = IsRefresh ? age : null };
                _found = request.Titles.Count;
                return new UpdatePlanner(_lookups.Create, _time) { Pace = Pace }.PlanAsync(request, ((IProgress<UpdateProgress>)progress).Report, stop.Token);
            }, stop.Token);
            Show(plan);
        }
        catch (OperationCanceledException)
        {
            Notice = "It was stopped. Nothing was changed.";
        }
        catch (MissingKeysException e)
        {
            Problem = $"{e.Message} {MainViewModel.NeedsKeys}";
        }
        catch (ProcessingException e)
        {
            Problem = e.Message;
        }
        catch (Exception e)
        {
            Problem = _lookups.Redact($"It did not work, and nothing was changed: {e.Message}");
        }
        finally
        {
            (_stop, IsLookingUp) = (null, false);
        }
    }

    private void Show(UpdatePlan plan)
    {
        _plan = plan;
        _ticking = true;
        // What needs a look first, and what stays as it is last.
        Rows = [.. plan.Titles.OrderBy(t => t.Status switch { UpdateStatus.Doubtful => 0, UpdateStatus.Ready => 1, _ => 2 }).ThenBy(t => t.Folder, StringComparer.CurrentCultureIgnoreCase).Select(t => new UpdateRow(this, plan.Root, t))];
        _ticking = false;
        HasPreview = true;
        int Count(UpdateStatus status) => plan.Titles.Count(t => t.Status == status);
        string[] parts =
        [
            Count(UpdateStatus.Ready) is var ready ? string.Create(CultureInfo.CurrentCulture, $"{ready:N0} can be changed") : "",
            Count(UpdateStatus.Doubtful) is > 0 and var doubtful ? string.Create(CultureInfo.CurrentCulture, $"{doubtful:N0} to look at") : "",
            Count(UpdateStatus.Skipped) is > 0 and var skipped ? string.Create(CultureInfo.CurrentCulture, $"{skipped:N0} skipped") : "",
            plan.UpToDate > 0 ? string.Create(CultureInfo.CurrentCulture, $"{plan.UpToDate:N0} need nothing") : "",
        ];
        Summary = string.Join(", ", parts.Where(p => p.Length > 0));
        Notice = plan.Stopped is null ? null : string.Create(CultureInfo.CurrentCulture,
            $"{_lookups.Redact(plan.Stopped)} {Titles(plan.NotLookedUp)} {(plan.NotLookedUp == 1 ? "was" : "were")} not looked up.{(plan.Titles.Any(t => t.ChangesSomething) ? " You can change what was found, and look up the others later." : " Try again later.")}");
        EmptyText = Rows.Count > 0 || plan.Stopped is not null ? null : Kind switch
        {
            UpdateKind.Prefixes => "Every prefix fits its rating.",
            UpdateKind.Ids => "Every title here has a text file with an IMDb id.",
            _ => "No title here was saved so long ago.",
        };
        TicksChanged();
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Stop()
    {
        _stop?.Cancel();
        Progress = "Stopping…";
    }

    // ----------------------------------------------------------------------- //
    // The ticks

    /// <summary>"Change 12 titles…"</summary>
    [ObservableProperty]
    public partial string AskText { get; private set; } = "";

    /// <summary>What the question is.</summary>
    [ObservableProperty]
    public partial string Question { get; private set; } = "";

    [ObservableProperty]
    public partial string ApplyText { get; private set; } = "";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AskCommand))]
    public partial int Ticked { get; private set; }

    private IEnumerable<UpdateRow> ToDo => Rows.Where(r => r.IsTicked && r.Outcome is null && r.Update.ChangesSomething);

    internal void TicksChanged()
    {
        if (_ticking)
            return;
        var todo = ToDo.ToList();
        Ticked = todo.Count;
        AskText = todo.Count == 0 ? "_Change…" : $"_Change {Titles(todo.Count)}…";
        ApplyText = $"_Yes, change {Titles(todo.Count)}";
        var renamed = todo.Count(r => r.NewName.Length > 0);
        var texts = todo.Count(r => r.Update.Files.Count > 0);
        string[] parts =
        [
            renamed > 0 ? $"rename {Number(renamed)} {(renamed == 1 ? "folder" : "folders")}" : "",
            texts > 0 ? $"write the text files of {Titles(texts)}" : "",
        ];
        var what = string.Join(" and ", parts.Where(p => p.Length > 0));
        Question = what.Length == 0 ? "" : $"{char.ToUpperInvariant(what[0])}{what[1..]} in {Root}? Undo can put it back.{WholeDrive}";
    }

    private string WholeDrive => IsWholeDrive && _plan is not null
        ? $"\nThis covers the whole drive {Root}, where MoLiM found {Titles(_found)} that it named. Nothing else on it is changed." : "";

    private bool CanTickAny => CanChoose && HasPreview;

    /// <summary>All but those that may be the wrong title.</summary>
    [RelayCommand(CanExecute = nameof(CanTickAny))]
    private void TickAll() => Tick(r => r.CanTick && (r.IsTicked || r.Update.Status == UpdateStatus.Ready));

    [RelayCommand(CanExecute = nameof(CanTickAny))]
    private void TickNone() => Tick(_ => false);

    private void Tick(Func<UpdateRow, bool> tick)
    {
        _ticking = true;
        foreach (var row in Rows)
            row.IsTicked = tick(row);
        _ticking = false;
        TicksChanged();
    }

    private bool CanAnalyze => CanChoose && IsIds && SelectedRow is { Outcome: null };

    /// <summary>Shows one title in the Analyze dialog, where the title and the year can be corrected.</summary>
    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private void Analyze()
    {
        var row = SelectedRow!;
        var analyze = new AnalyzeViewModel(System.IO.Path.GetDirectoryName(row.Path)!, LibraryContents.Titled(row.Name), _lookups, _logFolder, _time, _covers);
        _desktop.ShowAnalyze(analyze);
        if (!analyze.IsApplied)
            return;
        row.IsTicked = false;
        row.Finish(ApplyOutcome.Done, $"it is \"{analyze.FoundTitle}\" now: {analyze.NewName}");
        (HasChanged, LogPath) = (true, LogPath ?? analyze.LogPath);
        Changed++;
        TicksChanged();
        AnalyzeCommand.NotifyCanExecuteChanged();
    }

    // ----------------------------------------------------------------------- //
    // The question, and what comes after it

    /// <summary>Something in the library was changed.</summary>
    public bool HasChanged { get; private set; }

    public int Changed { get; private set; }

    public string? LogPath { get; private set; }

    private bool CanAsk => CanChoose && Ticked > 0;

    [RelayCommand(CanExecute = nameof(CanAsk))]
    private void Ask() => IsAsking = true;

    [RelayCommand]
    private void Back() => IsAsking = false;

    private bool CanApply => IsAsking && !IsApplying;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync() => Pending = RunApplyAsync();

    private async Task RunApplyAsync()
    {
        var rows = ToDo.ToList();
        // Exactly what was shown. Whoever ticked a doubtful one has looked at it.
        var plan = _plan! with { Titles = [.. rows.Select(r => (RenameToo ? r.Update : r.Update.KeepName()) with { Status = UpdateStatus.Ready })] };
        using var stop = _stop = new CancellationTokenSource();
        (Problem, Notice, Done, Progress, ProgressDone, ProgressTotal) = (null, null, null, "Starting…", 0, rows.Count);
        IsApplying = true;
        IsAsking = false;
        var log = System.IO.Path.Combine(_logFolder, PlanApplier.LogName(Kind, _time.GetLocalNow()));
        var results = new List<AppliedUpdate>();
        var progress = new Progress<int>(n => (Progress, ProgressDone) = (string.Create(CultureInfo.CurrentCulture, $"{n:N0} of {rows.Count:N0} done"), n));
        string? failure = null;
        try
        {
            await Task.Run(() => PlanApplier.Apply(plan, log, r =>
            {
                results.Add(r);
                ((IProgress<int>)progress).Report(results.Count);
            }, _time, stop.Token));
        }
        catch (Exception e) when (e is ProcessingException or ChangeLogException)
        {
            failure = e.Message;
        }
        foreach (var (row, result) in rows.Zip(results))
        {
            row.Finish(result.Outcome, result.Message);
            row.IsTicked = false;
        }
        var done = results.Count(r => r.Outcome == ApplyOutcome.Done);
        if (done > 0)
            (HasChanged, LogPath) = (true, log);
        Changed += done;
        Problem = failure;
        var failed = Rows.Count(r => r.Outcome is ApplyOutcome.Failed or ApplyOutcome.Changed);
        string[] summary = [$"{Number(Rows.Count(r => r.Outcome == ApplyOutcome.Done))} changed", .. failed > 0 ? [$"{Number(failed)} could not be changed"] : Array.Empty<string>(), .. Rows.Count(r => r.HasTick) is > 0 and var open ? [$"{Number(open)} not changed yet"] : Array.Empty<string>()];
        Summary = string.Join(", ", summary);
        var bad = results.Count - done;
        if (results.Count > 0)
            Done = $"{Titles(done)} changed. Undo in Folders can put back one of them, or all.";
        string[] notices =
        [
            bad > 0 ? $"{Titles(bad)} could not be changed and stayed as before. The list says why." : "",
            failure is null && results.Count < rows.Count ? $"It was stopped before the other {Titles(rows.Count - results.Count)}. They are still ticked." : "",
        ];
        Notice = string.Join("\n", notices.Where(n => n.Length > 0)) is { Length: > 0 } notice ? notice : null;
        if (IsLookup && done > 0 && !stop.IsCancellationRequested)
            await GetCoversAsync(rows.Zip(results).Where(r => r.Second.Outcome == ApplyOutcome.Done).Select(r => r.First), stop.Token);
        (_stop, IsApplying) = (null, false);
        TicksChanged();
    }

    /// <summary>The titles are done by now. This only fills or renews their covers, and Stop ends it.</summary>
    private async Task GetCoversAsync(IEnumerable<UpdateRow> rows, CancellationToken cancel)
    {
        if (_covers is not { } covers)
            return;
        var titles = rows.Where(r => r.Update.ImdbId is not null)
            .Select(r => (ImdbId: r.Update.ImdbId!, IsSeries: FolderNames.IsSeries(r.Name) || r.Update.Files.Any(f => f.Name.StartsWith("Series data", StringComparison.OrdinalIgnoreCase)),
                Place: new CoverPlace(Root, Path.Combine(Root, Path.GetDirectoryName(r.Update.Folder) ?? "", r.Update.NewName ?? r.Update.Name)))).ToList();
        (Progress, ProgressDone, ProgressTotal) = ("Getting the covers…", 0, 0);
        IReadOnlyList<CoverJob> missing;
        try
        {
            missing = await Task.Run(() => covers.Missing(titles, renewAfter: CoverService.AskAgainAfter), CancellationToken.None);
        }
        catch (Store.StoreException)
        {
            return;
        }
        ProgressTotal = missing.Count;
        var progress = new Progress<int>(n => (Progress, ProgressDone) = (string.Create(CultureInfo.CurrentCulture, $"Getting the covers: {n:N0} of {missing.Count:N0}"), n));
        await Task.Run(() => covers.FetchAllAsync(missing, ((IProgress<int>)progress).Report, cancel), CancellationToken.None);
    }

    // A change on the disk is never left half done because a window closed.
    private bool CanClose => !IsApplying;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        _stop?.Cancel();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private static string Number(int count) => count.ToString("N0", CultureInfo.CurrentCulture);

    internal static string Titles(int count) => $"{Number(count)} {(count == 1 ? "title" : "titles")}";
}
