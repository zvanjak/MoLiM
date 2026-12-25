using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Processing;
using Molim.Reports;
using Molim.Store;

namespace Molim.ViewModels;

/// <summary>One of a few things to choose from.</summary>
public sealed record Choice<T>(T Value, string Name)
{
    public override string ToString() => Name;
}

/// <summary>What a page counts: the chosen titles, each only with its places in the chosen folders, and what needs a look there.</summary>
internal sealed record Selection(IReadOnlyList<LibraryTitle> Titles, IReadOnlyList<Finding> Findings);

/// <summary>A page of the statistics.</summary>
public abstract class StatisticsPage(string name) : ObservableObject
{
    public string Name { get; } = name;

    /// <summary>The numbers are from before the last change of the selection.</summary>
    internal bool IsStale { get; set; } = true;

    /// <summary>Counts in the background.</summary>
    /// <returns>Shows the result; runs in the window's thread.</returns>
    internal abstract Action Count(Selection selection);

    public override string ToString() => Name;
}

// --------------------------------------------------------------------------- //

/// <param name="Fraction">Of the longest bar, from 0 to 1.</param>
/// <param name="Hint">"Drama: 120 titles, 24%, average 7.1"</param>
public sealed record Bar(string Label, string Value, double Fraction, string Hint)
{
    /// <summary>What a screen reader says.</summary>
    public override string ToString() => Hint;
}

/// <summary>A big number.</summary>
public sealed record Tile(string Name, string Value);

public sealed partial class OverviewViewModel() : StatisticsPage("Overview")
{
    [ObservableProperty]
    public partial IReadOnlyList<Tile> Tiles { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Bar> Ratings { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Bar> Decades { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Bar> Genres { get; private set; } = [];

    /// <summary>The same numbers, for saving.</summary>
    public TableViewModel RatingsTable { get; } = new("Ratings", [], "");

    public TableViewModel DecadesTable { get; } = new("Decades", [], "");

    public TableViewModel GenresTable { get; } = new("Genres", [], "");

    internal override Action Count(Selection selection)
    {
        var titles = selection.Titles;
        var total = LibraryReports.Ratings(titles).Total!;
        string[] bands = ["9.0 or more", "8.0 to 8.9", "7.0 to 7.9", "6.0 to 6.9", "below 6.0", "no rating"];
        var ratings = new Table("Titles by rating", [new("rating"), new("titles")], [.. bands.Select((b, i) => new[] { b, total[i + 1] })]);
        var decades = LibraryReports.Decades(titles);
        var genres = LibraryReports.Genres(titles);
        var movies = titles.Count(t => t.Kind == TitleKind.Movie);
        var untitled = selection.Findings.Count(f => f.Kind == FindingKind.NoTitle);
        Tile[] tiles =
        [
            new("titles", Number(titles.Count)), new("movies", Number(movies)), new("series", Number(titles.Count - movies)),
            new("average rating", titles.Average(t => t.Rating)?.ToString("0.0", CultureInfo.InvariantCulture) ?? "–"), new("without a proper title", Number(untitled)),
        ];
        var (ratingBars, decadeBars, genreBars) = (Bars(ratings, 1), Bars(decades, 3), Bars(genres, 1, average: 2));
        return () =>
        {
            (Tiles, Ratings, Decades, Genres) = (tiles, ratingBars, decadeBars, genreBars);
            RatingsTable.Load(ratings);
            DecadesTable.Load(decades);
            GenresTable.Load(genres);
        };

        IReadOnlyList<Bar> Bars(Table table, int value, int? average = null)
        {
            var most = table.Rows.Select(r => (int)r[value]!).DefaultIfEmpty().Max();
            return [.. table.Rows.Select(r =>
            {
                var (label, count) = ((string)r[0]!, (int)r[value]!);
                var hint = string.Create(CultureInfo.CurrentCulture, $"{label}: {count:N0} {(count == 1 ? "title" : "titles")}, {(double)count / Math.Max(1, titles.Count):P0}")
                    + (average is { } a && r[a] is double rating ? $", average rating {rating.ToString("0.0", CultureInfo.InvariantCulture)}" : "");
                return new Bar(label, Number(count), most == 0 ? 0 : (double)count / most, hint);
            })];
        }
    }

    private static string Number(int number) => number.ToString("N0", CultureInfo.CurrentCulture);
}

// --------------------------------------------------------------------------- //

/// <summary>Directors or actors, compared by their titles, and the titles of the selected one.</summary>
public sealed partial class PeopleViewModel : StatisticsPage
{
    private readonly bool _actors;
    private readonly Action<StatisticsPage> _changed;
    private IReadOnlyList<LibraryTitle> _titles = [];

    internal PeopleViewModel(bool actors, Action<StatisticsPage> changed, Func<string, Task> open) : base(actors ? "Actors" : "Directors")
    {
        (_actors, _changed) = (actors, changed);
        (Average, Least) = (Averages[0], Leasts[2]);
        People = new(Name, [new("rank", "#", 52), new("name", "Name", 1, IsShare: true), new("average", "Average", 74, Format: "0.00"), new("titles", "Titles", 62, Format: "N0")],
            $"No {Name.ToLowerInvariant()} have that many titles rated 5 or more. Try a smaller number of titles.") { FilterColumn = "name" };
        Titles = new("Titles", [new("rating", "Rating", 64, Format: "0.0"), new("title", "Title", 1, IsShare: true), new("year", "Year", 54), new("kind", "Kind", 64)], "", open);
        People.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TableViewModel.SelectedRow))
                ShowTitles();
        };
    }

