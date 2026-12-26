using Molim.Core;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Processing;
using Molim.Reports;

namespace Molim.ViewModels;

/// <summary>A source folder in the list on the left.</summary>
public sealed record SourceRow(string Path)
{
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;

    public override string ToString() => Path;
}

/// <summary>The source folders, the contents of the selected one, and the details of the selected title.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDesktop _desktop;
    private readonly ILookupSource _lookups;
    private readonly SettingsStore _settings;
    private readonly string _logFolder;
    private readonly TimeProvider _time;
    private readonly CoverService _covers;
    private readonly Func<string, CancellationToken, IReadOnlyList<LibraryItem>> _read;
    private IReadOnlyList<ItemRow> _all = [];
    private CancellationTokenSource? _reading;
    private CancellationTokenSource? _readingDetails;
    private bool _starting = true;
    private readonly TileLoader _tiles;
    private string? _shownFolder;
    private bool _isInDialog;

    public MainViewModel(
        string dataFolder, IDesktop desktop, ILookupSource lookups, TimeProvider? time = null, Func<string, CancellationToken, IReadOnlyList<LibraryItem>>? read = null)
    {
        (_desktop, _lookups, _time) = (desktop, lookups, time ?? TimeProvider.System);
        _settings = new SettingsStore(dataFolder, time);
        _logFolder = Path.Combine(dataFolder, "logs");
        _covers = new CoverService(dataFolder, lookups, time);
        _read = read ?? LibraryContents.Read;
        _tiles = new TileLoader(_covers, desktop.MakeThumbnail, problem => CoversNote = problem, () =>
        {
            if (!_saidNotKept)
                (CoversNote, _saidNotKept) = (NotKept, true);
        });

        Statistics = new StatisticsViewModel(dataFolder, desktop, () => [.. Sources?.Select(s => s.Path) ?? []], OpenTitleAsync, FixListedAsync, time);

        var settings = _settings.Load(out var problem);
        Problem = problem;
        IsDark = settings.DarkTheme;
        View = settings.Thumbnails ? 1 : 0;
        Sources = [.. settings.Sources.Select(s => new SourceRow(s))];
        SelectedSource = Sources.FirstOrDefault(s => s.Path == settings.SelectedSource) ?? Sources.FirstOrDefault();
        _starting = false;
        LoadTiles();
        _desktop.UseTheme(IsDark);
        ReadKeys();
        PendingChanges = ReadChangesAsync();
        _ = Task.Run(_covers.RemoveOld);
    }

    internal Task PendingChanges { get; private set; }

    /// <summary>The reading that runs now, for tests and the screenshots.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    // ----------------------------------------------------------------------- //
    // The two screens

    public StatisticsViewModel Statistics { get; }

    public IReadOnlyList<string> Screens { get; } = ["Folders", "Statistics"];

    /// <summary>The place in <see cref="Screens"/>. The window always starts with the folders.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFolders), nameof(IsStatistics))]
    public partial int Screen { get; set; }

    public bool IsFolders => Screen == 0;

    public bool IsStatistics => Screen == 1;

    partial void OnScreenChanged(int oldValue, int newValue)
    {
        // The list in the window clears its selection with Ctrl and a click.
        if (newValue < 0)
            Screen = oldValue;
        else if (IsStatistics)
            _ = Statistics.ShowAsync();
        LoadTiles();
    }

    /// <summary>Shows a title from the statistics in the Folders view.</summary>
    private async Task OpenTitleAsync(string titleFolder)
    {
        var (folder, name) = (Path.GetDirectoryName(titleFolder)!, Path.GetFileName(titleFolder));
        Screen = 0;
        OnlyUntitled = false;
        if (!await GoToAsync(folder, name))
            Problem = $"This folder is no longer in a source: {titleFolder}";
        else if (Problem is null && SelectedItem?.Item.Name != name)
        {
            SelectedItem = null;
            Problem = $"This is no longer there: {titleFolder}\nUpdate the statistics from your folders to correct the numbers.";
        }
    }

    // ----------------------------------------------------------------------- //
    // Sources

    public ObservableCollection<SourceRow> Sources { get; }

    public bool HasNoSources => Sources.Count == 0;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RemoveSourceCommand), nameof(RefreshCommand), nameof(AnalyzeCommand), nameof(OpenFolderCommand), nameof(UpdateFolderCommand), nameof(FolderCoversCommand))]
    [NotifyPropertyChangedFor(nameof(Notice), nameof(FolderName), nameof(Folder), nameof(AnalyzeHint))]
    public partial SourceRow? SelectedSource { get; set; }

    /// <summary>A folder inside the source that is shown in its place, because a title in it was opened; otherwise null.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FolderName), nameof(Folder), nameof(Notice)), NotifyCanExecuteChangedFor(nameof(UpdateFolderCommand), nameof(FolderCoversCommand))]
    public partial string? Group { get; private set; }

    /// <summary>The folder whose contents are shown.</summary>
    public string? Folder => Group ?? SelectedSource?.Path;

    /// <summary>"Films", or "Films › Ana Anić"</summary>
    public string? FolderName => SelectedSource is not { } source ? null
        : Group is null ? source.Name : $"{source.Name} › {Path.GetRelativePath(source.Path, Group).Replace(Path.DirectorySeparatorChar.ToString(), " › ")}";

    /// <summary>From a folder inside the source back to the source.</summary>
    [RelayCommand]
    private Task LeaveGroupAsync()
    {
        var name = Group is null ? null : Path.GetRelativePath(SelectedSource!.Path, Group).Split(Path.DirectorySeparatorChar)[0];
        (Group, Done) = (null, null);
        return Pending = ReadAsync(name);
    }

    /// <summary>Shows a folder that is a source or inside one, and selects an item in it.</summary>
    /// <returns>False when it is in no source.</returns>
    private async Task<bool> GoToAsync(string folder, string select)
    {
        if (Sources.Where(s => LibraryReports.IsInside(folder, s.Path)).MaxBy(s => s.Path.Length) is not { } source)
            return false;
        SelectedSource = source;
        Group = string.Equals(folder, source.Path, StringComparison.OrdinalIgnoreCase) ? null : folder;
        Done = null;
        await (Pending = ReadAsync(select));
        return true;
    }

    /// <summary>What to know about this source, or null.</summary>
    public string? Notice => IsProtected ? WindowsDrive
        : SelectedSource is not { } source ? null
        : Sources.FirstOrDefault(s => s != source && Roots.IsSame(s.Path, source.Path)) is { } same
            ? $"{source.Path} is the same place as {same.Path}, which is also in the list. Remove one of them. MoLiM counts its titles once."
        : Sources.FirstOrDefault(s => s != source && Roots.MayBeSame(s.Path, source.Path)) is { } maybe
            ? $"{source.Path} may be the same place as {maybe.Path}. MoLiM cannot tell. If it is, remove one of them."
        : null;

    private const string WindowsDrive = "Windows is installed on this drive, so MoLiM changes nothing directly in it. Add the folder that has your movies or series as a source.";

    private bool IsProtected => Folder is { } folder && LibraryContents.IsWindowsDrive(folder);

    partial void OnSelectedSourceChanged(SourceRow? value)
    {
        Save();
        Group = null;
        (_all, Status, Done) = ([], "", null);
        Show(select: null);
        Pending = ReadAsync(select: null);
    }

    [RelayCommand]
    private void AddSource()
    {
        if (_desktop.PickFolder("Choose a folder with movies or series") is { } folder)
            Add(folder);
    }

    private void Add(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        var source = Sources.FirstOrDefault(s => string.Equals(s.Path, folder, StringComparison.OrdinalIgnoreCase)) ?? Sources.FirstOrDefault(s => Roots.IsSame(s.Path, folder));
        if (source is null)
        {
            source = new SourceRow(folder);
            Sources.Add(source);
            OnPropertyChanged(nameof(HasNoSources));
            Statistics.SourcesChanged();
        }
        SelectedSource = source;
        Save();
        OnPropertyChanged(nameof(Notice));
        if (!string.Equals(source.Path, folder, StringComparison.OrdinalIgnoreCase))
            Done = $"{folder} is the same place as {source.Path}, which is already a source.";
    }

    private bool HasSource => SelectedSource is not null;

    /// <summary>Takes the folder off the list. Nothing on the disk changes.</summary>
    [RelayCommand(CanExecute = nameof(HasSource))]
    private void RemoveSource()
    {
        var index = Sources.IndexOf(SelectedSource!);
        // Another one first: the list in the window would otherwise clear the selection by itself.
        SelectedSource = Sources.Count == 1 ? null : Sources[index == Sources.Count - 1 ? index - 1 : index + 1];
        Sources.RemoveAt(index);
        OnPropertyChanged(nameof(HasNoSources));
        OnPropertyChanged(nameof(Notice));
        Statistics.SourcesChanged();
        Save();
    }

    private void Save()
    {
        if (_starting)
            return;
        Problem = SaveSettings();
    }

    private string? SaveSettings() =>
        _settings.Save(new AppSettings { Sources = [.. Sources.Select(s => s.Path)], SelectedSource = SelectedSource?.Path, DarkTheme = IsDark, Thumbnails = IsThumbnails });

    // ----------------------------------------------------------------------- //
    // The list or the thumbnails

    public IReadOnlyList<string> Views { get; } = ["List", "Thumbnail"];

    /// <summary>The place in <see cref="Views"/>. It is remembered.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsList), nameof(IsThumbnails))]
    public partial int View { get; set; }

    public bool IsList => View == 0;

    public bool IsThumbnails => View == 1;

    /// <summary>Why the thumbnails do not get their missing covers, or null. Said once.</summary>
    [ObservableProperty]
    public partial string? CoversNote { get; private set; }

    internal TileLoader Tiles => _tiles;

    partial void OnViewChanged(int oldValue, int newValue)
    {
        if (newValue < 0)
        {
            View = oldValue;
            return;
        }
        if (_starting)
            return;
        CoversNote = null;
        LoadTiles();
        // What the window says already stays.
        if (SaveSettings() is { } problem)
            Problem = problem;
    }

    private void LoadTiles() => _tiles.SetActive(IsFolders && IsThumbnails && !_isInDialog);

    /// <summary>The window tells which thumbnails are on the screen, and which come next.</summary>
    public void ShowTiles(IReadOnlyList<ItemRow> visible, IReadOnlyList<ItemRow> ahead)
    {
        if (_shownFolder is { } folder)
            _tiles.Show(folder, visible, ahead);
    }

    /// <summary>The window needs the pictures in another size.</summary>
    public void RemakeThumbnails() => _tiles.Reload(_all);

    /// <summary>Nothing reads the folders of the titles while a dialog may rename them.</summary>
    private void InDialog(Action show)
    {
        _isInDialog = true;
        LoadTiles();
        try
        {
            show();
        }
        finally
        {
            _isInDialog = false;
            LoadTiles();
        }
    }

    // ----------------------------------------------------------------------- //
    // Contents

    /// <summary>What the list shows, sorted and filtered.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ItemRow> Items { get; private set; } = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(OpenFolderCommand), nameof(AddAsSourceCommand), nameof(UpdateSelectedCommand), nameof(SelectedCoversCommand))]
    [NotifyPropertyChangedFor(nameof(AnalyzeHint))]
    public partial ItemRow? SelectedItem { get; set; }

    [ObservableProperty]
    public partial DetailsViewModel? Details { get; private set; }

    [ObservableProperty]
    public partial bool OnlyUntitled { get; set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(UpdateFolderCommand), nameof(FolderCoversCommand), nameof(UpdateSelectedCommand), nameof(SelectedCoversCommand)), NotifyPropertyChangedFor(nameof(AnalyzeHint))]
    public partial bool IsReading { get; private set; }

    /// <summary>"120 titles, 3 need a title"</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>Instead of an empty list.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>What the last OK did.</summary>
    [ObservableProperty]
    public partial string? Done { get; private set; }

    /// <summary>Where that is recorded.</summary>
    [ObservableProperty]
    public partial string? DoneLog { get; private set; }

    public SortColumn SortColumn { get; private set; } = SortColumn.Title;

    public bool SortDescending { get; private set; }

    /// <summary>Sorts by a column; the same column again turns the order round.</summary>
    public void SortBy(SortColumn column)
    {
        (SortColumn, SortDescending) = (column, column == SortColumn && !SortDescending);
        Show(SelectedItem?.Item.Name);
    }

    [RelayCommand(CanExecute = nameof(HasSource))]
    private Task RefreshAsync()
    {
        (Done, CoversNote) = (null, null);
        _covers.ForgetFailures();
        _tiles.Restart();
        return Pending = ReadAsync(SelectedItem?.Item.Name);
    }

    /// <param name="select">The name of the item to select afterwards.</param>
    private async Task ReadAsync(string? select)
    {
        _reading?.Cancel();
        if (Folder is not { } folder)
        {
            (_all, IsReading, _shownFolder) = ([], false, null);
            _tiles.Clear();
            Show(null);
            return;
        }
        if (folder != _shownFolder)
        {
            _tiles.Clear();
            CoversNote = null;
        }
        using var reading = _reading = new CancellationTokenSource();
        IsReading = true;
        var problem = (string?)null;
        IReadOnlyList<ItemRow> rows = [];
        try
        {
            rows = await Task.Run(() => _read(folder, reading.Token).Select(i => new ItemRow(i)).ToList(), reading.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ProcessingException e)
        {
            problem = e.Message;
        }
        if (_reading != reading)
            return; // Another folder was selected.
        (_reading, IsReading) = (null, false);
        if (folder == _shownFolder)
            _tiles.Replace(_all, rows);
        (_all, _shownFolder) = (rows, folder);
        Problem = problem;
        var untitled = rows.Count(r => r.IsUntitled);
        Status = problem is not null ? "" : string.Create(CultureInfo.CurrentCulture, $"{rows.Count(r => r.Item.State == ItemState.Titled):N0} with a title, {untitled:N0} without");
        Show(select);
    }

    partial void OnOnlyUntitledChanged(bool value) => Show(SelectedItem?.Item.Name);

    /// <summary>Fills the list. When the item to select is not in it, the one now in its place is selected.</summary>
    private void Show(string? select)
    {
        var place = Items.TakeWhile(r => r != SelectedItem).Count();
        IReadOnlyList<ItemRow> rows = [.. ItemRows.Sort(_all.Where(r => !OnlyUntitled || r.IsUntitled), SortColumn, SortDescending)];
        var selected = select is null ? null
            : rows.FirstOrDefault(r => r.Item.Name == select) ?? (rows.Count > 0 ? rows[Math.Min(place, rows.Count - 1)] : null);
        Items = rows;
        SelectedItem = selected;
        EmptyText = rows.Count > 0 || IsReading || SelectedSource is null || Problem is not null ? null
            : _all.Count == 0 ? "There are no title folders or videos directly in this folder."
            : "Everything here has a title.";
    }

    async partial void OnSelectedItemChanged(ItemRow? value) => await (PendingCover = ShowDetailsAsync(value));

    private async Task ShowDetailsAsync(ItemRow? value)
    {
        _readingDetails?.Cancel();
        _readingDetails = null;
        if (value is null || Folder is not { } folder)
        {
            (Details, Cover, CoverText, CoverNote) = (null, null, "", null);
            return;
        }
        var reading = _readingDetails = new CancellationTokenSource();
        var place = PlaceOf(folder, value.Item);
        var (details, known) = await Task.Run(() =>
        {
            var read = DetailsViewModel.Read(folder, value.Item);
            return (read, read.HasCover ? _covers.Read(read.ImdbId, place) : new KnownCover(null, false));
        });
        if (_readingDetails != reading)
            return;
        (Details, Cover, CoverText, CoverNote) = (details, known.Image, "No cover", null);
        await FetchCoverAsync(details, known, place, reading);
        // The thumbnail may have been given up before.
        if (known.Image is null && value.Tile.HasNoPicture && _readingDetails == reading && Cover is not null)
            _tiles.Reload([value]);
    }

    // ----------------------------------------------------------------------- //
    // The cover of the selected title

    /// <summary>The picture file, or null.</summary>
    [ObservableProperty]
    public partial byte[]? Cover { get; private set; }

    /// <summary>In the place of a cover that is not there.</summary>
    [ObservableProperty]
    public partial string CoverText { get; private set; } = "";

    /// <summary>Said once, when covers cannot be kept.</summary>
    [ObservableProperty]
    public partial string? CoverNote { get; private set; }

    private bool _saidNotKept;

    private const string NotKept = "MoLiM could not keep this cover, so it will load it again after a restart. Its database, library.db, cannot be written.";

    internal static CoverPlace? PlaceOf(string folder, LibraryItem item) =>
        item.State == ItemState.Titled && item.LooseFiles.Count == 0 ? new(folder, Path.Combine(folder, item.Name)) : null;

    /// <summary>Showing the selected title, with its cover; for tests and the screenshots.</summary>
    internal Task PendingCover { get; private set; } = Task.CompletedTask;

    /// <summary>Whoever goes quickly through the list does not want a request for each line.</summary>
    internal TimeSpan CoverDelay { get; init; } = TimeSpan.FromMilliseconds(300);

    private async Task FetchCoverAsync(DetailsViewModel details, KnownCover known, CoverPlace? place, CancellationTokenSource reading)
    {
        if (details.ImdbId is not { } id)
            return;
        var fetch = _covers.ShouldFetch(id, known);
        if (!fetch && known.ForFolder is null)
            return;
        await Task.Delay(CoverDelay);
        if (_readingDetails != reading)
            return;
        if (known.ForFolder is { Image: { } kept } stored && place is not null)
            await Task.Run(() => _covers.SaveInFolder(place, id, kept, stored.SavedAt));
        if (!fetch || _readingDetails != reading)
            return;
        CoverText = "Looking for the cover…";
        // It is saved also when another title is selected meanwhile.
        var fetched = await Task.Run(() => _covers.FetchAsync(id, details.IsSeries, place));
        if (_readingDetails != reading)
            return;
        (Cover, CoverText) = (fetched.Image ?? Cover, "No cover");
        if (!fetched.IsKept && !_saidNotKept)
            (CoverNote, _saidNotKept) = (NotKept, true);
    }

    // ----------------------------------------------------------------------- //
    // What can be done with the selected item

    private bool CanAnalyze => SelectedItem is { IsUntitled: true } && !IsReading && !IsProtected;

    /// <summary>What Analyze does or, when it is not available, why.</summary>
    public string AnalyzeHint => IsReading ? "The folder is still being read."
        : IsProtected ? WindowsDrive
        : SelectedItem is not { } item ? "Select a line that needs a title first."
        : item.WhyNoAnalyze ?? "Look the selected title up (F2, or Enter in the list)";

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        var analyze = new AnalyzeViewModel(Folder!, SelectedItem!.Item, _lookups, _logFolder, _time, _covers);
        InDialog(() => _desktop.ShowAnalyze(analyze));
        if (!analyze.IsApplied)
        {
            // Something may have been done all the same, when the drive went away.
            await (PendingChanges = ReadChangesAsync());
            return;
        }
        Pending = ReadAsync(analyze.NewName);
        await Pending;
        await (PendingChanges = ReadChangesAsync());
        DoneLog = analyze.LogPath;
        Done = $"\"{analyze.FoundTitle}\" has its title now.";
        await Statistics.TitlesChangedAsync();
    }

    // ----------------------------------------------------------------------- //
    // Many titles at once

    /// <summary>The pause between two lookups; the tests need none.</summary>
    internal TimeSpan Pace { get; init; } = UpdatePlanner.UsualPace;

    /// <summary>All selected lines. The list in the window tells them, because a view model cannot be bound to them.</summary>
    public IReadOnlyList<ItemRow> SelectedItems
    {
        get;
        set
        {
            field = value;
            UpdateSelectedCommand.NotifyCanExecuteChanged();
            SelectedCoversCommand.NotifyCanExecuteChanged();
        }
    } = [];

    private bool CanUpdateFolder => HasSource && !IsReading && !IsProtected;

    /// <summary>For all titles in the shown folder, also those in its groups.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateFolder))]
    private Task UpdateFolderAsync(UpdateKind kind) => UpdateIn(kind, Folder!, FolderName!);

    private Task UpdateIn(UpdateKind kind, string folder, string name) => UpdateAsync(kind, folder, LibraryContents.IsRoot(folder) ? $"All titles on the whole drive {name}" : $"All titles in {name}", cancel => UpdateScope.In(kind, folder, cancel: cancel), LibraryContents.IsRoot(folder));

    private IReadOnlyList<ItemRow> Selection => SelectedItems.Count > 1 ? SelectedItems : SelectedItem is { } one ? [one] : [];

    private bool CanUpdateSelected => !IsReading && !IsProtected && (IsGroup || (Selection.Count > 0 && Selection.All(r => r.Item.State == ItemState.Titled)));

    /// <summary>For the selected titles, or for all titles in the selected group.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateSelected))]
    private Task UpdateSelectedAsync(UpdateKind kind)
    {
        var (root, items) = (Folder!, Selection);
        if (items is [{ Item.State: ItemState.Group } group])
            return UpdateIn(kind, Path.Combine(root, group.Item.Name), $"{FolderName} › {group.Item.Name}");
        var titles = items.Select(i => Path.Combine(root, i.Item.Name)).ToList();
        return UpdateAsync(kind, root, $"{(titles.Count == 1 ? items[0].Title : $"{UpdateViewModel.Titles(titles.Count)} that you selected")} in {FolderName}", _ => new UpdateRequest(kind, root, titles));
    }

    /// <summary>For the titles in a list of the statistics.</summary>
    private Task FixListedAsync(UpdateKind kind, string root, IReadOnlyList<string> titles) =>
        UpdateAsync(kind, root, $"{UpdateViewModel.Titles(titles.Count)} from the list, in {new SourceRow(root).Name}", _ => new UpdateRequest(kind, root, titles));

    /// <summary>Gets the missing covers for all titles in the shown folder, also those in its groups.</summary>
    [RelayCommand(CanExecute = nameof(CanGetCovers))]
    private Task FolderCoversAsync() => CoversInAsync(Folder!, FolderName!);

    // It writes nothing in the folder, so it may also be on the drive of Windows.
    private bool CanGetCovers => HasSource && !IsReading;

    /// <summary>The same for the selected titles, or for all titles in the selected group.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateSelected))]
    private Task SelectedCoversAsync()
    {
        var (root, items) = (Folder!, Selection);
        if (items is [{ Item.State: ItemState.Group } group])
            return CoversInAsync(Path.Combine(root, group.Item.Name), $"{FolderName} › {group.Item.Name}");
        var titles = items.Select(i => Path.Combine(root, i.Item.Name)).ToList();
        return CoversAsync(titles.Count == 1 ? items[0].Title : $"{UpdateViewModel.Titles(titles.Count)} that you selected in {FolderName}", _ => new UpdateRequest(UpdateKind.Refresh, root, titles));
    }

    private Task CoversInAsync(string folder, string name) => CoversAsync($"All titles in {name}", cancel => UpdateScope.In(UpdateKind.Refresh, folder, cancel: cancel));

    private async Task CoversAsync(string scopeText, Func<CancellationToken, UpdateRequest> scope)
    {
        var covers = new CoversViewModel(scopeText, scope, _covers);
        InDialog(() => _desktop.ShowCovers(covers));
        await covers.Pending;
        _tiles.Reload(_all);
        // The one that is shown may have its cover now.
        if (Details?.ImdbId is { } id && Cover is null && await Task.Run(() => _covers.Read(id, null)) is { Image: { } image } && Details?.ImdbId == id)
            Cover = image;
    }

    private async Task UpdateAsync(UpdateKind kind, string root, string scopeText, Func<CancellationToken, UpdateRequest> scope, bool isWholeDrive = false)
    {
        var update = new UpdateViewModel(kind, root, scopeText, scope, _lookups, _desktop, _logFolder, _time, _covers) { Pace = Pace, IsWholeDrive = isWholeDrive };
        InDialog(() => _desktop.ShowUpdate(update));
        if (!update.HasChanged)
        {
            await (PendingChanges = ReadChangesAsync());
            return;
        }
        await (Pending = ReadAsync(SelectedItem?.Item.Name));
        await (PendingChanges = ReadChangesAsync());
        DoneLog = update.LogPath;
        Done = $"{UpdateViewModel.NameOf(kind)}: {UpdateViewModel.Titles(update.Changed)} changed.";
        await Statistics.TitlesChangedAsync();
    }

    // ----------------------------------------------------------------------- //
    // Undo

    /// <summary>The last change that can still be undone, also from before a restart, or null.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LastChangeText)), NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    public partial ChangeRow? LastChange { get; private set; }

    public string? LastChangeText => LastChange is { } last ? $"Last change: {last.Title}{(last.Run is null || last.What.Length == 0 ? "" : $" ({last.What})")}, {last.Time}" : null;

    private IReadOnlyList<ChangeRow> _changes = [];

    private async Task ReadChangesAsync()
    {
        _changes = await Task.Run(() => ChangeRow.Of(ChangeHistory.Read(_logFolder)));
        LastChange = _changes.FirstOrDefault(c => !c.IsUndone);
    }

    private bool CanUndo => LastChange is not null;

    /// <summary>Shows what undoing the last change would do, with the other recent changes to choose from, and asks.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        var undo = new UndoViewModel(_changes, LastChange!, _time, _covers.IsOurs);
        InDialog(() => _desktop.ShowUndo(undo));
        await (PendingChanges = ReadChangesAsync());
        if (undo.UndoneRun is { } run)
        {
            await (Pending = ReadAsync(SelectedItem?.Item.Name));
            DoneLog = run.Count > 0 ? run[0].Title.Change.LogPath : null;
            var problems = run.Where(t => t.Problem is not null).Select(t => $"{t.Title.Change.Title}: {t.Problem}").ToList();
            Done = $"Undone: {UpdateViewModel.Titles(run.Count - problems.Count)} are as before.{(problems.Count > 0 ? $"\nNot undone:\n{ProblemText.Of(problems)}" : "")}";
            await Statistics.TitlesChangedAsync();
            return;
        }
        if (undo.Undone is not { } plan)
            return;
        var isShown = await GoToAsync(plan.Change.Root, plan.Change.OldName);
        DoneLog = plan.Change.LogPath;
        Done = $"Undone: \"{plan.Change.OldName}\" has its old {(plan.Change.IsRenamed ? "name" : "text file")} again{(isShown ? "" : $", in {plan.Change.Root}")}.{string.Concat(plan.Notes.Select(n => "\n" + n))}";
        await Statistics.TitlesChangedAsync();
    }

    // ----------------------------------------------------------------------- //

    [RelayCommand(CanExecute = nameof(HasSource))]
    private void OpenFolder()
    {
        var folder = SelectedItem is { Item: { LooseFiles.Count: 0, Name: var name } } ? Path.Combine(Folder!, name) : Folder!;
        // Only a folder: opening a file would start it.
        if (Directory.Exists(folder))
            _desktop.OpenFolder(folder);
        else
            Problem = $"The folder is no longer there: {folder}";
    }

    private bool IsGroup => SelectedItem?.Item.State == ItemState.Group;

    [RelayCommand(CanExecute = nameof(IsGroup))]
    private void AddAsSource() => Add(Path.Combine(Folder!, SelectedItem!.Item.Name));

    // ----------------------------------------------------------------------- //
    // The API keys

    internal const string NeedsKeys = "MoLiM needs both API keys to look titles up. Close this and choose API keys, below the source folders.";

    /// <summary>What a new user has to know, or null when both keys are there.</summary>
    [ObservableProperty]
    public partial string? KeysHint { get; private set; }

    public bool CanSetKeys => _lookups.Keys is not null;

    private void ReadKeys()
    {
        if (_lookups.Keys is not { } source)
            return;
        var keys = source.LoadWithOrigins(out _, out _, out var problem);
        KeysHint = (keys.Omdb.Length > 0, keys.Tmdb.Length > 0) switch
        {
            (true, true) => null,
            (false, false) => "To look titles up, MoLiM needs two free keys, from OMDb and TMDb. Everything else works without them.",
            (var omdb, _) => $"To look titles up, MoLiM still needs a free key from {(omdb ? "TMDb" : "OMDb")}.",
        };
        if (KeysHint is not null && problem is not null)
            KeysHint = problem;
    }

    [RelayCommand(CanExecute = nameof(CanSetKeys))]
    private void SetKeys()
    {
        _desktop.ShowKeys(new KeysViewModel(_lookups.Keys!, _desktop));
        ReadKeys();
        CoversNote = null;
        _tiles.Restart();
        _tiles.Reload(_all);
    }

    // ----------------------------------------------------------------------- //

    /// <summary>"Version 1.0.0"</summary>
    public string Version { get; init; } = "";

    [ObservableProperty]
    public partial bool IsDark { get; set; }

    partial void OnIsDarkChanged(bool value)
    {
        if (_starting)
            return;
        _desktop.UseTheme(value);
        Save();
    }
}
