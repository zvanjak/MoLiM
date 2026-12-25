using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Molim.Core;

namespace Molim.Store;

public enum TitleKind
{
    Movie,
    Series,
}

/// <summary>An amount in whole units of a currency: "USD", or the symbol as written.</summary>
public readonly record struct Money(long Amount, string Currency);

/// <summary>One movie or series as one text file describes it. Null means unknown.</summary>
public sealed class TitleRecord
{
    public required TitleKind Kind { get; init; }

    /// <summary>The title that MoLiM uses on disk.</summary>
    public required string Name { get; init; }

    public string? ImdbId { get; set; }
    public string? ImdbName { get; set; }
    public long? Year { get; set; }

    /// <summary>"1995-12-15", when the text could be read as a date.</summary>
    public string? ReleaseDate { get; set; }
    public string? ReleaseDateText { get; set; }
    public long? Runtime { get; set; }
    public double? Rating { get; set; }
    public long? Votes { get; set; }
    public long? Top250Rank { get; set; }
    public string? BoxOfficeText { get; set; }

    /// <summary>By kind: budget, opening_weekend, gross_domestic, gross_worldwide.</summary>
    public Dictionary<string, Money> BoxOffice { get; init; } = [];
    public string? Countries { get; set; }
    public string? Languages { get; set; }
    public string? Plot { get; set; }
    public string? SavedOn { get; set; }
    public List<string> Genres { get; init; } = [];

    /// <summary>By role: director, producer, writer, actor.</summary>
    public Dictionary<string, List<string>> People { get; init; } = [];
    public long? SeasonCount { get; set; }
    public List<SeasonRecord> Seasons { get; init; } = [];

    /// <summary>
    /// The import_hash of the database. It must equal the one of the Python version, or each would take the
    /// other's data for changed.
    /// </summary>
    internal string Hash() => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(ToPythonJson())));

    /// <summary>json.dumps(asdict(record), sort_keys=True, ensure_ascii=True)</summary>
    internal string ToPythonJson() => Object(
        ("box_office", Object([.. BoxOffice.OrderBy(b => b.Key, StringComparer.Ordinal)
            .Select(b => (b.Key, $"[{Text(b.Value.Amount)}, {Text(b.Value.Currency)}]"))])),
        ("box_office_text", Text(BoxOfficeText)),
        ("countries", Text(Countries)),
        ("genres", List(Genres.Select(Text))),
        ("imdb_id", Text(ImdbId)),
        ("imdb_name", Text(ImdbName)),
        ("kind", Text(Kind == TitleKind.Movie ? "movie" : "series")),
        ("languages", Text(Languages)),
        ("name", Text(Name)),
        ("num_seasons", Text(SeasonCount)),
        ("people", Object([.. People.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, List(p.Value.Select(Text))))])),
        ("plot", Text(Plot)),
        ("rating", Text(Rating)),
        ("release_date", Text(ReleaseDate)),
        ("release_date_text", Text(ReleaseDateText)),
        ("runtime_min", Text(Runtime)),
        ("saved_on", Text(SavedOn)),
        ("seasons", List(Seasons.Select(s => Object(
            ("episodes", List(s.Episodes.Select(e => Object(
                ("air_date", Text(e.AirDate)),
                ("air_date_text", Text(e.AirDateText)),
                ("episode_number", Text(e.Number)),
                ("plot", Text(e.Plot)),
                ("rating", Text(e.Rating)),
                ("title", Text(e.Title)),
                ("votes", Text(e.Votes)),
                ("year", Text(e.Year)))))),
            ("num_episodes", Text(s.EpisodeCount)),
            ("season_number", Text(s.Number)))))),
        ("top250_rank", Text(Top250Rank)),
        ("votes", Text(Votes)),
        ("year", Text(Year)));

    private static string Object(params (string Name, string Value)[] fields) =>
        "{" + string.Join(", ", fields.Select(f => $"{Text(f.Name)}: {f.Value}")) + "}";

    private static string List(IEnumerable<string> items) => "[" + string.Join(", ", items) + "]";

    private static string Text(long? value) => value is { } number ? PythonText.Format(number) : "null";

    private static string Text(double? value) => value is { } number ? PythonText.Format(number) : "null";

    private static string Text(string? value)
    {
        if (value is null)
            return "null";
        var text = new StringBuilder("\"");
        foreach (var c in value)
        {
            text.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\f' => "\\f",
                '\b' => "\\b",
                < ' ' or > '~' => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        }
        return text.Append('"').ToString();
    }
}

public sealed class SeasonRecord
{
    public required long Number { get; init; }
    public long? EpisodeCount { get; set; }
    public List<EpisodeRecord> Episodes { get; init; } = [];
}

public sealed class EpisodeRecord
{
    /// <summary>The position in the season file, from 1.</summary>
    public required int Number { get; init; }
    public string? Title { get; init; }
    public string? AirDate { get; init; }
    public string? AirDateText { get; init; }
    public long? Year { get; init; }
    public double? Rating { get; init; }
    public long? Votes { get; init; }
    public string? Plot { get; init; }
}