    public IReadOnlyList<Choice<int?>> Averages { get; } = [new(10, "Best 10"), new(null, "All titles")];

    public IReadOnlyList<Choice<int>> Leasts { get; } = [.. new[] { 1, 2, 3, 5, 10, 20 }.Select(n => new Choice<int>(n, n.ToString(CultureInfo.InvariantCulture)))];

    /// <summary>The average of the best 10 titles, or of all.</summary>
    [ObservableProperty]
    public partial Choice<int?> Average { get; set; }

    /// <summary>People with fewer titles are left out.</summary>
    [ObservableProperty]
    public partial Choice<int> Least { get; set; }

    public TableViewModel People { get; }

    public TableViewModel Titles { get; }

    /// <summary>The selected person, or null.</summary>
    [ObservableProperty]
    public partial string? Selected { get; private set; }

    /// <summary>"actors"</summary>
    public string Unit => Name.ToLowerInvariant();

    public string Note => _actors ? "Titles rated 5 or more count, and only the leading parts." : "Titles rated 5 or more count. Series have no directors in their files.";

    partial void OnAverageChanged(Choice<int?> oldValue, Choice<int?> newValue) => Changed(newValue, () => Average = oldValue);

    partial void OnLeastChanged(Choice<int> oldValue, Choice<int> newValue) => Changed(newValue, () => Least = oldValue);

    private void Changed(object? value, Action undo)
    {
        // A list in the window clears its selection with Ctrl and a click.
        if (value is null)
            undo();
        else if (People is not null)
            _changed(this);
    }

    internal override Action Count(Selection selection)
    {
        var table = LibraryReports.People(selection.Titles, _actors, null, Average.Value, Least.Value);
        var rows = TableViewModel.Make(table, People.Columns);
        return () =>
        {
            _titles = selection.Titles;
            People.Load(table, rows);
            ShowTitles();
        };
    }

    private void ShowTitles()
    {
        Selected = People.SelectedRow?.Values[1] as string;
        if (Selected is not null)
            Titles.Load(LibraryReports.TitlesOf(_titles, _actors, Selected));
    }
}

// --------------------------------------------------------------------------- //

