using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Reports;

namespace Molim.ViewModels;

/// <summary>A column of a table in the window.</summary>
/// <param name="Name">The column of the report that it shows.</param>
/// <param name="Width">In pixels, or a share of the free space when <paramref name="IsShare"/>.</param>
/// <param name="Format">For a number; without it the value as it is.</param>
/// <param name="Part">What to show of the title folder that the line is about, in place of the value.</param>
public sealed record ShownColumn(string Name, string Header, double Width, bool IsShare = false, string? Format = null, bool IsRight = false, PathPart Part = PathPart.None);

public enum PathPart
{
    None,

    /// <summary>The name of the folder.</summary>
    Name,

    /// <summary>The end of the path of the folder that it is in.</summary>
    Parent,
}

/// <summary>A line of a table.</summary>
public sealed class TableRow(object?[] values, IReadOnlyList<string> cells, IReadOnlyList<string> hints, string? folder)
{
    /// <summary>All values of the report, also those without a column.</summary>
    public object?[] Values { get; } = values;

    public IReadOnlyList<string> Cells { get; } = cells;

    /// <summary>The same with whole paths.</summary>
    public IReadOnlyList<string> Hints { get; } = hints;

    /// <summary>The title folder that the line is about, or null.</summary>
    public string? Folder { get; } = folder;

    /// <summary>What a screen reader says for the line.</summary>
    public override string ToString() => string.Join(", ", Cells.Where(c => c.Length > 0));
}

/// <summary>A report as a table that can be sorted, filtered, saved, and opened by line.</summary>
public sealed partial class TableViewModel(string name, IReadOnlyList<ShownColumn> columns, string emptyText, Func<string, Task>? open = null) : ObservableObject
{
    private static readonly StringComparer Words = StringComparer.CurrentCultureIgnoreCase;
    private IReadOnlyList<TableRow> _all = [];

    /// <summary>"Directors"; also the name of the file when it is saved.</summary>
    public string Name { get; } = name;

    public IReadOnlyList<ShownColumn> Columns { get; } = columns;

