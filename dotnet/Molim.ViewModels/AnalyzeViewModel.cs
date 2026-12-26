using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Core;
using Molim.Core.Lookup;
using Molim.Processing;

namespace Molim.ViewModels;

/// <summary>
/// Looks one title up, shows what will be done with it, and does exactly that when the user says that it is right.
/// Until then nothing in the library changes.
/// </summary>
public sealed partial class AnalyzeViewModel : ObservableObject
{
    private readonly ILookupSource _lookups;
    private readonly string _logFolder;
    private readonly TimeProvider _time;
    private readonly CoverService? _covers;
    private TitleData? _found;
    // When TMDb sent the shown poster, for one that was kept.
    private DateTimeOffset? _posterSavedAt;
    private readonly string _source;
    private readonly LibraryItem _item;
    private CancellationTokenSource? _stop;
    // Does what is shown, with its record in the file given.
    private Func<string, (ApplyOutcome Outcome, string? Message)>? _apply;
    private Func<DateTimeOffset, string> _logName = _ => "";
    // What the shown result was looked up with.
    private (string Title, string Year, bool Series) _shown;

    public AnalyzeViewModel(string source, LibraryItem item, ILookupSource lookups, string logFolder, TimeProvider? time = null, CoverService? covers = null)
    {
        (_source, _item, _lookups, _logFolder, _time, _covers) = (source, item, lookups, logFolder, time ?? TimeProvider.System, covers);
        var (title, year) = IsTitled ? (item.Title, item.Year ?? 0) : FolderNames.GuessTitle(item.Name, _time.GetLocalNow().Year + 1);
        (Title, Year, IsSeries) = (title, year == 0 ? "" : year.ToString(CultureInfo.InvariantCulture), item.IsSeries);
    }

    /// <summary>The folder has a name from MoLiM already, and it is to be corrected.</summary>
    private bool IsTitled => _item.State == ItemState.Titled;

    /// <summary>The dialog should close; the new name is in <see cref="NewName"/> when <see cref="IsApplied"/>.</summary>
    public event EventHandler? Closed;

    public string OldName => _item.LooseFiles.Count > 0 ? string.Join("\n", _item.LooseFiles) : _item.Name;

