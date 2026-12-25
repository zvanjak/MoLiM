using System.Globalization;
using Molim.Core;
using Molim.Processing;
using Molim.Store;

namespace Molim.Reports;

/// <summary>What to look for. All that is given must match; a null matches everything.</summary>
public sealed record SearchQuery
{
    /// <summary>Parts of names, in any letter case. Every one of them must be found.</summary>
    public IReadOnlyList<string> Directors { get; init; } = [];

    /// <summary>Parts of names in the whole cast.</summary>
    public IReadOnlyList<string> Actors { get; init; } = [];

    public IReadOnlyList<string> Genres { get; init; } = [];
    public string? Title { get; init; }
    public double? MinRating { get; init; }
    public int? FromYear { get; init; }
    public int? ToYear { get; init; }
}

/// <summary>The statistics and the search. They work on titles in memory and touch no file.</summary>
public static class LibraryReports
{
    /// <summary>Titles rated lower do not count for a director or an actor, as in the Python version.</summary>
    public const double LowestCounted = 5.0;

    // The Python version looks for an actor in the first 300 characters of the cast, which leaves out small parts.
    private const int LeadingCast = 300;

    /// <summary>The titles in some folders, each only with its places there.</summary>
    /// <param name="folders">Null for every folder.</param>
    /// <param name="removed">Also titles that are no longer on the disk.</param>
    public static IReadOnlyList<LibraryTitle> Select(
        IEnumerable<LibraryTitle> titles, TitleKind? kind = null, IReadOnlyCollection<string>? folders = null, bool removed = false) =>
        [.. titles.Where(t => kind is null || t.Kind == kind)
            .Select(t => folders is null ? t : t with { Folders = [.. t.Folders.Where(f => folders.Any(o => IsInside(f, o)))] })
            .Where(t => t.Folders.Count > 0 || (removed && folders is null))];

    /// <summary>How many titles of each rating are in each folder.</summary>
    public static Table Ratings(IReadOnlyList<LibraryTitle> titles)
    {
        object?[] Row(string name, IReadOnlyCollection<LibraryTitle> group)
        {
            int Count(double from, double below) => group.Count(t => t.Rating >= from && t.Rating < below);
            return [name, Count(9, 11), Count(8, 9), Count(7, 8), Count(6, 7), Count(0, 6), group.Count(t => t.Rating is null), group.Count(t => t.ImdbId is null), group.Count];
        }

        var rows = titles.SelectMany(t => t.Folders.Select(f => (Parent: ParentOf(f), Title: t)))
            .GroupBy(p => p.Parent, LibraryFolder.Names).OrderBy(g => g.Key, LibraryFolder.Names)
            .Select(g => Row(g.Key, [.. g.Select(p => p.Title)])).ToList();
        return new("Ratings by folder. A title in several folders counts in each, and once in the total.",
            [new("folder"), new("9+"), new("8+"), new("7+"), new("6+"), new("below 6"), new("no rating"), new("no IMDb id"), new("titles")],
            rows, Row("TOTAL", titles));
    }

    /// <summary>How many titles have each genre, and their average rating. A title counts in each of its genres.</summary>
    public static Table Genres(IReadOnlyList<LibraryTitle> titles) =>
        new("Titles by genre. A title counts in each of its genres.", [new("genre"), new("titles"), new("average")],
            [.. titles.SelectMany(t => t.Genres.Select(g => (Genre: g, t.Rating))).GroupBy(p => p.Genre, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new object?[] { g.Key, g.Count(), g.Average(p => p.Rating) is { } average ? Rounded(average) : null })]);