    /// <summary>Null before the first <see cref="Load"/>.</summary>
    [ObservableProperty]
    public partial Table? Table { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Shown))]
    public partial IReadOnlyList<TableRow> Rows { get; private set; } = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial TableRow? SelectedRow { get; set; }

    /// <summary>Only lines with this in the filtered column.</summary>
    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    /// <summary>Instead of an empty table.</summary>
    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    /// <summary>"120" or, with a filter, "3 of 120".</summary>
    public string Shown => Rows.Count == _all.Count ? Count(_all.Count) : $"{Count(Rows.Count)} of {Count(_all.Count)}";

    /// <summary>All lines, whatever the filter.</summary>
    public int Total => _all.Count;

    /// <summary>The report's column that the filter looks at.</summary>
    public string FilterColumn { get; init; } = "";

    /// <summary>The report's column by which the lines are sorted; null for the order of the report.</summary>
    public string? SortedBy { get; private set; }

    public bool IsDescending { get; private set; }

    /// <summary>Makes the lines; can run in the background.</summary>
    internal static IReadOnlyList<TableRow> Make(Table table, IReadOnlyList<ShownColumn> columns)
    {
        var places = columns.Select(c => (c.Format, c.Part, Index: Place(table, c.Name))).ToArray();
        return [.. table.Rows.Select((values, i) =>
        {
            var folder = table.RowFolders?[i];
            string[] hints = [.. places.Select(p => (p.Part, folder) switch
            {
                (PathPart.Name, { } f) => Path.GetFileName(f),
                (PathPart.Parent, { } f) => Path.GetDirectoryName(f) ?? f,
                _ => Text(values[p.Index], p.Format),
            })];
            return new TableRow(values, [.. hints.Select((h, c) => places[c].Part == PathPart.Parent ? End(h) : h)], hints, folder);
        })];

        // The start is the same in most lines, and the end says which folder it is.
        static string End(string path) => path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries) is { Length: > 2 } parts ? $"{parts[^2]} › {parts[^1]}" : path;
    }

    internal void Load(Table table) => Load(table, Make(table, Columns));

    internal void Load(Table table, IReadOnlyList<TableRow> rows)
    {
        _all = rows;
        Table = table;
        Show();
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(Shown));
    }

    /// <summary>Sorts by a column; the same column again turns the order round. Numbers start with the largest.</summary>
    public void SortBy(string column)
    {
        var isNumber = _all.Any(r => r.Values[Place(Table!, column)] is int or long or double);
        IsDescending = column == SortedBy ? !IsDescending : isNumber && column != "rank";
        SortedBy = column;
        Show();
    }

    partial void OnFilterChanged(string value) => Show();

    private void Show()
    {
        var selected = SelectedRow;
        IEnumerable<TableRow> rows = _all;
        if (Filter.Trim() is { Length: > 0 } filter && Table is not null)
        {
            var place = Place(Table, FilterColumn);
            rows = rows.Where(r => NameSearch.Contains(r.Values[place] as string ?? "", filter));
        }
        if (SortedBy is not null && Table is not null)
        {
            var place = Place(Table, SortedBy);
            // Unknown values are always last; equal ones stay in the order of the report.
            var known = rows.OrderBy(r => r.Values[place] is null or "");
            rows = IsDescending ? known.ThenByDescending(r => r.Values[place], ValueOrder.Instance) : known.ThenBy(r => r.Values[place], ValueOrder.Instance);
        }
        Rows = [.. rows];
        SelectedRow = selected is null ? null : Rows.FirstOrDefault(r => r == selected)
            ?? Rows.FirstOrDefault(r => r.Folder is not null ? r.Folder == selected.Folder : FilterColumn.Length > 0 && Equals(r.Values[Place(Table!, FilterColumn)], selected.Values[Place(Table!, FilterColumn)]));
        EmptyText = Rows.Count > 0 || Table is null ? null : _all.Count > 0 ? "Nothing here has that in its name." : emptyText;
    }

    private bool CanOpen => open is not null && SelectedRow?.Folder is not null;

    /// <summary>Shows the title of the selected line in the Folders view.</summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private Task OpenAsync() => open!(SelectedRow!.Folder!);

    /// <summary>The lines as they are now, sorted and filtered, with all columns of the report.</summary>
    internal string ToCsv(CultureInfo culture) => (Table! with { Rows = [.. Rows.Select(r => r.Values)], RowFolders = null }).ToCsv(culture);

    private static int Place(Table table, string column) => table.Columns.Index().First(c => c.Item.Name == column).Index;

    private static string Count(int count) => count.ToString("N0", CultureInfo.CurrentCulture);

    // Ratings have a point everywhere, as in the names of the folders; counts and sizes are in the user's own way.
    private static string Text(object? value, string? format) => value switch
    {
        null => "",
        IFormattable number when format is not null => number.ToString(format, format.StartsWith('N') ? CultureInfo.CurrentCulture : CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    private sealed class ValueOrder : IComparer<object?>
    {
        public static readonly ValueOrder Instance = new();

        public int Compare(object? a, object? b) => (a, b) switch
        {
            (string x, string y) => Words.Compare(x, y),
            (IConvertible x, IConvertible y) => x.ToDouble(CultureInfo.InvariantCulture).CompareTo(y.ToDouble(CultureInfo.InvariantCulture)),
            _ => 0,
        };
    }
}

/// <summary>Finds a part of a name in any letter case, and without its marks: "zarko" finds "Žarko" and "durda" finds "Đurđa".</summary>
internal static class NameSearch
{
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    public static bool Contains(string name, string part) =>
        Compare.IndexOf(Plain(name), Plain(part), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    // For Unicode these are letters of their own, and not a D with a mark.
    private static string Plain(string text) => text.Replace('đ', 'd').Replace('Đ', 'D');
}
