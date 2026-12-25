using System.Globalization;
using System.Text;

namespace Molim.Core;

/// <summary>
/// The text files in a title's folder: "Film data - Heat (1995).txt", "Series data - Andor (2022).txt" and
/// "Season 1.txt". They are UTF-8 without BOM and with CRLF line endings, byte for byte as the Python version
/// writes them on Windows.
/// </summary>
public static class TitleFiles
{
    private static readonly Encoding Cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    // Fails on bytes that are not UTF-8 instead of replacing them.
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string MoviePath(string parentFolder, string folderName, string title, int year) =>
        DataPath("Film data", parentFolder, folderName, title, year);

    public static string SeriesPath(string parentFolder, string folderName, string title, int year) =>
        DataPath("Series data", parentFolder, folderName, title, year);

    /// <summary>The series file for a folder with a series name, the movie file for any other.</summary>
    public static string SavedPath(string parentFolder, string folderName, string title, int year) =>
        FolderNames.IsSeries(folderName)
            ? SeriesPath(parentFolder, folderName, title, year)
            : MoviePath(parentFolder, folderName, title, year);

    /// <summary>Writes the movie's file into its existing folder, over an older one.</summary>
    public static void WriteMovie(MovieData movie, string parentFolder, string folderName, DateOnly savedOn) =>
        Write([ForMovie(movie, savedOn)], parentFolder, folderName);

    /// <summary>Writes the series' file and one file per season into its existing folder, over older ones.</summary>
    public static void WriteSeries(SeriesData series, string parentFolder, string folderName, DateOnly savedOn) =>
        Write(ForSeries(series, savedOn), parentFolder, folderName);

    /// <summary>The name and text of the movie's file. The text has its final CRLF line endings.</summary>
    public static (string Name, string Text) ForMovie(MovieData movie, DateOnly savedOn)
    {
        var text = new StringBuilder();
        text.Append(Heading(movie));
        text.Append($"Released:  {movie.Released}\n");
        text.Append($"Runtime:   {movie.Runtime} min\n");
        text.Append($"Rating:    {PythonText.Format(movie.Rating)}\n");
        if (movie.Top250Rank != 0)
            text.Append($"Top 250:   {PythonText.Format(movie.Top250Rank)}\n");
        text.Append($"Votes:     {PythonText.Format(movie.Votes)}\n");
        text.Append($"Genres:    {movie.Genres}\n");
        text.Append($"Directors: {movie.Directors}\n");
        text.Append($"Countries: {movie.Countries}\n");
        text.Append($"Languages: {movie.Languages}\n");
        text.Append($"Producers: {movie.Producers}\n");
        text.Append($"Writers:   {movie.Writers}\n");
        text.Append($"Box office:{movie.BoxOffice}\n");
        text.Append(Ending(movie, savedOn));
        return (DataName("Film data", movie.Name, movie.Year), WithLineEndings(text));
    }

    /// <summary>The names and texts of the series' file and of one file per season.</summary>
    public static IReadOnlyList<(string Name, string Text)> ForSeries(SeriesData series, DateOnly savedOn)
    {
        var text = new StringBuilder();
        text.Append(Heading(series));
        text.Append($"Runtime:   {series.Runtime} min\n");
        text.Append($"Rating:    {PythonText.Format(series.Rating)}\n");
        text.Append($"Votes:     {PythonText.Format(series.Votes)}\n");
        text.Append($"Genres:    {series.Genres}\n");
        text.Append($"Countries: {series.Countries}\n");
        text.Append($"Languages: {series.Languages}\n");
        text.Append($"Writers:   {series.Writers}\n");
        text.Append(Ending(series, savedOn));
        return [(DataName("Series data", series.Name, series.Year), WithLineEndings(text)), .. series.Seasons.Select(ForSeason)];
    }

    /// <summary>True when the saved file has an IMDb id, also the "0" of an unknown one.</summary>
    /// <exception cref="DecoderFallbackException">The file is not UTF-8.</exception>
    public static bool HasImdbId(string parentFolder, string folderName, string title, int year) =>
        ImdbIdLine(SavedPath(parentFolder, folderName, title, year)) is not null;

    /// <summary>The IMDb id in the movie file, or null. It never looks at a series file.</summary>
    /// <exception cref="DecoderFallbackException">The file is not UTF-8.</exception>
    public static string? ReadMovieImdbId(string parentFolder, string folderName, string title, int year) =>
        ImdbIdLine(MoviePath(parentFolder, folderName, title, year)) is { } line ? Value(line) : null;

