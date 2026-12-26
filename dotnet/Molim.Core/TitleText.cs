using System.Text;
using System.Text.RegularExpressions;

namespace Molim.Core;

/// <summary>
/// The text file of a title taken apart, so that a new version of it loses nothing: neither what the services do not
/// know any more, nor what somebody wrote into it.
/// </summary>
internal sealed partial class TitleText
{
    // In the order in which they are written. A line is a new field only when its label comes after the current one.
    private static readonly string[] Labels =
    [
        "MovieID:", "Title:", "Year:", "Released:", "Runtime:", "Rating:", "Top 250:", "Votes:", "Genres:", "Directors:",
        "Countries:", "Languages:", "Producers:", "Writers:", "Box office:", "Cast:", "Plot:", "Saved on:",
    ];

    private static readonly string[] SeasonLabels =
        ["SeasonID:", "Num episodes:", "Episode   :", "Rating    :", "Votes     :", "Air date  :", "Year      :", "Plot      :"];

    [GeneratedRegex(@"^(?<name>.*\S)\s*\((?<year>\d+)\)\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameAndYear();

    // "Watched: 2024" in a plot is more likely a note than a part of the story.
    [GeneratedRegex(@"^\p{L}[\p{L}\d ]{0,24}:", RegexOptions.CultureInvariant)]
    private static partial Regex LooksLikeField();

    private readonly Dictionary<string, string> _fields = new(StringComparer.Ordinal);

    /// <summary>The title in the first line, or null.</summary>
    public string? Name { get; private set; }

    /// <summary>The title on IMDb; empty when unknown.</summary>
    public string ImdbName => this["Title:"];

    /// <summary>What stands after the last field: somebody added it.</summary>
    public string Added { get; private set; } = "";

    /// <summary>The first line that is not from MoLiM and has no place in a new file, or null.</summary>
    public string? Unknown { get; private set; }

    /// <summary>It has at least the title or the id.</summary>
    public bool IsTitle => _fields.ContainsKey("MovieID:") || _fields.ContainsKey("Title:");

    /// <summary>"tt0113277", or null when there is none.</summary>
    public string? ImdbId => Lookup.ImdbId.Normalize(this["MovieID:"]);

    public DateOnly? SavedOn => DateOnly.TryParseExact(this["Saved on:"], "yyyy-MM-dd", out var day) ? day : null;

    public double? Rating => Lookup.JsonFields.ToDouble(this["Rating:"]) is { } rating and > 0 ? rating : null;

    public long? Votes => Number("Votes:");

    /// <summary>The value of a field; empty when it is missing or stands for an unknown one.</summary>
    private string this[string label] => _fields.GetValueOrDefault(label) is { } value && IsKnown(value) ? value : "";

    private long? Number(string label) => Lookup.JsonFields.ToDouble(this[label].Replace(",", "")) is { } number and > 0 and < long.MaxValue ? (long)number : null;

    private static bool IsKnown(string value) => value is not ("" or "0" or "0.0" or "0 min" or "None" or "N/A" or "[]" or "{}")
        && !value.StartsWith("UNAVAILABLE", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("Problem with", StringComparison.OrdinalIgnoreCase);

    public static TitleText Parse(string text)
    {
        var result = new TitleText();
        var lines = Lines(text);
        if (NameAndYear().Match(lines[0]) is { Success: true } heading)
            result.Name = PythonText.Strip(heading.Groups["name"].Value);
        else if (lines[0].Trim().Length > 0)
            result.Unknown = lines[0].Trim();

        var values = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        var current = -1;
        var added = new List<string>();
        foreach (var line in lines.Skip(1))
        {
            var found = Array.FindIndex(Labels, current + 1, l => line.StartsWith(l, StringComparison.Ordinal));
            if (found >= 0)
            {
                current = found;
                values[Labels[found]] = new StringBuilder(line[Labels[found].Length..]);
            }
            else if (current == Labels.Length - 1)
            {
                added.Add(line);
            }
            else if (line.Trim().Length == 0 || (current >= 0 && Labels[current] == "Plot:" && !LooksLikeField().IsMatch(line)))
            {
                if (current >= 0)
                    values[Labels[current]].Append('\n').Append(line);
            }
            else
            {
                result.Unknown ??= line.Trim();
            }
        }
        foreach (var (label, value) in values)
            result._fields[label] = PythonText.Strip(value.ToString());
        result.Added = string.Join('\n', added).TrimEnd();
        return result;
    }

    /// <summary>Gives the data what it lacks and this file has.</summary>
    public void FillGaps(TitleData data)
    {
        string Or(string? value, string label) => string.IsNullOrEmpty(value) || !IsKnown(value) ? this[label] : value;
        data.ImdbName = Or(data.ImdbName, "Title:");
        data.Released = Or(data.Released, "Released:");
        data.Genres = Or(data.Genres, "Genres:");
        data.Countries = Or(data.Countries, "Countries:");
        data.Languages = Or(data.Languages, "Languages:");
        data.Writers = Or(data.Writers, "Writers:");
        data.CastComplete = Or(data.CastComplete, "Cast:");
        data.Plot = Or(data.Plot, "Plot:");
        if (data.Runtime is "0" or "")
            data.Runtime = this["Runtime:"].Replace("min", "").Trim() is { Length: > 0 } runtime ? runtime : "0";
        if (data.Votes == 0)
            data.Votes = Votes ?? 0;
        if (data.Year == 0)
            data.Year = (int)Math.Min(9999, Number("Year:") ?? 0);
        if (data is MovieData movie)
        {
            movie.Directors = Or(movie.Directors, "Directors:");
            movie.Producers = Or(movie.Producers, "Producers:");
            movie.BoxOffice = Or(movie.BoxOffice, "Box office:");
            if (movie.Top250Rank == 0)
                movie.Top250Rank = (int)Math.Min(250, Number("Top 250:") ?? 0);
        }
    }

    /// <summary>The new text with what somebody added to this one.</summary>
    public string WithAdded(string newText) => Added.Trim().Length == 0 ? newText : newText + "\r\n" + Added.Replace("\r", "").Replace("\n", "\r\n");

    /// <summary>A field that this file has and the new text would not have, or null.</summary>
    public string? LostIn(string newText)
    {
        var other = Parse(newText);
        return _fields.Keys.FirstOrDefault(l => this[l].Length > 0 && other[l].Length == 0)?.TrimEnd(':');
    }

    /// <summary>The file of a season starts with its number.</summary>
    public static bool IsSeason(string text) => text.StartsWith("SeasonID:", StringComparison.Ordinal);

    /// <summary>Why the file of a season is better than the new data, or null.</summary>
    public static string? WhyKeepSeason(string oldText, SeasonData season)
    {
        var (episodes, rated, last) = (0, 0, "");
        foreach (var line in Lines(oldText).Where(l => l.Trim().Length > 0))
        {
            if (Array.Find(SeasonLabels, l => line.StartsWith(l, StringComparison.Ordinal)) is { } label)
            {
                last = label;
                if (label == "Episode   :")
                    episodes++;
                else if (label == "Rating    :" && Lookup.JsonFields.ToDouble(line[label.Length..].Trim()) is > 0)
                    rated++;
            }
            else if (last != "Plot      :" || LooksLikeField().IsMatch(line))
            {
                return "it has a line that MoLiM does not know";
            }
        }
        return season.Episodes.Count < episodes ? "it has more episodes than were found"
            : season.Episodes.Count(e => e.Rating > 0) < rated ? "it has more ratings than were found" : null;
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');
}