/// <summary>The sizes of the title folders. They are measured only when the user asks.</summary>
public sealed partial class SizesViewModel : StatisticsPage
{
    private IReadOnlyList<string> _folders = [];
    private CancellationTokenSource? _measuring;

    internal SizesViewModel(Func<string, Task> open) : base("Sizes")
    {
        ShownColumn size = new("GB", "GB", 90, Format: "N2", IsRight: true);
        Lists =
        [
            new("Title folders", [size, new("files", "Files", 64, Format: "N0", IsRight: true), new("files of 1 GB or more", "Over 1 GB", 84, Format: "N0", IsRight: true), new("folder", "Title folder", 1, IsShare: true, Part: PathPart.Name), new("folder", "In", 0.7, IsShare: true, Part: PathPart.Parent)], "There are no title folders here.", open),
            new("Files over 1 GB", [size, new("file", "File", 1, IsShare: true), new("folder", "Title folder", 1, IsShare: true, Part: PathPart.Name), new("folder", "In", 0.7, IsShare: true, Part: PathPart.Parent)], "No file has 1 GB or more.", open),
        ];
        List = Lists[0];
    }

    public IReadOnlyList<TableViewModel> Lists { get; }

    [ObservableProperty]
    public partial TableViewModel List { get; set; }

    partial void OnListChanged(TableViewModel oldValue, TableViewModel newValue)
    {
        if (newValue is null)
            List = oldValue;
    }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(MeasureCommand), nameof(CancelCommand))]
    public partial bool IsMeasuring { get; private set; }

    [ObservableProperty]
    public partial bool IsMeasured { get; private set; }

    /// <summary>"120 of 4,000 folders"</summary>
    [ObservableProperty]
    public partial string? Progress { get; private set; }

    /// <summary>"4,000 folders, 12,300.50 GB"</summary>
    [ObservableProperty]
    public partial string? Summary { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal override Action Count(Selection selection)
    {
        IReadOnlyList<string> folders = [.. selection.Titles.SelectMany(t => t.Folders)];
        return () =>
        {
            // The sizes of another selection would mislead.
            _measuring?.Cancel();
            _folders = folders;
            (IsMeasured, Summary, Problem) = (false, null, null);
            MeasureCommand.NotifyCanExecuteChanged();
        };
    }

    private bool CanMeasure => !IsMeasuring && _folders.Count > 0;

    [RelayCommand(CanExecute = nameof(CanMeasure))]
    private Task MeasureAsync() => Pending = RunAsync();

    private async Task RunAsync()
    {
        using var measuring = _measuring = new CancellationTokenSource();
        (IsMeasuring, IsMeasured, Summary, Problem, Progress) = (true, false, null, null, "Starting…");
        var folders = _folders;
        var unread = new List<string>();
        var progress = new Progress<int>(n => Progress = string.Create(CultureInfo.CurrentCulture, $"{n:N0} of {folders.Count:N0} folders"));
        try
        {
            var (sizes, files) = await Task.Run(() => DiskReports.Measure(folders, unread.Add, n =>
            {
                if (n % 20 == 0)
                    ((IProgress<int>)progress).Report(n);
            }, measuring.Token), measuring.Token);
            if (measuring.IsCancellationRequested)
                return;
            Lists[0].Load(sizes);
            Lists[1].Load(files);
            Summary = string.Create(CultureInfo.CurrentCulture, $"{sizes.Rows.Count:N0} folders, {(double)sizes.Total![0]!:N2} GB");
            Problem = ProblemText.Of(unread);
            IsMeasured = true;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            (_measuring, IsMeasuring, Progress) = (null, false, null);
        }
    }

    [RelayCommand(CanExecute = nameof(IsMeasuring))]
    private void Cancel() => _measuring?.Cancel();
}

// --------------------------------------------------------------------------- //