    /// <summary>
    /// Reads the saved file of a movie or series, or returns null when there is none. As in the Python
    /// version, votes and box office are not read, only the first line of a plot is, and a later line of it
    /// that looks like a field is taken for one.
    /// </summary>
    /// <exception cref="FormatException">A number cannot be read, in the file or in the folder name.</exception>
    /// <exception cref="DecoderFallbackException">The file is not UTF-8.</exception>
    public static MovieData? Read(string parentFolder, string folderName, string title, int year)
    {
        if (ReadLines(SavedPath(parentFolder, folderName, title, year)) is not { } lines)
            return null;

        var movie = new MovieData { Name = title };
        foreach (var line in lines.Skip(1))
        {
            bool Is(string field) => line.StartsWith(field, StringComparison.Ordinal);

            if (Is("Title:")) movie.ImdbName = Value(line);
            else if (Is("MovieID:")) movie.ImdbId = Value(line);
            else if (Is("Year:")) movie.Year = PythonText.ParseInt(Value(line));
            else if (Is("Runtime:")) movie.Runtime = RuntimeValue(line);
            else if (Is("Released:")) movie.Released = Value(line);
            else if (Is("Rating:")) movie.Rating = PythonText.ParseFloat(Value(line));
            else if (Is("Top 250:")) movie.Top250Rank = PythonText.ParseInt(Value(line));
            else if (Is("Genres:")) movie.Genres = Value(line);
            else if (Is("Directors:")) movie.Directors = Value(line);
            else if (Is("Countries:")) movie.Countries = Value(line);
            else if (Is("Languages:")) movie.Languages = Value(line);
            else if (Is("Producers:")) movie.Producers = Value(line);
            else if (Is("Writers:")) movie.Writers = Value(line);
            else if (Is("Cast:")) movie.CastComplete = Value(line);
            else if (Is("Plot:")) movie.Plot = Value(line);
        }

        if (movie.Rating == 0)
            movie.Rating = FolderNames.SavedRating(folderName);
        if (movie.Year == 0)
            movie.Year = FolderNames.SavedYear(folderName);
        return movie;
    }

    private static string DataPath(string kind, string parentFolder, string folderName, string title, int year) =>
        Path.Combine(parentFolder, folderName, DataName(kind, title, year));

    private static string DataName(string kind, string title, int year) =>
        $"{kind} - {PythonText.Strip(title)} ({PythonText.Format(year)}).txt";

    private static string Heading(TitleData data)
    {
        var year = PythonText.Format(data.Year);
        return $"{data.Name} ({year})\nMovieID:   {data.ImdbId}\nTitle:     {data.ImdbName}\nYear:      {year}\n";
    }

    private static string Ending(TitleData data, DateOnly savedOn) =>
        $"Cast:      {data.CastComplete}\nPlot:      {data.Plot ?? "None"}\n"
        + $"Saved on:  {savedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    private static (string Name, string Text) ForSeason(SeasonData season)
    {
        var number = PythonText.Format(season.Number);
        var text = new StringBuilder();
        text.Append($"SeasonID:    {number}\n");
        text.Append($"Num episodes:{PythonText.Format(season.EpisodeCount)}\n");
        foreach (var episode in season.Episodes)
        {
            text.Append($"\nEpisode   : {episode.Title}\n");
            text.Append($"Rating    : {PythonText.Format(episode.Rating)}\n");
            text.Append($"Votes     : {PythonText.Format(episode.Votes)}\n");
            text.Append($"Air date  : {episode.AirDate}\n");
            text.Append($"Year      : {PythonText.Format(episode.Year)}\n");
            text.Append($"Plot      : {episode.Plot}\n");
        }
        return ($"Season {number}.txt", WithLineEndings(text));
    }

    // Python turns every \n into \r\n, also one that already follows a \r in a plot.
    private static string WithLineEndings(StringBuilder text) => text.Replace("\n", "\r\n").ToString();

    /// <summary>The text of a file, also of one from before MoLiM wrote UTF-8; null when it is neither.</summary>
    internal static string? Decode(byte[] bytes)
    {
        string text;
        try
        {
            text = Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // .NET reads the five bytes that cp1252 does not define too.
            if (bytes.Any(b => b is 0x81 or 0x8d or 0x8f or 0x90 or 0x9d))
                return null;
            text = Cp1252.GetString(bytes);
        }
        return text.StartsWith('\ufeff') ? text[1..] : text;
    }

    /// <summary>The bytes of a file.</summary>
    /// <exception cref="EncoderFallbackException">The text holds half of a surrogate pair.</exception>
    internal static byte[] Encode(string text) => Utf8.GetBytes(text);

    private static void Write(IEnumerable<(string Name, string Text)> files, string parentFolder, string folderName)
    {
        foreach (var (name, text) in files)
            File.WriteAllBytes(Path.Combine(parentFolder, folderName, name), Encode(text));
    }

    /// <summary>The lines of a file, each with its \n as Python reads them, or null when it cannot be opened.</summary>
    private static string[]? ReadLines(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        // Lines end with \r\n, \r or \n. Other separators, such as U+2028, are part of the text.
        var lines = Utf8.GetString(bytes).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length - 1; i++)
            lines[i] += "\n";
        return lines;
    }

    private static string? ImdbIdLine(string path) =>
        ReadLines(path) is { Length: > 1 } lines && lines[1].StartsWith("MovieID:", StringComparison.Ordinal)
            ? lines[1]
            : null;

    private static string Value(string line) => PythonText.Strip(PythonText.Slice(line, 10, int.MaxValue));

    private static string RuntimeValue(string line)
    {
        // Without "min" the position is -1, so the end is counted from the end of the line.
        var end = PythonText.Find(line, "min");
        return PythonText.Strip(PythonText.Slice(line, 10, end - 1));
    }
}
