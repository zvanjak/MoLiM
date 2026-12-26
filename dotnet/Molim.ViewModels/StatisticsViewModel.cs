using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Processing;
using Molim.Reports;
using Molim.Store;

namespace Molim.ViewModels;

/// <summary>What the statistics are about.</summary>
/// <param name="Folder">Null for all sources.</param>
/// <param name="Level">1 for a folder inside a source, 2 for one inside that, and so on.</param>
public sealed record ScopeRow(string? Folder, string Name, int Level = 0)
{
    public double Indent => 14 * Level;

    public override string ToString() => Name;
}

/// <summary>
/// The statistics screen. It counts from the database in MoLiM's own folder, and reads the source folders only when
/// the user asks for an update.
/// </summary>
public sealed partial class StatisticsViewModel : ObservableObject
{
    private readonly LibraryData _data;
    private readonly IDesktop _desktop;
    private readonly Func<IReadOnlyList<string>> _sources;
    private LibraryState _state = new();
    private IReadOnlyList<LibraryTitle> _titles = [];
    private CancellationTokenSource? _updating;
    private bool _isLoaded;
    private bool _choosing;
    private int _version;
    private int _changes;

    /// <param name="sources">The source folders now.</param>
    /// <param name="open">Shows a title folder in the Folders view.</param>
    internal StatisticsViewModel(string dataFolder, IDesktop desktop, Func<IReadOnlyList<string>> sources, Func<string, Task> open, Func<UpdateKind, string, IReadOnlyList<string>, Task>? fix = null, TimeProvider? time = null)
    {
        _data = new LibraryData(dataFolder, time);
        (_desktop, _sources) = (desktop, sources);
        _choosing = true;
        Overview = new();
        Directors = new(false, Again, open);
        Actors = new(true, Again, open);
        Sizes = new(open);
        ToFix = new(open, fix);
        Pages = [Overview, Directors, Actors, Sizes, ToFix];
        Page = Overview;
        Kind = Kinds[0];
        Scope = AllSources;
        Scopes = [AllSources];
        _choosing = false;
    }

    private static ScopeRow AllSources { get; } = new(null, "All source folders");

    public OverviewViewModel Overview { get; }
    public PeopleViewModel Directors { get; }
    public PeopleViewModel Actors { get; }
    public SizesViewModel Sizes { get; }
    public ToFixViewModel ToFix { get; }

    public IReadOnlyList<StatisticsPage> Pages { get; }

    [ObservableProperty]
    public partial StatisticsPage Page { get; set; }

    public IReadOnlyList<Choice<TitleKind?>> Kinds { get; } = [new(null, "All"), new(TitleKind.Movie, "Movies"), new(TitleKind.Series, "Series")];

    [ObservableProperty]
    public partial Choice<TitleKind?> Kind { get; set; }

    /// <summary>All sources, each source, and under it the folders that hold its titles.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ScopeRow> Scopes { get; private set; }

    [ObservableProperty]
    public partial ScopeRow Scope { get; set; }

    // The lists in the window clear their selection when their lines change, or with Ctrl and a click.
    partial void OnPageChanged(StatisticsPage oldValue, StatisticsPage newValue)
    {
        if (newValue is null)
            Page = oldValue;
        else if (!_choosing)
            Pending = CountAsync();
    }

    partial void OnKindChanged(Choice<TitleKind?> oldValue, Choice<TitleKind?> newValue)
    {
        if (newValue is null)
            Kind = oldValue;
        else
            CountAgain();
    }

    partial void OnScopeChanged(ScopeRow oldValue, ScopeRow newValue)
    {
        if (newValue is null)
            Scope = oldValue;
        else
            CountAgain();
    }

    /// <summary>The counting or updating that runs now, for tests and the screenshots.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    public partial bool IsCounting { get; private set; }

    /// <summary>"Folders last read 25.12.2026. 18:40"</summary>
    [ObservableProperty]
    public partial string LastRead { get; private set; } = "";

