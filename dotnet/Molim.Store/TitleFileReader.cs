using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Molim.Core;

namespace Molim.Store;

/// <summary>A file cannot be used as MoLiM data.</summary>
public sealed class TextFileException(string message) : Exception(message);

/// <summary>
/// Reads the text files next to each title for the import, also those of the older cinemagoer versions: IMDb
/// ids without "tt", cp1252 text, lists written as Python source, and "UNAVAILABLE" or "Problem with ..." for
/// missing people. Unlike <see cref="TitleFiles.Read"/> it reads every field. Files are only opened for reading.
/// </summary>
public static partial class TitleFileReader
{
    public const string FilmPrefix = "Film data - ";
    public const string SeriesPrefix = "Series data - ";
    private const string Extension = ".txt";

    private const string S = PythonText.Space;

    // The labels in the order they are written. The order matters: a plot can have several lines, and a line is
    // a new field only when its label comes after the current one.
    private static readonly string[] TitleLabels =
    [
        "MovieID:", "Title:", "Year:", "Released:", "Runtime:", "Rating:", "Top 250:", "Votes:", "Genres:", "Directors:",
        "Countries:", "Languages:", "Producers:", "Writers:", "Box office:", "Cast:", "Plot:", "Saved on:",
    ];

    private static readonly string[] SeasonLabels = ["SeasonID:", "Num episodes:"];
    private static readonly string[] EpisodeLabels = ["Episode   :", "Rating    :", "Votes     :", "Air date  :", "Year      :", "Plot      :"];
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding Cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    [GeneratedRegex(@"^Season (\d+)\.txt\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonFile();

    [GeneratedRegex(@"^(?<name>.*[^\s\x1c-\x1f])" + S + @"*\((?<year>\d+)\)" + S + @"*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameAndYear();

    [GeneratedRegex(@"IMDB-(\d+(?:\.\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex FolderRating();

    [GeneratedRegex(@"\((\d{4})(?:, (\d+) seasons)?\)", RegexOptions.CultureInvariant)]
    private static partial Regex FolderYear();

    [GeneratedRegex(@"^(?:tt)?([0-9]+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Id();

    // Keeps "Sammy Davis, Jr." together.
    [GeneratedRegex(",(?!" + S + @"*(?:Jr|Sr)\.?" + S + "*(?:,|$))", RegexOptions.CultureInvariant)]
    private static partial Regex Comma();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"^(\d{1,2}) ([A-Za-z]{3})[a-z]*\.? (\d{4})\b", RegexOptions.CultureInvariant)]
    private static partial Regex WrittenDate();

    [GeneratedRegex("^" + S + @"*([^\d\s\x1c-\x1f,.-]{1,4})" + S + @"*(\d{1,3}(?:,\d{3})+|\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Amount();

    /// <summary>True for the name of a movie's or series' own file.</summary>
    public static bool IsTitleFile(string fileName) =>
        fileName.EndsWith(Extension, StringComparison.Ordinal)
        && (fileName.StartsWith(FilmPrefix, StringComparison.Ordinal) || fileName.StartsWith(SeriesPrefix, StringComparison.Ordinal));

    /// <summary>Reads a "Film data" or "Series data" file, and the season files beside it.</summary>
    /// <exception cref="TextFileException">The file, or a season file, has no data of MoLiM.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public static TitleRecord Read(string path)
    {
        var fileName = Path.GetFileName(path);
        var kind = fileName.StartsWith(SeriesPrefix, StringComparison.Ordinal) ? TitleKind.Series : TitleKind.Movie;
        var fileTitle = Path.GetFileNameWithoutExtension(fileName)[(kind == TitleKind.Series ? SeriesPrefix : FilmPrefix).Length..];
        var parent = Path.GetDirectoryName(path)!;
        var folder = Path.GetFileName(parent);

        var lines = ReadLines(path);
        var fields = ReadFields(lines.AsSpan(1), TitleLabels);
        if (!fields.ContainsKey("Title:") && !fields.ContainsKey("MovieID:"))
            throw new TextFileException("no MovieID or Title line");
        string Get(string label) => fields.GetValueOrDefault(label, "");

        var heading = NameAndYear().Match(lines[0]);
        if (!heading.Success)
            heading = NameAndYear().Match(fileTitle);
        var folderYear = FolderYear().Match(folder);
        var folderRating = FolderRating().Match(folder);
        var runtime = Get("Runtime:");

        var record = new TitleRecord
        {
            Kind = kind,
            Name = PythonText.Strip(heading.Success ? heading.Groups["name"].Value : fileTitle),
            ImdbId = NormalizeId(Get("MovieID:")),
            ImdbName = Get("Title:") is { Length: > 0 } title ? title : null,
            // MoLiM writes 0 when it does not know; then the folder name can.
            Year = Whole(Get("Year:")) is { } year and not 0 ? year : folderYear.Success ? PythonText.ParseInt(folderYear.Groups[1].Value) : null,
            Runtime = Whole(runtime.EndsWith("min", StringComparison.Ordinal) ? runtime[..^3] : runtime),
            Rating = Rating(Get("Rating:")) ?? (folderRating.Success ? Rating(folderRating.Groups[1].Value) : null),
            Votes = Whole(Get("Votes:")),
            Countries = Joined(Get("Countries:")),
            Languages = Joined(Get("Languages:")),
            Plot = Known(Get("Plot:")),
            SavedOn = ToIsoDate(Get("Saved on:")),
            Genres = Names(Get("Genres:")),
            // In this order the names get their ids in the database.
            People = new()
            {
                ["director"] = Names(Get("Directors:")),
                ["producer"] = Names(Get("Producers:")),
                ["writer"] = Names(Get("Writers:")),
                ["actor"] = Names(Get("Cast:")),
            },
            BoxOffice = kind == TitleKind.Movie ? BoxOffice(Known(Get("Box office:"))) : [],
            Seasons = kind == TitleKind.Series ? ReadSeasons(parent) : [],
        };
        if (kind == TitleKind.Movie)
        {
            record.ReleaseDateText = Known(Get("Released:"));
            record.ReleaseDate = ToIsoDate(record.ReleaseDateText);
            record.Top250Rank = Whole(Get("Top 250:"));
            record.BoxOfficeText = Known(Get("Box office:"));
        }
        else
        {
            if (folderYear.Groups[2].Success)
                record.SeasonCount = SeasonNumber(folderYear.Groups[2].Value);
            if (record.SeasonCount is null or 0)
                record.SeasonCount = record.Seasons.Count > 0 ? record.Seasons.Count : null;
        }
        return record;
    }

    /// <summary>"133093", "0133093" and "tt0133093" all give "tt0133093"; "0", "None" and nothing give null.</summary>
    /// <exception cref="TextFileException">Anything else.</exception>
    internal static string? NormalizeId(string value)
    {
        value = PythonText.Strip(value);
        var match = Id().Match(value);
        if (!match.Success)
        {
            return value.Length == 0 || value.Equals("none", StringComparison.OrdinalIgnoreCase)
                ? null
                : throw new TextFileException($"unrecognized MovieID {PythonText.Quote(value)}");
        }
        var digits = match.Groups[1].Value.TrimStart('0');
        return digits.Length > 0 ? "tt" + digits.PadLeft(7, '0') : null;
    }

    // ----------------------------------------------------------------------- //
    // Values

    /// <summary>The value, or null for the words that stand for a missing one.</summary>
    private static string? Known(string value)
    {
        value = PythonText.Strip(value);
        var low = value.ToLowerInvariant();
        return low is "" or "none" or "n/a"
            || low.StartsWith("unavailable", StringComparison.Ordinal) || low.StartsWith("problem with", StringComparison.Ordinal)
                ? null
                : value;
    }

    /// <summary>A number above 0, or null.</summary>
    private static double? Number(string value)
    {
        try
        {
            return PythonText.ParseFloat(PythonText.Strip(value.Replace(",", ""))) is var number and > 0 and < double.PositiveInfinity ? number : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static long? Whole(string value) => Number(value) is { } number and < long.MaxValue ? (long)number : null;

    private static double? Rating(string value) => Number(value) is { } number and <= 10 ? number : null;

    private static string? Joined(string value) => Names(value) is { Count: > 0 } names ? string.Join(", ", names) : null;

    /// <summary>The names in a list, without blanks and repeats.</summary>
    private static List<string> Names(string value)
    {
        if (Known(value) is not { } text)
            return [];
        IEnumerable<string> parts = (text[0] == '[' ? PythonLiteral.List(text) : null) ?? [.. Comma().Split(text)];
        return [.. parts.Select(PythonText.JoinWords).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>"2023-05-15", "15 May 2023" and "15 May. 2023 (USA)" as "2023-05-15"; null for anything else.</summary>
    private static string? ToIsoDate(string? value)
    {
        if (value is null)
            return null;
        if (IsoDate().Match(value) is { Success: true } iso)
            return iso.Value;
        var match = WrittenDate().Match(value);
        var month = match.Success ? Array.IndexOf(Months, match.Groups[2].Value.ToLowerInvariant()) + 1 : 0;
        return month > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{match.Groups[3].Value}-{month:00}-{PythonText.ParseInt(match.Groups[1].Value):00}")
            : null;
    }

    private static Dictionary<string, Money> BoxOffice(string? text)
    {
        var amounts = new Dictionary<string, Money>();
        if (text is null)
            return amounts;
        // OMDb gives one figure, the gross in the US and Canada.
        var figures = (text[0] == '{' ? PythonLiteral.Dictionary(text) : null) ?? new() { ["gross domestic"] = text };
        foreach (var (label, value) in figures)
        {
            var low = label.ToLowerInvariant();
            var kind = low.Contains("budget") ? "budget"
                : low.Contains("opening") ? "opening_weekend"
                : !low.Contains("gross") ? null
                : low.Contains("world") ? "gross_worldwide" : "gross_domestic";
            if (kind is not null && ToMoney(value) is { } money)
                amounts.TryAdd(kind, money);
        }
        return amounts;
    }

    /// <summary>"$467,222,728, 18 Nov 2023" as 467222728 USD.</summary>
    private static Money? ToMoney(string value)
    {
        var match = Amount().Match(value);
        if (!match.Success)
            return null;
        try
        {
            var symbol = match.Groups[1].Value;
            return new Money(PythonText.ParseLong(match.Groups[2].Value.Replace(",", "")), symbol switch
            {
                "$" or "US$" => "USD",
                "€" => "EUR",
                "£" => "GBP",
                _ => symbol,
            });
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ----------------------------------------------------------------------- //
    // Files

    private static string[] ReadLines(string path)
    {
        byte[] bytes;
        // Others may read, write and even delete the file meanwhile; the import must never be in the way.
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            using var buffer = new MemoryStream();
            file.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        var text = Decode(bytes);
        if (text.Contains('\0'))
            throw new TextFileException("contains binary data");
        return text.Replace("\r\n", "\n").Split('\n');
    }

    private static string Decode(byte[] bytes)
    {
        try
        {
            var text = Utf8.GetString(bytes);
            return text.StartsWith('\ufeff') ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            // From before MoLiM wrote UTF-8. .NET reads the five bytes that cp1252 does not define too.
            if (bytes.Any(b => b is 0x81 or 0x8d or 0x8f or 0x90 or 0x9d))
                throw new TextFileException("not UTF-8 or cp1252 text");
            return Cp1252.GetString(bytes);
        }
    }

    private static Dictionary<string, string> ReadFields(ReadOnlySpan<string> lines, string[] labels)
    {
        var fields = new Dictionary<string, StringBuilder>();
        var current = -1;
        foreach (var line in lines)
        {
            var found = Array.FindIndex(labels, current + 1, label => line.StartsWith(label, StringComparison.Ordinal));
            if (found >= 0)
            {
                current = found;
                fields[labels[found]] = new StringBuilder(line, labels[found].Length, line.Length - labels[found].Length, 0);
            }
            else if (current >= 0)
            {
                fields[labels[current]].Append('\n').Append(line);
            }
        }
        return fields.ToDictionary(f => f.Key, f => PythonText.Strip(f.Value.ToString()));
    }

    private static List<SeasonRecord> ReadSeasons(string folder)
    {
        var seasons = new SortedDictionary<long, SeasonRecord>();
        foreach (var path in Directory.EnumerateFileSystemEntries(folder))
        {
            var name = Path.GetFileName(path);
            if (SeasonFile().Match(name) is not { Success: true } match)
                continue;
            try
            {
                var number = SeasonNumber(match.Groups[1].Value);
                if (!seasons.TryAdd(number, ReadSeason(path, number)))
                    throw new TextFileException($"a second file for season {PythonText.Format(number)}");
            }
            catch (Exception e) when (e is TextFileException or IOException or UnauthorizedAccessException)
            {
                // The whole series fails, so that a season is never lost in silence.
                throw new TextFileException($"{name}: {e.Message}");
            }
        }
        return [.. seasons.Values];
    }

    private static long SeasonNumber(string digits)
    {
        try
        {
            return PythonText.ParseLong(digits);
        }
        catch (FormatException)
        {
            throw new TextFileException($"unlikely season number {digits}");
        }
    }

    private static SeasonRecord ReadSeason(string path, long number)
    {
        var lines = ReadLines(path);
        var starts = Enumerable.Range(0, lines.Length).Where(i => lines[i].StartsWith(EpisodeLabels[0], StringComparison.Ordinal)).ToList();
        var header = ReadFields(lines.AsSpan(0, starts.Count > 0 ? starts[0] : lines.Length), SeasonLabels);
        if (!header.ContainsKey("SeasonID:"))
            throw new TextFileException("no SeasonID line");

        var season = new SeasonRecord { Number = number };
        for (var i = 0; i < starts.Count; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1] : lines.Length;
            var fields = ReadFields(lines.AsSpan(starts[i]..end), EpisodeLabels);
            string Get(int label) => fields.GetValueOrDefault(EpisodeLabels[label], "");
            season.Episodes.Add(new EpisodeRecord
            {
                Number = i + 1,
                Title = Get(0) is { Length: > 0 } title ? title : null,
                Rating = Rating(Get(1)),
                Votes = Whole(Get(2)),
                AirDate = ToIsoDate(Get(3)),
                AirDateText = Known(Get(3)),
                Year = Whole(Get(4)),
                Plot = Known(Get(5)),
            });
        }
        season.EpisodeCount = Whole(header.GetValueOrDefault("Num episodes:", "")) is { } count and not 0
            ? count
            : season.Episodes.Count > 0 ? season.Episodes.Count : null;
        return season;
    }
}
