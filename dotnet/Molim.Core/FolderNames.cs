using System.Text.RegularExpressions;

namespace Molim.Core;

/// <summary>Reads and builds folder names. Works on names only and touches no folder.</summary>
public static partial class FolderNames
{
    // "(2008)" for a movie, "(2008, 5 seasons)" for a series.
    private const string YearGroup = @"\((\d+)(?:," + PythonText.Space + @"*\d+" + PythonText.Space + @"+seasons?)?\)";

    [GeneratedRegex(YearGroup, RegexOptions.CultureInvariant)]
    private static partial Regex Year();

    // The same group where MoLiM itself writes it: right before the rating. Tried
    // first, so that a title with its own parentheses is not cut short.
    [GeneratedRegex(YearGroup + "(?=" + PythonText.Space + "*IMDB-)", RegexOptions.CultureInvariant)]
    private static partial Regex YearBeforeRating();

    [GeneratedRegex(@"\(\d+," + PythonText.Space + @"*\d+" + PythonText.Space + @"+seasons?\)", RegexOptions.CultureInvariant)]
    private static partial Regex SeriesGroup();

    [GeneratedRegex(@"[.\-_\s\x1c-\x1f()\[\]{}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"^[Ss]\d{1,2}([Ee]\d{1,2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex SeasonMarker();

    /// <summary>
    /// The title and year in a release name such as "The.Accountant.2.2025.1080p".
    /// </summary>
    /// <remarks>
    /// The year is the first four-digit part from 1931 to <paramref name="maxYear"/>, never the first part,
    /// so that "1917" and "2012" stay titles. Without a year, a season marker ("S01", "S01E02", "Season")
    /// ends the title and the year is 0. With neither, the result is ("", 0).
    /// </remarks>
    /// <param name="folderName">The name of the folder, without its path.</param>
    /// <param name="maxYear">The latest plausible year; the Python version uses next year.</param>
    public static (string Title, int Year) ParseRelease(string folderName, int maxYear)
    {
        var title = new List<string>();
        foreach (var part in Separators().Split(folderName).Where(p => p.Length > 0))
        {
            if (title.Count > 0)
            {
                if (PythonText.DigitsOnly(part, 4) is { } year && year > 1930 && year <= maxYear)
                    return (string.Join(' ', title), year);
                if (SeasonMarker().IsMatch(part) || part.ToLowerInvariant() == "season")
                    return (string.Join(' ', title), 0);
            }
            title.Add(part);
        }
        return ("", 0);
    }

    /// <summary>
    /// The title and year in any name, as a start for a person to correct: when there is neither a year nor a
    /// season, the whole name.
    /// </summary>
    public static (string Title, int Year) GuessTitle(string folderName, int maxYear)
    {
        var (title, year) = ParseRelease(folderName, maxYear);
        if (title.Length > 0)
            return (title, year);
        // "Spider-Man" stays, "The_Bear" and "The.Bear" do not.
        return (folderName.Contains(' ') ? folderName.Trim() : PythonText.JoinWords(folderName.Replace('.', ' ').Replace('_', ' ')), 0);
    }

    /// <summary>True for a name that has a season, such as "Andor.S01" or "Season 2".</summary>
    public static bool HasSeason(string name) => SeasonMarkerInside().IsMatch(name);

    [GeneratedRegex(@"(^|[.\-_\s(\[])(S\d{1,2}(E\d{1,2})?|Season)($|[.\-_\s)\]])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SeasonMarkerInside();

    /// <summary>True for a name built by <see cref="ForSeries"/>.</summary>
    public static bool IsSeries(string folderName) => SeriesGroup().IsMatch(folderName);

    /// <summary>
    /// The title and year in a name that MoLiM gave, without the rating prefix. The year is text,
    /// because a name that MoLiM did not give can have anything there.
    /// </summary>
    public static (string Title, string Year) ParseSaved(string folderName)
    {
        var (start, year) = FindYear(folderName);
        var title = PythonText.Slice(folderName, 0, start - 1);
        if (title.StartsWith("zzz", StringComparison.Ordinal))
            title = PythonText.Slice(folderName, 4, start - 1);
        return (title.Trim('_'), year);
    }

    /// <summary>The year in a name that MoLiM gave.</summary>
    /// <exception cref="FormatException">The name has no year.</exception>
    public static int SavedYear(string folderName) => PythonText.ParseInt(FindYear(folderName).Year);

    /// <summary>The rating in a name that MoLiM gave.</summary>
    /// <exception cref="FormatException">The name has no rating.</exception>
    public static double SavedRating(string folderName)
    {
        var start = PythonText.Find(folderName, "IMDB-");
        return PythonText.ParseFloat(PythonText.Slice(folderName, start + 5, start + 8));
    }

    /// <summary>The same; null when there is none or it is not from 0 to 10.</summary>
    internal static double? RatingOf(string folderName)
    {
        try
        {
            return folderName.Contains("IMDB-", StringComparison.Ordinal) && SavedRating(folderName) is var rating && rating is >= 0 and <= 10 ? rating : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // Only the prefix: a z or an underscore can also belong to the title.
    [GeneratedRegex("^(zzz)?_+", RegexOptions.CultureInvariant)]
    private static partial Regex AnyPrefix();

    [GeneratedRegex(@"(?<=IMDB-)\d+(\.\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex RatingInName();

    /// <summary>True when the prefix does not fit the rating in the name, and when the name has no rating.</summary>
    internal static bool HasWrongPrefix(string folderName) => RatingOf(folderName) is not { } rating || SavedPrefix(folderName) != RatingPrefix(rating);

    /// <summary>The name with the prefix for its rating.</summary>
    internal static string WithPrefix(string folderName, double rating) => RatingPrefix(rating) + AnyPrefix().Replace(folderName, "");

    /// <summary>The name with another rating and the prefix for it, and otherwise as it is; null when it has no rating.</summary>
    internal static string? WithRating(string folderName, double rating) =>
        RatingInName().IsMatch(folderName) ? WithPrefix(RatingInName().Replace(folderName, PythonText.Format(rating), 1), rating) : null;

    /// <summary>The genres in a name that MoLiM gave, "Crime, Drama"; empty when there are none.</summary>
    public static string SavedGenres(string folderName)
    {
        var start = folderName.IndexOf("IMDB-", StringComparison.Ordinal);
        var end = folderName.IndexOf(" CAST - ", StringComparison.Ordinal);
        var space = start < 0 ? -1 : folderName.IndexOf(' ', start);
        return space < 0 || end <= space ? "" : folderName[(space + 1)..end].Trim(' ', ',');
    }

    /// <summary>"___" from 9.0, "__" from 8.0, "_" from 7.0, nothing from 6.0, and "zzz_" below.</summary>
    public static string RatingPrefix(double rating) => rating switch
    {
        >= 9.0 => "___",
        >= 8.0 => "__",
        >= 7.0 => "_",
        < 6.0 => "zzz_",
        _ => "",
    };

    /// <summary>The prefix that a name has: "___", "__", "_", "zzz_" or nothing.</summary>
    public static string SavedPrefix(string folderName) =>
        folderName.StartsWith("zzz_", StringComparison.Ordinal) ? "zzz_" : "___"[..Math.Min(3, folderName.TakeWhile(c => c == '_').Count())];

    /// <summary>"__Heat  (1995) IMDB-8.3 Crime, Drama,  CAST - Al Pacino, "</summary>
    public static string ForMovie(MovieData movie) => Build(movie, PythonText.Format(movie.Year));

    /// <summary>"__Andor  (2022, 2 seasons) IMDB-8.6 Sci-Fi,  CAST - Diego Luna, "</summary>
    public static string ForSeries(SeriesData series) =>
        Build(series, $"{PythonText.Format(series.Year)}, {PythonText.Format(series.SeasonCount)} seasons");

    private static string Build(TitleData data, string years) =>
        $"{RatingPrefix(data.Rating)}{PythonText.RStrip(data.Name)}  ({years})"
        + $" IMDB-{PythonText.Format(data.Rating)} {data.Genres} CAST - {data.CastLeads}";

    /// <summary>The code point position of the opening parenthesis, and what stands for the year.</summary>
    private static (int Start, string Year) FindYear(string folderName)
    {
        var match = YearBeforeRating().Match(folderName);
        if (!match.Success)
            match = Year().Match(folderName);
        if (match.Success)
            return (PythonText.CodePointIndex(folderName, match.Index), match.Groups[1].Value);

        var open = PythonText.Find(folderName, "(");
        var close = PythonText.Find(folderName, ")");
        return (open, PythonText.Slice(folderName, open + 1, close));
    }
}