    /// <summary>Why the numbers are not those of the folders now, or null.</summary>
    [ObservableProperty]
    public partial string? Notice { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>There is nothing to count yet.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasData), nameof(FirstTimeText))]
    public partial bool IsFirstTime { get; private set; }

    public bool HasData => _isLoaded && !IsFirstTime;

    public string FirstTimeText => _sources().Count == 0
        ? "First add your folders with movies or series in the Folders view. Then come back here."
        : "MoLiM reads the text files of your titles once and remembers them, so the statistics are quick and also work when a drive is not connected. It only reads your folders and changes nothing in them.";

    // ----------------------------------------------------------------------- //
    // Counting

    /// <summary>Call when the screen is shown. The first time it reads the database.</summary>
    internal Task ShowAsync() => _isLoaded ? Pending : Pending = LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            (_state, _titles) = await Task.Run(() => (_data.LoadState(), _data.ReadTitles()));
        }
        catch (StoreException e)
        {
            Problem = $"The library data cannot be read. {e.Message}";
        }
        _isLoaded = true;
        await ShowDataAsync();
    }

    /// <summary>The list of sources changed.</summary>
    internal void SourcesChanged()
    {
        if (_isLoaded)
            Pending = ShowDataAsync();
    }

    /// <summary>MoLiM changed a title, so the numbers are from before that.</summary>
    internal async Task TitlesChangedAsync()
    {
        _changes++;
        if (!_isLoaded)
            await ShowAsync();
        if (_state.LastUpdate is null || _state.IsOutOfDate)
            return;
        _state = _state with { IsOutOfDate = true };
        Problem = _data.SaveState(_state);
        ShowState();
    }

    private Task ShowDataAsync()
    {
        var sources = _sources();
        var known = _titles.SelectMany(t => t.Folders).Concat(_state.Findings.Select(f => f.Path)).ToList();
        var scopes = new List<ScopeRow> { AllSources };
        foreach (var source in sources)
        {
            scopes.Add(new(source, Path.GetFileName(source) is { Length: > 0 } name ? name : source));
            scopes.AddRange(Groups(source, known));
        }
        _choosing = true;
        var scope = Scope.Folder;
        Scopes = scopes;
        Scope = scopes.Find(s => string.Equals(s.Folder, scope, StringComparison.OrdinalIgnoreCase)) ?? AllSources;
        _choosing = false;
        ShowState();
        foreach (var page in Pages)
            page.IsStale = true;
        return CountAsync();
    }

    /// <summary>The folders in a source that hold titles, each after the one that it is in.</summary>
    private static IEnumerable<ScopeRow> Groups(string source, IEnumerable<string> titleFolders)
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in titleFolders.Where(f => LibraryReports.IsInside(f, source)))
        {
            for (var group = Path.GetDirectoryName(folder); group is not null && group.Length > source.Length && LibraryReports.IsInside(group, source) && groups.Add(group);)
                group = Path.GetDirectoryName(group);
        }
        return groups.Select(g => (Folder: g, Parts: Path.GetRelativePath(source, g).Split(Path.DirectorySeparatorChar)))
            .OrderBy(g => string.Join('\0', g.Parts), StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new ScopeRow(g.Folder, g.Parts[^1], g.Parts.Length));
    }

    private void ShowState()
    {
        var sources = _sources();
        IsFirstTime = _state.LastUpdate is null && _titles.Count == 0;
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(FirstTimeText));
        LastRead = _state.LastUpdate is { } last ? $"Folders last read {Date(last)}" : "The folders were not read yet";

        SourceState? Find(string source) => _state.Sources.FirstOrDefault(s => string.Equals(s.Path, source, StringComparison.OrdinalIgnoreCase));
        var lines = new List<string>();
        if (_state.IsOutOfDate)
            lines.Add("A title was changed after the folders were last read, so these numbers are out of date.");
        if (!IsFirstTime)
            lines.AddRange(sources.Where(s => Find(s) is null).Select(s => $"Not read yet: {s}"));
        lines.AddRange(_state.Sources.Where(s => !s.IsConnected && sources.Contains(s.Path, StringComparer.OrdinalIgnoreCase))
            .Select(s => $"Not connected at the last update: {s.Path}. {(s.LastRead is { } read ? $"Its numbers are from {Date(read)}." : "Its titles are not counted.")}"));
        Notice = lines.Count > 0 ? string.Join("\n", lines) : null;
        UpdateCommand.NotifyCanExecuteChanged();
    }

    private static string Date(DateTimeOffset time) => time.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    private void Again(StatisticsPage page)
    {
        page.IsStale = true;
        if (!_choosing)
            Pending = CountAsync();
    }

    private void CountAgain()
    {
        if (_choosing)
            return;
        foreach (var page in Pages)
            page.IsStale = true;
        Pending = CountAsync();
    }

    /// <summary>Counts what the page needs, when it does not have it yet.</summary>
    private async Task CountAsync()
    {
        var version = ++_version;
        var (page, titles, findings, kind) = (Page, _titles, _state.Findings, Kind.Value);
        if (!_isLoaded || !page.IsStale)
        {
            IsCounting = false;
            return;
        }
        IReadOnlyList<string> folders = Scope.Folder is { } folder ? [folder] : _sources();
        ToFix.Root = folders.Count == 1 ? folders[0] : null;
        IsCounting = true;
        var show = await Task.Run(() => page.Count(new Selection(
            LibraryReports.Select(titles, kind, folders),
            [.. findings.Where(f => (kind is null || f.IsSeries == (kind == TitleKind.Series)) && folders.Any(s => LibraryReports.IsInside(f.Folder, s)))])));
        if (version != _version)
            return; // Something else was chosen, and that is counted now.
        show();
        page.IsStale = false;
        IsCounting = false;
    }

    // ----------------------------------------------------------------------- //
    // The update

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(UpdateCommand), nameof(CancelUpdateCommand))]
    public partial bool IsUpdating { get; private set; }

    [ObservableProperty]
    public partial string? Progress { get; private set; }

    /// <summary>What the last update did.</summary>
    [ObservableProperty]
    public partial string? Done { get; private set; }

    /// <summary>What it could not read, a line for each.</summary>
    [ObservableProperty]
    public partial string? UpdateProblems { get; private set; }

    [ObservableProperty]
    public partial string UpdateProblemsTitle { get; private set; } = "";

    private bool CanUpdate => !IsUpdating && _isLoaded && _sources().Count > 0;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private Task UpdateAsync() => Pending = RunUpdateAsync();

    private async Task RunUpdateAsync()
    {
        using var updating = _updating = new CancellationTokenSource();
        (IsUpdating, Progress, Done, UpdateProblems, Problem) = (true, "Starting…", null, null, null);
        var progress = new Progress<string>(line => Progress = line.Trim());
        var (state, sources, changes) = (_state, _sources(), _changes);
        try
        {
            var (result, titles) = await Task.Run(() => (_data.Update(state, sources, ((IProgress<string>)progress).Report, updating.Token), _data.ReadTitles()), updating.Token);
            // A title that was changed meanwhile may have been read before that.
            var changed = _changes != changes;
            (_state, _titles) = (result.State with { IsOutOfDate = changed }, titles);
            if (changed)
                Problem = _data.SaveState(_state);
            Done = result.Summary;
            UpdateProblemsTitle = result.Problems.Count == 1 ? "1 thing needs a look" : string.Create(CultureInfo.CurrentCulture, $"{result.Problems.Count:N0} things need a look");
            UpdateProblems = ProblemText.Of(result.Problems);
        }
        catch (OperationCanceledException)
        {
            Done = "Cancelled. The numbers are as they were before.";
        }
        catch (Exception e) when (e is StoreException or IOException or UnauthorizedAccessException)
        {
            Problem = $"The update failed, and the numbers are as they were before. {e.Message}";
        }
        finally
        {
            (_updating, IsUpdating, Progress) = (null, false, null);
        }
        await ShowDataAsync();
    }

    [RelayCommand(CanExecute = nameof(IsUpdating))]
    private void CancelUpdate()
    {
        _updating?.Cancel();
        Progress = "Stopping…";
    }

    // ----------------------------------------------------------------------- //

    /// <summary>Saves a table where the user says, but never in a source folder.</summary>
    [RelayCommand]
    private void SaveCsv(TableViewModel table)
    {
        if (table.Table is null || _desktop.PickNewFile($"Save \"{table.Name}\" as CSV", $"MoLiM {table.Name}.csv") is not { } path)
            return;
        (Done, Problem) = (null, null);
        if (_sources().Any(s => LibraryFolder.IsInLibrary(path, s)))
        {
            Problem = "Choose a place outside your source folders. MoLiM does not put such files among your movies.";
            return;
        }
        try
        {
            // Excel needs the mark at the start for the letters.
            File.WriteAllText(path, table.ToCsv(CultureInfo.CurrentCulture), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Done = $"Saved in {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The file cannot be saved: {e.Message}";
        }
    }
}