    // ----------------------------------------------------------------------- //
    // What to look for

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsStale)), NotifyCanExecuteChangedFor(nameof(LookUpCommand), nameof(ApplyCommand))]
    public partial string Title { get; set; } = "";

    /// <summary>Empty when unknown.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsStale)), NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial string Year { get; set; } = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMovie), nameof(IsStale)), NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool IsSeries { get; set; }

    public bool IsMovie
    {
        get => !IsSeries;
        set => IsSeries = !value;
    }

    /// <summary>The fields no longer say what the shown result was looked up with.</summary>
    public bool IsStale => HasResult && (Title.Trim(), IsSeries ? "" : Year.Trim(), IsSeries) != _shown;

    // ----------------------------------------------------------------------- //
    // What was found

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(LookUpCommand), nameof(CancelLookUpCommand), nameof(ApplyCommand), nameof(CloseCommand))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsLookingUp { get; private set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(LookUpCommand), nameof(ApplyCommand), nameof(CloseCommand)), NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial bool IsApplying { get; private set; }

    public bool IsBusy => IsLookingUp || IsApplying;

    [ObservableProperty]
    public partial string Progress { get; private set; } = "";

    /// <summary>Why there is nothing to apply, or why applying did not work.</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>Something worth knowing before saying OK.</summary>
    [ObservableProperty]
    public partial string? Note { get; private set; }

    /// <summary>A title was found.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsStale)), NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool HasResult { get; private set; }

    [ObservableProperty]
    public partial string FoundTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string FoundSummary { get; private set; } = "";

    [ObservableProperty]
    public partial string? Plot { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<Fact> Facts { get; private set; } = [];

    [ObservableProperty]
    public partial byte[]? Poster { get; private set; }

    /// <summary>Null when nothing can be applied.</summary>
    [ObservableProperty]
    public partial string? NewName { get; private set; }

    /// <summary>Text files that are there already get fresh data, so the question is another one.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ApplyText), nameof(StepsLabel), nameof(Question))]
    public partial bool IsUpdate { get; private set; }

    public string ApplyText => IsUpdate ? "_Update" : "_OK, rename it";
    public string StepsLabel => IsUpdate ? "What Update will do" : "What OK will do";
    public string Question => IsUpdate ? "The text file is there already. Nothing changes until you choose Update." : "Is this right? Nothing changes until you say OK.";

    /// <summary>"Rating: 8.1 → 8.3", for a text file that is there already.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Differences { get; private set; } = [];

    /// <summary>What OK will do, one step a line.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Steps { get; private set; } = [];

    public bool IsApplied { get; private set; }

    /// <summary>Where the changes are recorded.</summary>
    public string? LogPath { get; private set; }

    // ----------------------------------------------------------------------- //

    private bool CanLookUp => !IsBusy && !string.IsNullOrWhiteSpace(Title);

    [RelayCommand(CanExecute = nameof(CanLookUp))]
    private async Task LookUpAsync()
    {
        var (title, yearText, series) = (Title.Trim(), IsSeries ? "" : Year.Trim(), IsSeries);
        Clear();
        if (yearText.Length > 0 && PythonText.DigitsOnly(yearText, 4) is null)
        {
            Problem = "The year needs four digits. Leave it empty when you do not know it.";
            return;
        }
        var year = yearText.Length == 0 ? 0 : PythonText.ParseInt(yearText);

        IsLookingUp = true;
        Progress = $"Looking up {(series ? "the series" : "the movie")} \"{title}\"{(year > 0 ? $" ({yearText})" : "")}…";
        using var stop = _stop = new CancellationTokenSource();
        var failures = new List<LookupException>();
        try
        {
            var kind = series ? LibraryKind.Series : LibraryKind.Movies;
            // Away from the window: a large folder takes a while to read before the first request.
            ITitleLookup Lookup(Action<LookupException>? also = null) => _lookups.Create(failure =>
            {
                lock (failures)
                    failures.Add(failure);
                also?.Invoke(failure);
            });
            TitleData? data;
            if (IsTitled)
            {
                (var plan, data) = await Task.Run(() => new UpdatePlanner(Lookup, _time).PlanOneAsync(_source, _item.Name, title, year, series, stop.Token), stop.Token);
                _shown = (title, yearText, series);
                Show(plan, data, failures);
            }
            else
            {
                var analysis = await Task.Run(() => new LibraryPlanner(Lookup(), _time).PlanOneAsync(kind, _source, _item.Name, title, year, stop.Token), stop.Token);
                _shown = (title, yearText, series);
                Show(analysis, failures, title, yearText, series);
                data = analysis.Found;
            }
            _found = data;
            if (data is { CoverUrl.Length: > 0 } found)
            {
                Progress = "Loading the poster…";
                if (_covers is { } covers && await Task.Run(() => covers.FindKept(found), stop.Token) is { } kept)
                    (Poster, _posterSavedAt) = (kept.Image, kept.SavedAt);
                else
                    Poster = await _lookups.LoadPosterAsync(found.CoverUrl, stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
            if (!HasResult)
                Problem = "The lookup was stopped. Nothing was changed.";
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
            Problem = _lookups.Redact($"The lookup failed: {e.Message}");
        }
        finally
        {
            _stop = null;
            IsLookingUp = false;
        }
    }

    private void Show(TitleData found)
    {
        HasResult = true;
        FoundTitle = found.ImdbName.Length > 0 ? found.ImdbName : found.Name;
        string[] summary =
        [
            found.Year > 0 ? found.Year.ToString(CultureInfo.InvariantCulture) : "",
            found is SeriesData s ? $"{s.SeasonCount.ToString(CultureInfo.InvariantCulture)} seasons" : "",
            found.Rating > 0 ? $"rating {found.Rating.ToString("0.0", CultureInfo.InvariantCulture)}" : "no rating yet",
            found.Genres.Trim(' ', ','),
        ];
        FoundSummary = string.Join("  ·  ", summary.Where(t => t.Length > 0));
        Plot = found.Plot;
        Fact[] facts = [new(found is MovieData ? "Director" : "Writers", found is MovieData m ? m.Directors : found.Writers), new("Cast", found.CastComplete.Trim(' ', ',')), new("IMDb id", found.ImdbId == "0" ? "" : found.ImdbId)];
        Facts = [.. facts.Where(f => f.Value.Length > 0)];
    }

    private void Show(TitleAnalysis analysis, List<LookupException> failures, string title, string year, bool series)
    {
        var folder = analysis.Folder;
        // "Not found" at one service is normal; that a service could not be asked is not.
        var failure = failures.Find(f => f is not LookupNotFoundException);
        if (analysis.Found is { } found)
            Show(found);

        switch (folder.Status)
        {
            case PlanStatus.Rename:
                _logName = now => PlanApplier.LogName(analysis.Plan.Kind, now);
                _apply = log =>
                {
                    var result = PlanApplier.Apply(analysis.Plan, log, time: _time).Single();
                    return (result.Outcome, result.Message);
                };
                NewName = folder.NewName;
                Steps =
                [
                    .. folder.LooseFiles.Count > 0 ? [$"Make the folder and move {Count(folder.LooseFiles.Count, "file")} into it: {string.Join(", ", folder.LooseFiles)}"] : Array.Empty<string>(),
                    .. folder.Replaced.Count > 0 ? [$"Replace {string.Join(", ", folder.Replaced.Select(r => r.Name))} with the fresh data, and keep the old {(folder.Replaced.Count == 1 ? "one" : "ones")} for Undo"] : Array.Empty<string>(),
                    .. folder.DataFiles.Any(f => f.OldSha256 is null) ? [$"Write {string.Join(", ", folder.DataFiles.Where(f => f.OldSha256 is null).Select(f => f.Name))}"] : Array.Empty<string>(),
                    folder.LooseFiles.Count > 0 ? "Give the folder the new name" : "Rename the folder",
                ];
                IsUpdate = folder.Replaced.Count > 0;
                var old = folder.Replaced.Select(r => r.Old).FirstOrDefault(o => o is not null);
                var seasons = folder.Replaced.Where(r => r.Name.StartsWith("Season ", StringComparison.OrdinalIgnoreCase)).Select(r => r.Name).ToList();
                Differences = [.. old is null ? [] : Compare(old, analysis.Found!), .. seasons.Count > 0 ? [$"Other data about the episodes: {string.Join(", ", seasons)}"] : Array.Empty<string>()];
                string[] notes =
                [
                    old?.ImdbId is { } oldId && ImdbId.Normalize(analysis.Found!.ImdbId) is { } newId && oldId != newId
                        ? $"The text file in the folder is about another title: {oldId}, and this one is {newId}. Update only when you are sure that this is the right one." : "",
                    .. folder.Replaced.SelectMany(r => r.Losses),
                    old is { Added.Length: > 0 } ? "What somebody added at the end of the old text file is kept." : "",
                    folder.OtherFiles.Count == 0 ? "" : $"{(folder.OtherFiles.Count == 1 ? "Another text file stays as it is" : "Other text files stay as they are")}: {string.Join(", ", folder.OtherFiles)}",
                    analysis.Found is { Rating: 0 } ? "There is no rating yet, so the name will have IMDB-0.0." : "",
                    failure is null ? "" : $"Something may be missing, because not every service answered: {_lookups.Redact(failure.Message)}",
                    folder.Message is null ? "" : $"Note: {folder.Message}.",
                ];
                Note = string.Join("\n", notes.Where(n => n.Length > 0)) is { Length: > 0 } note ? note : null;
                break;
            case PlanStatus.NotFound when failure is LookupAuthException:
                Problem = $"The API key was not accepted: {_lookups.Redact(failure.Message)}";
                break;
            case PlanStatus.NotFound when failure is not null:
                Problem = $"The lookup did not get through. Check the internet connection and look again. ({_lookups.Redact(failure.Message)})";
                break;
            case PlanStatus.NotFound:
                Problem = $"No {(series ? "series" : "movie")} was found for \"{title}\"{(year.Length > 0 ? $" ({year})" : "")}. Correct the title{(series ? "" : " or the year")}, or try it as a {(series ? "movie" : "series")}.";
                break;
            case PlanStatus.MoveOnly:
                Problem = "The file already has the name of a title, so there is nothing to look up.";
                break;
            default:
                Problem = $"This cannot be done: {folder.Message}.";
                break;
        }
    }

    private static IReadOnlyList<string> Compare(TitleText old, TitleData found)
    {
        var culture = CultureInfo.CurrentCulture;
        var lines = new List<string>();
        void Add(string what, string? before, string? after)
        {
            if (before != after)
                lines.Add($"{what}: {before ?? "none"} → {after ?? "none"}");
        }
        Add("Rating", old.Rating?.ToString("0.0", CultureInfo.InvariantCulture), found.Rating > 0 ? found.Rating.ToString("0.0", CultureInfo.InvariantCulture) : null);
        Add("Votes", old.Votes?.ToString("N0", culture), found.Votes > 0 ? ((long)found.Votes).ToString("N0", culture) : null);
        Add("IMDb id", old.ImdbId, ImdbId.Normalize(found.ImdbId));
        lines.Add($"Saved on: {old.SavedOn?.ToString("d", culture) ?? "unknown"} → today");
        return lines;
    }

    /// <summary>For a folder that has a title already.</summary>
    private void Show(UpdatePlan plan, TitleData? found, List<LookupException> failures)
    {
        if (found is not null)
            Show(found);
        var title = plan.Titles[0];
        if (title.Status != UpdateStatus.Ready || !title.ChangesSomething)
        {
            Problem = failures.OfType<LookupAuthException>().FirstOrDefault() is { } auth ? $"The API key was not accepted: {_lookups.Redact(auth.Message)}"
                : $"Nothing can be changed: {_lookups.Redact(title.Message ?? "everything fits already")}.";
            return;
        }
        _logName = now => PlanApplier.LogName(plan.Kind, now);
        _apply = log =>
        {
            var result = PlanApplier.Apply(plan, log, time: _time).Single();
            return (result.Outcome, result.Message);
        };
        NewName = title.NewName ?? title.Name;
        Steps =
        [
            .. title.Files.Select(f => f.Replaces is null ? $"Write {f.Name}" : f.Replaces == f.Name ? $"Write {f.Name} again, and keep the old one for Undo" : $"Write {f.Name} in place of {f.Replaces}, and keep the old one for Undo"),
            .. title.NewName is null ? Array.Empty<string>() : ["Rename the folder"],
        ];
        Note = title.Message is null ? null : $"Note: {title.Message}.";
    }

    private void Clear()
    {
        _apply = null;
        HasResult = false;
        (_found, _posterSavedAt) = (null, null);
        (Problem, Note, Plot, NewName, Poster) = (null, null, null, null, null);
        (FoundTitle, FoundSummary, Progress) = ("", "", "");
        (Facts, Steps, Differences, IsUpdate) = ([], [], [], false);
    }

    [RelayCommand(CanExecute = nameof(IsLookingUp))]
    private void CancelLookUp() => _stop?.Cancel();

    // The poster may still be loading; it changes nothing.
    private bool CanApply => _apply is not null && !IsApplying && !IsStale && HasResult;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var apply = _apply!;
        _stop?.Cancel();
        IsApplying = true;
        (Problem, Progress) = (null, IsUpdate ? "Updating…" : "Renaming…");
        try
        {
            var log = Path.Combine(_logFolder, _logName(_time.GetLocalNow()));
            var result = await Task.Run(() => apply(log));
            LogPath = log;
            if (result.Outcome == ApplyOutcome.Done)
            {
                IsApplied = true;
                // Whatever comes of it, the title has its name.
                if (_covers is not null && _found is not null)
                    await _covers.SaveAsync(_found, Poster, _posterSavedAt, new(_source, Path.Combine(_source, NewName!)));
                return;
            }
            Problem = result.Outcome == ApplyOutcome.Changed
                ? $"Nothing was changed, because the folder is not as it was: {result.Message}. Look again."
                : $"It did not work: {result.Message}";
            _apply = null; // The plan no longer fits; it takes a new lookup.
        }
        catch (Exception e) when (e is ProcessingException or ChangeLogException)
        {
            Problem = e.Message;
            _apply = null;
        }
        finally
        {
            IsApplying = false;
            if (IsApplied)
                Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    // A change on the disk is never left half done because a window closed.
    private bool CanClose => !IsApplying;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        _stop?.Cancel();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private static string Count(int number, string what) => $"{number.ToString(CultureInfo.InvariantCulture)} {what}{(number == 1 ? "" : "s")}";
}
