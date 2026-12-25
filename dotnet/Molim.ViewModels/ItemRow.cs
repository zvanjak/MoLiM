using System.Globalization;
using Molim.Processing;

namespace Molim.ViewModels;

/// <summary>A line in the list of contents.</summary>
public sealed class ItemRow(LibraryItem item)
{
    public LibraryItem Item { get; } = item;

    public string Title => Item.Title;
    public string Year => Item.Year?.ToString(CultureInfo.InvariantCulture) ?? "";
    public string Rating => Item.Rating?.ToString("0.0", CultureInfo.InvariantCulture) ?? "";
    public string Genres => Item.Genres;

    public string Kind => Item.State switch
    {
        ItemState.Group => "Folder",
        ItemState.Titled => Item.IsSeries ? "Series" : "Movie",
        _ => Item.LooseFiles.Count > 0 ? "Loose file" : "",
    };

    /// <summary>Empty when nothing needs to be done.</summary>
    public string Status => Item.State switch
    {
        ItemState.Untitled => "Needs a title",
        ItemState.Group => "Holds titles",
        ItemState.Blocked => "In the way",
        _ => "",
    };

    public bool IsUntitled => Item.State == ItemState.Untitled;

    /// <summary>What a screen reader says for the line.</summary>
    public override string ToString() => string.Join(", ", new[] { Title, Year, Status.Length > 0 ? Status : $"{Kind}, rating {Rating}" }.Where(t => t.Length > 0));
}

public enum SortColumn
{
    Status,
    Title,
    Year,
    Rating,
    Genres,
    Kind,
}

internal static class ItemRows
{
    private static readonly StringComparer Text = StringComparer.CurrentCultureIgnoreCase;

    /// <summary>Unknown values are always last, and equal ones are by title.</summary>
    public static IEnumerable<ItemRow> Sort(IEnumerable<ItemRow> rows, SortColumn column, bool descending)
    {
        IOrderedEnumerable<ItemRow> By<T>(Func<ItemRow, T> key, Func<ItemRow, bool> unknown, IComparer<T>? comparer = null)
        {
            var known = rows.OrderBy(unknown);
            return descending ? known.ThenByDescending(key, comparer) : known.ThenBy(key, comparer);
        }
        var sorted = column switch
        {
            SortColumn.Year => By(r => r.Item.Year, r => r.Item.Year is null),
            SortColumn.Rating => By(r => r.Item.Rating, r => r.Item.Rating is null),
            SortColumn.Genres => By(r => r.Genres, r => r.Genres.Length == 0, Text),
            SortColumn.Kind => By(r => r.Kind, r => r.Kind.Length == 0, Text),
            SortColumn.Status => By(r => r.Status, r => r.Status.Length == 0, Text),
            _ => By(r => r.Title, _ => false, Text),
        };
        return sorted.ThenBy(r => r.Title, Text).ThenBy(r => r.Item.Name, StringComparer.Ordinal);
    }
}
