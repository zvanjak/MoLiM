using System.Text.Encodings.Web;
using System.Text.Json;

namespace Molim.Core.Lookup;

/// <summary>
/// Results by IMDb id, one JSON file each, in the format of the Python version: either version can read the
/// other's files.
/// </summary>
internal sealed class LookupCache(string folder, TimeSpan lifetime, TimeProvider time, Action<string>? log)
{
    // As CACHE_VERSION in molim_data/movie_data_service.py.
    private const int Version = 2;

    public MovieData? LoadMovie(string imdbId, string name) => Load(imdbId, "movie", fields =>
    {
        var movie = new MovieData
        {
            Name = name,
            Directors = String(fields, "directors"),
            Producers = String(fields, "producers"),
            BoxOffice = String(fields, "box_office"),
            Top250Rank = fields.Int("top250rank") ?? 0,
        };
        Fill(movie, fields);
        return movie;
    });

    public SeriesData? LoadSeries(string imdbId, string name) => Load(imdbId, "series", fields =>
    {
        var series = new SeriesData
        {
            Name = name,
            SeasonCount = fields.Int("num_seasons") ?? 0,
            Seasons = [.. fields.Items("seasons").Select(s => new SeasonData
            {
                Number = s.Int("seasonID") ?? 0,
                Title = String(s, "title"),
                EpisodeCount = s.Int("num_episodes") ?? 0,
                Year = s.Int("year") ?? 0,
                Plot = String(s, "plot"),
                Episodes = [.. s.Items("episodes").Select(e => new EpisodeData
                {
                    Number = e.Int("episodeId") ?? 0,
                    Title = String(e, "title"),
                    Year = e.Int("year") ?? 0,
                    Runtime = e.Int("runtime") ?? 0,
                    Rating = e.NonZero("rating") ?? 0,
                    Votes = e.Int("votes") ?? 0,
                    Plot = String(e, "plot"),
                    AirDate = String(e, "original_air_date"),
                })],
            })],
        };
        Fill(series, fields);
        return series;
    });

    public void Store(string imdbId, MovieData movie) => Store(imdbId, "movie", json =>
    {
        WriteCommon(json, movie);
        json.WriteString("directors", movie.Directors);
        json.WriteString("producers", movie.Producers);
        json.WriteString("box_office", movie.BoxOffice);
        json.WriteNumber("top250rank", movie.Top250Rank);
    });

    public void Store(string imdbId, SeriesData series) => Store(imdbId, "series", json =>
    {
        WriteCommon(json, series);
        json.WriteNumber("num_seasons", series.SeasonCount);
        json.WriteStartArray("seasons");
        foreach (var season in series.Seasons)
        {
            json.WriteStartObject();
            json.WriteNumber("seasonID", season.Number);
            json.WriteString("title", season.Title);
            json.WriteNumber("num_episodes", season.EpisodeCount);
            json.WriteNumber("year", season.Year);
            json.WriteString("plot", season.Plot);
            json.WriteStartArray("episodes");
            foreach (var episode in season.Episodes)
            {
                json.WriteStartObject();
                json.WriteNumber("episodeId", episode.Number);
                json.WriteString("title", episode.Title);
                json.WriteNumber("movieID", 0);
                json.WriteNumber("year", episode.Year);
                json.WriteNumber("runtime", episode.Runtime);
                WriteRating(json, episode.Rating);
                json.WriteNumber("votes", episode.Votes);
                json.WriteString("plot", episode.Plot);
                json.WriteString("original_air_date", episode.AirDate);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        json.WriteEndArray();
    });

    private static void Fill(TitleData data, JsonElement fields)
    {
        data.ImdbName = String(fields, "imdb_name");
        data.ImdbId = fields.Text("movieID") ?? "0";
        data.Year = fields.Int("year") ?? 0;
        data.Runtime = fields.Text("runtime") ?? "0";
        data.Rating = fields.NonZero("rating") ?? 0;
        data.Votes = fields.Int("votes") ?? 0;
        data.Writers = String(fields, "writers");
        data.Genres = String(fields, "genres");
        data.Countries = String(fields, "countries");
        data.Languages = String(fields, "languages");
        data.CoverUrl = String(fields, "cover_url");
        data.CastLeads = String(fields, "cast_leads");
        data.CastComplete = String(fields, "cast_complete");
        data.Plot = String(fields, "plot");
        data.Released = String(fields, "releaseDate");
    }

    private static void WriteCommon(Utf8JsonWriter json, TitleData data)
    {
        json.WriteString("imdb_name", data.ImdbName);
        if (data.ImdbId == "0")
            json.WriteNumber("movieID", 0);
        else
            json.WriteString("movieID", data.ImdbId);
        json.WriteNumber("year", data.Year);
        json.WriteNumber("runtime", JsonFields.ToInt(data.Runtime) ?? 0);
        WriteRating(json, data.Rating);
        json.WriteNumber("votes", data.Votes);
        json.WriteString("writers", data.Writers);
        json.WriteString("genres", data.Genres);
        json.WriteString("countries", data.Countries);
        json.WriteString("languages", data.Languages);
        json.WriteString("cover_url", data.CoverUrl);
        json.WriteString("cast_leads", data.CastLeads);
        json.WriteString("cast_complete", data.CastComplete);
        json.WriteString("plot", data.Plot);
        json.WriteString("releaseDate", data.Released);
    }

    // "8.0" and not "8": Python would take that for a whole number and write "IMDB-8" in a folder name.
    private static void WriteRating(Utf8JsonWriter json, double rating)
    {
        json.WritePropertyName("rating");
        json.WriteRawValue(PythonText.Format(rating));
    }

    private static string String(JsonElement item, string name) => item.Text(name) ?? "";

    // Only a real id becomes a file name; an answer of the service must not choose the path.
    private string? FilePath(string imdbId) => ImdbId.IsValid(imdbId) ? Path.Combine(folder, imdbId + ".json") : null;

    private T? Load<T>(string imdbId, string kind, Func<JsonElement, T> read) where T : class
    {
        if (FilePath(imdbId) is not { } path || !File.Exists(path))
            return null;
        try
        {
            if (time.GetUtcNow() - File.GetLastWriteTimeUtc(path) > lifetime)
                return null;
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            return root.Int("_v") == Version && root.Text("kind") == kind && root.Field("fields") is { } fields ? read(fields) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Invoke($"The cache file of {imdbId} cannot be read: {e.GetType().Name}");
            return null;
        }
    }

    private void Store(string imdbId, string kind, Action<Utf8JsonWriter> writeFields)
    {
        if (FilePath(imdbId) is not { } path)
            return;
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteNumber("_v", Version);
            json.WriteString("kind", kind);
            json.WriteStartObject("fields");
            writeFields(json);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, buffer.ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"The cache file of {imdbId} cannot be written: {e.GetType().Name}");
        }
    }
}