    /// <summary>
    /// The title folders whose prefix does not fit the rating in their name. Python's folderUnderscoreStatistics
    /// reports the same, but not a rating below 6 without "zzz_".
    /// </summary>
    internal static Table Prefixes(IEnumerable<string> titleFolders)
    {
        var wrong = titleFolders.Select(f => (Folder: f, Name: Path.GetFileName(f))).Select(f => (f.Folder, f.Name, Rating: RatingIn(f.Name), Prefix: FolderNames.SavedPrefix(f.Name)))
            .Where(f => HasWrongPrefix(f.Name)).ToList();
        return new("Title folders whose prefix does not fit the rating", [new("folder"), new("title folder", 80), new("rating"), new("prefix"), new("should be")],
            [.. wrong.Select(f => new object?[] { ParentOf(f.Folder), f.Name, f.Rating, Shown(f.Prefix), f.Rating is { } r ? Shown(FolderNames.RatingPrefix(r)) : "no rating in the name" })])
        {
            RowFolders = [.. wrong.Select(f => f.Folder)],
        };
        static string Shown(string prefix) => prefix.Length > 0 ? prefix : "none";
    }

    internal static bool HasWrongPrefix(string name) => RatingIn(name) is not { } rating || FolderNames.SavedPrefix(name) != FolderNames.RatingPrefix(rating);

