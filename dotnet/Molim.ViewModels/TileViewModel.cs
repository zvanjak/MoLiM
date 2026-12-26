using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Molim.Processing;

namespace Molim.ViewModels;

/// <summary>What the thumbnail view shows for a line of the list: the cover and two lines of text.</summary>
public sealed partial class TileViewModel : ObservableObject
{
    private readonly LibraryItem _item;

    internal TileViewModel(LibraryItem item)
    {
        _item = item;
        // From the name of the folder until its text file is read.
        (Genres, Line) = Texts(item, null);
    }

    public string Title => _item.Title;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Hint))]
    public partial string Genres { get; private set; }

    /// <summary>"1995 · 112 min · ★ 8.3", without what is not known.</summary>
    [ObservableProperty]
    public partial string Line { get; private set; }

    /// <summary>The picture as the window made it, or null.</summary>
    [ObservableProperty]
    public partial object? Picture { get; internal set; }

    /// <summary>There is no cover, so the title stands in its place. Not yet true while nobody has looked.</summary>
    [ObservableProperty]
    public partial bool HasNoPicture { get; internal set; }

    /// <summary>The title, and the genres in full.</summary>
    public string Hint => _item.State == ItemState.Titled && Genres.Length > 0 ? $"{Title}\n{Genres}" : Title;

    // For the loader, under its lock.
    internal bool IsLoaded { get; set; }
    internal bool IsBusy { get; set; }

    /// <summary>Goes up when what was read may be old.</summary>
    internal int Version { get; set; }

    /// <summary>Goes up each time the tile leaves the screen.</summary>
    internal int Visit { get; set; }

    internal long LastShown { get; set; }
    internal TileContent? Missing { get; set; }

    internal void Set(TileContent content)
    {
        (Genres, Line) = Texts(_item, content.Details);
        // An old picture stays until there is another one or it is known that there is none.
        (Picture, HasNoPicture) = (content.Picture, content.Picture is null);
    }

    /// <summary>Shows what the same title showed before the folder was read again, until it is loaded anew.</summary>
    internal void TakeFrom(TileViewModel old) => (Genres, Line, Picture, HasNoPicture, LastShown) = (old.Genres, old.Line, old.Picture, old.HasNoPicture, old.LastShown);

    /// <summary>The text file says it best; the name of the folder fills the gaps.</summary>
    internal static (string Genres, string Line) Texts(LibraryItem item, DetailsViewModel? details)
    {
        if (item.State != ItemState.Titled)
            return ("", "");
        var genres = details?.Genres is { Length: > 0 } all ? all : item.Genres.Trim().TrimEnd(',');
        var year = details?.Year ?? item.Year;
        var rating = details?.Rating ?? item.Rating;
        string?[] parts =
        [
            year > 0 ? year.Value.ToString(CultureInfo.InvariantCulture) : null,
            details?.Runtime > 0 ? $"{details.Runtime.Value.ToString(CultureInfo.InvariantCulture)} min" : null,
            rating > 0 ? $"★ {rating.Value.ToString("0.0", CultureInfo.InvariantCulture)}" : null,
        ];
        return (genres, string.Join(" · ", parts.Where(p => p is not null)));
    }
}

/// <summary>What was read for a tile.</summary>
/// <param name="Known">What there is of the cover, and whether something has to be done for it.</param>
internal sealed record TileContent(DetailsViewModel Details, KnownCover Known, CoverPlace? Place, bool ShouldFetch, object? Picture);