/// <summary>What needs a look. MoLiM only lists it here and changes nothing.</summary>
public sealed partial class ToFixViewModel : StatisticsPage
{
    private readonly Func<UpdateKind, string, IReadOnlyList<string>, Task>? _fix;

    internal ToFixViewModel(Func<string, Task> open, Func<UpdateKind, string, IReadOnlyList<string>, Task>? fix = null) : base("To fix")
    {
        _fix = fix;
        ShownColumn folder = new("folder", "In", 0.7, IsShare: true, Part: PathPart.Parent);
        Lists =
        [
            new("Without a title", [new("title folder", "Name", 1, IsShare: true), new("reason", "What is missing", 120), folder], "Everything has a title and its data.", open),
            new("Missing data", [new("title", "Title", 1, IsShare: true), new("year", "Year", 54), new("missing", "What is missing", 0.8, IsShare: true), folder], "Nothing is missing in the text files.", open),
            new("Wrong prefix", [new("title folder", "Name", 1, IsShare: true), new("rating", "Rating", 64, Format: "0.0"), new("prefix", "Prefix", 64), new("should be", "Should be", 84), folder], "Every prefix fits its rating.", open),
        ];
        List = Lists[0];
    }

    public IReadOnlyList<TableViewModel> Lists { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FixText), nameof(FixHint), nameof(OffersFix)), NotifyCanExecuteChangedFor(nameof(FixCommand))]
    public partial TableViewModel List { get; set; }

    /// <summary>The one folder that the lists are about, or null for several sources.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FixHint)), NotifyCanExecuteChangedFor(nameof(FixCommand))]
    public partial string? Root { get; internal set; }

    private UpdateKind Fixes => List == Lists[2] ? UpdateKind.Prefixes : UpdateKind.Ids;

    /// <summary>"Fix the prefixes…"</summary>
    public string FixText => Fixes == UpdateKind.Prefixes ? "_Fix the prefixes…" : "_Find the IMDb ids…";

    /// <summary>Not for folders that still need a title.</summary>
    public bool OffersFix => Fixable.Count > 0;

    public string FixHint => !OffersFix ? "Double-click a line to open it in Folders."
        : Root is null ? "Choose one source folder at the top to fix what is in it. Double-click a line to open it in Folders."
        : "First shows what would change. Double-click a line to open it in Folders.";

    // What needs a title is for Analyze, one by one.
    private List<string> Fixable => [.. List.Rows.Select(r => r.Folder).OfType<string>().Where(f => LibraryPlanner.IsProcessed(Path.GetFileName(f)))];

    private bool CanFix => OffersFix && _fix is not null && Root is not null;

    [RelayCommand(CanExecute = nameof(CanFix))]
    private Task FixAsync() => _fix!(Fixes, Root!, Fixable);

    partial void OnListChanged(TableViewModel oldValue, TableViewModel newValue)
    {
        if (newValue is null)
            List = oldValue;
    }

    internal override Action Count(Selection selection)
    {
        Table[] tables = [LibraryScan.WithoutData(selection.Findings), LibraryReports.Missing(selection.Titles), LibraryScan.WrongPrefixes(selection.Findings)];
        var rows = tables.Select((t, i) => TableViewModel.Make(t, Lists[i].Columns)).ToList();
        return () =>
        {
            foreach (var (i, list) in Lists.Index())
                list.Load(tables[i], rows[i]);
            OnPropertyChanged(nameof(OffersFix));
            OnPropertyChanged(nameof(FixHint));
            FixCommand.NotifyCanExecuteChanged();
        };
    }
}

internal static class ProblemText
{
    private const int Most = 200;

    /// <summary>The lines as one text, or null. A drive that went away can give thousands.</summary>
    public static string? Of(IReadOnlyCollection<string> lines) => lines.Count == 0 ? null
        : string.Join("\n", lines.Take(Most)) + (lines.Count > Most ? string.Create(CultureInfo.CurrentCulture, $"\n… and {lines.Count - Most:N0} more") : "");
}