    private static double? RatingIn(string name)
    {
        try
        {
            return name.Contains("IMDB-", StringComparison.Ordinal) && FolderNames.SavedRating(name) is var rating && rating is >= 0 and <= 10 ? rating : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>How many titles are from each decade, also from those between with none.</summary>
    public static Table Decades(IReadOnlyList<LibraryTitle> titles)
    {
        object?[] Row(string name, Func<LibraryTitle, bool> belongs)
        {
            int Count(TitleKind kind) => titles.Count(t => t.Kind == kind && belongs(t));
            return [name, Count(TitleKind.Movie), Count(TitleKind.Series), titles.Count(belongs)];
        }

        var rows = new List<object?[]>();
        var decades = titles.Select(t => t.Year).OfType<int>().Where(IsYear).Select(y => y / 10).ToList();
        if (decades.Count > 0)
            rows.AddRange(Enumerable.Range(decades.Min(), decades.Max() - decades.Min() + 1).Select(d => Row(PythonText.Format(d * 10) + "s", t => t.Year / 10 == d)));
        if (titles.Any(t => t.Year is not { } year || !IsYear(year)))
            rows.Add(Row("unknown", t => t.Year is not { } year || !IsYear(year)));
        return new("Titles by decade", [new("decade"), new("movies"), new("series"), new("titles")], rows, Row("TOTAL", _ => true));
    }

    private static bool IsYear(int year) => year is > 1000 and < 10000;

    /// <summary>
    /// Directors or actors by the average of their best titles. The names are parts of names to look for; without
    /// them, everybody is compared.
    /// </summary>
    /// <param name="best">How many of the best titles count; null for all.</param>
    /// <param name="least">People with fewer titles are left out.</param>
    /// <param name="showTitles">A row for each of the titles that count, not for each person.</param>
    /// <param name="without">Receives the names for which there is no title.</param>
    public static Table People(
        IReadOnlyList<LibraryTitle> titles, bool actors, IReadOnlyCollection<string>? names, int? best = 10, int least = 1, bool showTitles = false, Action<string>? without = null)
    {
        var counted = Counted(titles).ToList();
        IEnumerable<(string Name, List<LibraryTitle> Titles)> people;
        if (names is null)
        {
            people = counted.SelectMany(t => NamesIn(t, actors).Select(n => (Name: n, Title: t)))
                .GroupBy(p => p.Name, StringComparer.Ordinal).Select(g => (g.Key, g.Select(p => p.Title).ToList()));
        }
        else
        {
            var searched = counted.Select(t => (Title: t, Text: actors ? PythonText.Slice(string.Join(", ", t.Cast), 0, LeadingCast) : string.Join(", ", t.Directors))).ToList();
            people = names.Distinct(StringComparer.Ordinal).Select(n => (n, searched.Where(s => s.Text.Contains(n, StringComparison.Ordinal)).Select(s => s.Title).ToList())).ToList();
            foreach (var (name, _) in people.Where(p => p.Titles.Count == 0))
                without?.Invoke(name);
        }

        var ranked = people.Where(p => p.Titles.Count >= Math.Max(1, least))
            .Select(p => (p.Name, All: p.Titles.Count, Best: p.Titles.Take(best ?? int.MaxValue).ToList()))
            .Select(p => (p.Name, p.All, p.Best, Average: p.Best.Sum(t => t.Rating!.Value) / p.Best.Count))
            .OrderByDescending(p => p.Average).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();

        var title = $"{(actors ? "Actors" : "Directors")} by the average of {(best is { } b ? $"their best {PythonText.Format(b)} titles" : "all their titles")} rated {PythonText.Format(LowestCounted)} or more"
            + (least > 1 ? $", with at least {PythonText.Format(least)}" : "");
        return showTitles
            ? new(title, [new("rank"), new("name", 40), new("average"), new("rating"), new("title", 55), new("year"), new("kind")],
                [.. ranked.Index().SelectMany(p => p.Item.Best.Select(t => new object?[] { p.Index + 1, p.Item.Name, Rounded(p.Item.Average), t.Rating, t.Name, t.Year, Name(t.Kind) }))])
            : new(title, [new("rank"), new("name", 40), new("average"), new("titles"), new("best title", 55)],
                [.. ranked.Index().Select(p => new object?[] { p.Index + 1, p.Item.Name, Rounded(p.Item.Average), p.Item.All, p.Item.Best[0].Name })]);
    }

    /// <summary>The titles that count for one of the people, the best first.</summary>
    /// <param name="name">The whole name.</param>
    public static Table TitlesOf(IReadOnlyList<LibraryTitle> titles, bool actors, string name)
    {
        var found = Counted(titles.Where(t => NamesIn(t, actors).Contains(name, StringComparer.Ordinal))).ToList();
        return new(name, [new("rating"), new("title", 55), new("year"), new("kind"), new("genres", 30), new("folder", 80)],
            [.. found.Select(t => new object?[] { t.Rating, t.Name, t.Year, Name(t.Kind), string.Join(", ", t.Genres), Places(t) })]) { RowFolders = FoldersOf(found) };
    }

    private static IEnumerable<LibraryTitle> Counted(IEnumerable<LibraryTitle> titles) => titles.Where(t => t.Rating >= LowestCounted)
        .OrderByDescending(t => t.Rating).ThenBy(t => t.Name, LibraryFolder.Names).ThenBy(t => t.Year);

    private static IEnumerable<string> NamesIn(LibraryTitle title, bool actors) => actors ? Leading(title) : title.Directors;

    private static IReadOnlyList<string?> FoldersOf(IEnumerable<LibraryTitle> titles) => [.. titles.Select(t => t.Folders.Count > 0 ? t.Folders[0] : null)];

    /// <summary>The names in settings, and those of the subfolders of the folders for other people, taken from the paths in the database.</summary>
    public static IReadOnlyList<string>? NamesFor(bool actors, ReportSettings? settings, IEnumerable<LibraryTitle> titles)
    {
        if (settings is null)
            return null;
        var folders = actors ? settings.ActorFolders : settings.DirectorFolders;
        var names = (actors ? settings.Actors : settings.Directors)
            .Concat(titles.SelectMany(t => t.Folders).SelectMany(f => folders.Select(o => SubfolderOf(f, o))).OfType<string>())
            .Distinct(StringComparer.Ordinal).ToList();
        return names.Count > 0 ? names : null;
    }

    /// <summary>The titles for which something was never found.</summary>
    public static Table Missing(IReadOnlyList<LibraryTitle> titles)
    {
        static IEnumerable<string> Lacks(LibraryTitle t)
        {
            if (t.ImdbId is null) yield return "IMDb id";
            if (t.Rating is null) yield return "rating";
            if (t.Year is null) yield return "year";
            if (t.Genres.Count == 0) yield return "genres";
            if (t.Cast.Count == 0) yield return "cast";
            if (t.Kind == TitleKind.Movie && t.Directors.Count == 0) yield return "directors";
        }
        var found = titles.Select(t => (Title: t, Lacks: string.Join(", ", Lacks(t)))).Where(t => t.Lacks.Length > 0)
            .OrderBy(t => t.Title.Name, LibraryFolder.Names).ThenBy(t => t.Title.Year).ToList();
        return new("Titles with missing data", [new("title", 55), new("year"), new("kind"), new("missing"), new("folder")],
            [.. found.Select(t => new object?[] { t.Title.Name, t.Title.Year, Name(t.Title.Kind), t.Lacks, Places(t.Title) })]) { RowFolders = FoldersOf(found.Select(t => t.Title)) };
    }

    public static Table Search(IReadOnlyList<LibraryTitle> titles, SearchQuery query, int? limit = null)
    {
        static bool Has(IReadOnlyList<string> values, IReadOnlyList<string> parts) =>
            parts.All(p => values.Any(v => v.Contains(p, StringComparison.OrdinalIgnoreCase)));

        var found = titles.Where(t => Has(t.Directors, query.Directors) && Has(t.Cast, query.Actors) && Has(t.Genres, query.Genres)
                && (query.Title is null || t.Name.Contains(query.Title, StringComparison.OrdinalIgnoreCase))
                && (query.MinRating is null || t.Rating >= query.MinRating)
                && (query.FromYear is null || t.Year >= query.FromYear) && (query.ToYear is null || t.Year <= query.ToYear))
            .OrderByDescending(t => t.Rating).ThenBy(t => t.Name, LibraryFolder.Names).ThenBy(t => t.Year).ToList();
        var shown = found.Take(limit ?? int.MaxValue).ToList();
        return new($"{PythonText.Format(found.Count)} found" + (shown.Count < found.Count ? $", the first {PythonText.Format(shown.Count)} shown" : ""),
            [new("rating"), new("title", 55), new("year"), new("kind"), new("directors", 30), new("genres", 30), new("cast", 60), new("IMDb id"), new("folder", 80)],
            [.. shown.Select(t => new object?[]
            {
                t.Rating, t.Name, t.Year, Name(t.Kind), string.Join(", ", t.Directors), string.Join(", ", t.Genres), string.Join(", ", t.Cast), t.ImdbId, Places(t),
            })]);
    }

    // ----------------------------------------------------------------------- //

    /// <summary>The names that are whole within the first characters of the cast.</summary>
    private static IEnumerable<string> Leading(LibraryTitle title)
    {
        var end = -2;
        return title.Cast.TakeWhile(n => (end += 2 + new StringInfoLength(n).Value) <= LeadingCast);
    }

    // Python counts code points.
    private readonly record struct StringInfoLength(string Text)
    {
        public int Value => Text.EnumerateRunes().Count();
    }

    private static double Rounded(double average) => Math.Round(average, 2);

    private static string Name(TitleKind kind) => kind == TitleKind.Movie ? "movie" : "series";

    private static string Places(LibraryTitle title) => string.Join("; ", title.Folders);

    private static string ParentOf(string folder) => Path.GetDirectoryName(folder) ?? folder;

    /// <summary>True also for the folder itself.</summary>
    public static bool IsInside(string folder, string outer)
    {
        outer = Path.TrimEndingDirectorySeparator(outer);
        return folder.Equals(outer, StringComparison.OrdinalIgnoreCase)
            || folder.StartsWith(outer + (Path.EndsInDirectorySeparator(outer) ? "" : Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"Ana Anić" for "...\Others\Ana Anić\Film" and "...\Others"; null for a folder elsewhere or directly in it.</summary>
    private static string? SubfolderOf(string folder, string outer)
    {
        if (!IsInside(folder, outer))
            return null;
        var parts = Path.GetRelativePath(outer, folder).Split(Path.DirectorySeparatorChar);
        return parts.Length > 1 ? parts[0] : null;
    }
}
