using System.Net;
using System.Text.Json;

namespace Molim.Core.Lookup;

/// <summary>What TMDb knows of a movie or series. A field it does not know is null or empty.</summary>
public sealed record TmdbTitle
{
    public int Id { get; init; }
    public string? ImdbId { get; init; }
    public string Title { get; init; } = "";
    public string? Overview { get; init; }

    /// <summary>Minutes; for a series, of its first listed episode length.</summary>
    public int? Runtime { get; init; }

    /// <summary>The release or the first air date, "1999-03-30".</summary>
    public string? Released { get; init; }
    public int? Year { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> Countries { get; init; } = [];
    public IReadOnlyList<string> Languages { get; init; } = [];
    public string? PosterUrl { get; init; }

    /// <summary>Not rounded; null when nobody has voted.</summary>
    public double? Rating { get; init; }
    public int? Votes { get; init; }

    /// <summary>The whole cast, in the order of the credits.</summary>
    public IReadOnlyList<string> Cast { get; init; } = [];

    /// <summary>The first few of the cast.</summary>
    public IReadOnlyList<string> CastLeads { get; init; } = [];
    public IReadOnlyList<string> Directors { get; init; } = [];
    public IReadOnlyList<string> Writers { get; init; } = [];

    /// <summary>Producers and executive producers.</summary>
    public IReadOnlyList<string> Producers { get; init; } = [];

    /// <summary>For a series only.</summary>
    public int? SeasonCount { get; init; }
}

public sealed record TmdbSeason
{
    public int Number { get; init; }
    public string Name { get; init; } = "";
    public string? Overview { get; init; }
    public string? AirDate { get; init; }
    public IReadOnlyList<TmdbEpisode> Episodes { get; init; } = [];
}

public sealed record TmdbEpisode
{
    public int Number { get; init; }
    public string Name { get; init; } = "";
    public string? Overview { get; init; }
    public string? AirDate { get; init; }
    public int? Year { get; init; }
    public int? Runtime { get; init; }
    public double? Rating { get; init; }
    public int? Votes { get; init; }
}

/// <summary>TMDb: cast, crew, genres, posters, seasons and episodes.</summary>
/// <remarks>All calls throw <see cref="LookupException"/> or one of its subclasses when they fail.</remarks>
public sealed class TmdbClient
{
    internal const string Address = "https://api.themoviedb.org/3";
    private const string Posters = "https://image.tmdb.org/t/p/w500";

    private readonly ApiConnection _api;
    private readonly int _castLeads;

    /// <param name="castLeads">How many of the cast go into a folder name.</param>
    /// <exception cref="LookupAuthException">The key is empty.</exception>
    public TmdbClient(HttpClient http, string apiKey, ApiOptions? options = null, int castLeads = 5)
    {
        if (string.IsNullOrEmpty(apiKey))
            throw new LookupAuthException($"The TMDb API key is missing. Set {ApiKeys.TmdbVariable} in the environment or in .env.");
        options ??= new ApiOptions();
        _api = new ApiConnection(http, "TMDb", Address, "api_key", apiKey, options.Throttle ?? TimeSpan.FromSeconds(0.05), options);
        _castLeads = Math.Max(1, castLeads);
    }

    /// <summary>The TMDb id of the movie or, when there is no such movie, of the series with an IMDb id.</summary>
    public async Task<(int Id, bool IsSeries)> FindAsync(string imdbId, CancellationToken cancel = default)
    {
        ImdbId.Require(imdbId);
        var data = await GetAsync($"/find/{imdbId}", [("external_source", "imdb_id")], cancel).ConfigureAwait(false);
        if (data.Items("movie_results").Any())
            return (FirstId(data, "movie_results"), false);
        if (data.Items("tv_results").Any())
            return (FirstId(data, "tv_results"), true);
        throw new LookupNotFoundException($"TMDb has nothing for {imdbId}");
    }

    /// <summary>The address of the poster of a title, or null when it has none.</summary>
    public async Task<string?> FindPosterAsync(string imdbId, bool isSeries, CancellationToken cancel = default)
    {
        ImdbId.Require(imdbId);
        var data = await GetAsync($"/find/{imdbId}", [("external_source", "imdb_id")], cancel).ConfigureAwait(false);
        string[] results = isSeries ? ["tv_results", "movie_results"] : ["movie_results", "tv_results"];
        return results.SelectMany(r => data.Items(r)).Select(t => t.Text("poster_path")).FirstOrDefault(p => !string.IsNullOrEmpty(p)) is { } poster ? Posters + poster : null;
    }

    public async Task<TmdbTitle> GetMovieAsync(int id, CancellationToken cancel = default)
    {
        var data = await GetAsync($"/movie/{PythonText.Format(id)}", [("append_to_response", "credits")], cancel).ConfigureAwait(false);
        return Parse(data, "title", "release_date") with
        {
            ImdbId = data.Text("imdb_id"),
            Runtime = data.Int("runtime"),
        };
    }

    public async Task<TmdbTitle> GetSeriesAsync(int id, CancellationToken cancel = default)
    {
        var data = await GetAsync($"/tv/{PythonText.Format(id)}", [("append_to_response", "credits,external_ids")], cancel).ConfigureAwait(false);
        var series = Parse(data, "name", "first_air_date");
        return series with
        {
            ImdbId = data.Field("external_ids")?.Text("imdb_id"),
            Runtime = data.Items("episode_run_time").Where(n => n.ValueKind == JsonValueKind.Number).Select(n => (int?)n.GetDouble()).FirstOrDefault(),
            // "origin_country" is a list of country codes, not of objects.
            Countries = series.Countries.Count > 0 ? series.Countries : [.. data.Items("origin_country").Select(c => JsonFields.AsText(c)).OfType<string>()],
            SeasonCount = data.Int("number_of_seasons"),
        };
    }

    public async Task<TmdbSeason> GetSeasonAsync(int seriesId, int number, CancellationToken cancel = default)
    {
        var data = await GetAsync($"/tv/{PythonText.Format(seriesId)}/season/{PythonText.Format(number)}", [], cancel).ConfigureAwait(false);
        return new TmdbSeason
        {
            Number = data.Int("season_number") ?? 0,
            Name = data.Text("name") ?? "",
            Overview = data.Text("overview"),
            AirDate = data.Text("air_date"),
            Episodes = [.. data.Items("episodes").Select(e => new TmdbEpisode
            {
                Number = e.Int("episode_number") ?? 0,
                Name = e.Text("name") ?? "",
                Overview = e.Text("overview"),
                AirDate = e.Text("air_date"),
                Year = JsonFields.YearOf(e.Text("air_date")),
                Runtime = e.Int("runtime"),
                Rating = e.NonZero("vote_average"),
                Votes = e.Int("vote_count"),
            })],
        };
    }

    public async Task<TmdbTitle> FindMovieAsync(string title, int? year = null, CancellationToken cancel = default)
    {
        List<(string, string)> query = [("query", title)];
        if (year is { } known and not 0)
            query.Add(("year", PythonText.Format(known)));
        return await GetMovieAsync(await SearchAsync("/search/movie", title, query, cancel).ConfigureAwait(false), cancel).ConfigureAwait(false);
    }

    public async Task<TmdbTitle> FindSeriesAsync(string title, CancellationToken cancel = default) =>
        await GetSeriesAsync(await SearchAsync("/search/tv", title, [("query", title)], cancel).ConfigureAwait(false), cancel).ConfigureAwait(false);

    private async Task<int> SearchAsync(string path, string title, List<(string, string)> query, CancellationToken cancel)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        var data = await GetAsync(path, query, cancel).ConfigureAwait(false);
        if (!data.Items("results").Any())
            throw new LookupNotFoundException($"TMDb {path} has no results for '{title}'");
        return FirstId(data, "results");
    }

    private static int FirstId(JsonElement data, string results) =>
        data.Items(results).First().Int("id") ?? throw new LookupException("TMDb returned a result without an id");

    private async Task<JsonElement> GetAsync(string path, List<(string, string)> query, CancellationToken cancel)
    {
        var (status, body) = await _api.GetAsync(path, query, cancel).ConfigureAwait(false);
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _api.Log($"TMDb refused the API key ({(int)status}) for {path}");
            throw new LookupAuthException($"TMDb rejected the API key ({(int)status}).");
        }
        if (status == HttpStatusCode.NotFound)
            throw new LookupNotFoundException($"TMDb 404 for {path}");
        if ((int)status >= 400)
        {
            _api.Log($"TMDb returned HTTP {(int)status} for {path}");
            throw new LookupException($"TMDb HTTP {(int)status}");
        }
        return _api.ParseObject(path, body);
    }

    /// <summary>What a movie and a series have in common.</summary>
    private TmdbTitle Parse(JsonElement data, string title, string released)
    {
        var credits = data.Field("credits") ?? default;
        var cast = credits.Names("cast");
        List<string> Crew(Func<JsonElement, bool> wanted) =>
            [.. credits.Items("crew").Where(wanted).Select(c => c.Text("name")).OfType<string>().Distinct(StringComparer.Ordinal)];
        var languages = data.Names("spoken_languages", "english_name");

        return new TmdbTitle
        {
            Id = data.Int("id") ?? 0,
            Title = data.Text(title) ?? "",
            Overview = data.Text("overview"),
            Released = data.Text(released),
            Year = JsonFields.YearOf(data.Text(released)),
            Genres = data.Names("genres"),
            Countries = data.Names("production_countries"),
            Languages = languages.Count > 0 ? languages : data.Names("spoken_languages"),
            PosterUrl = data.Text("poster_path") is { } poster ? Posters + poster : null,
            Rating = data.NonZero("vote_average"),
            Votes = data.Int("vote_count"),
            Cast = cast,
            CastLeads = [.. cast.Take(_castLeads)],
            Directors = Crew(c => c.Text("job") == "Director"),
            Writers = Crew(c => c.Text("department") == "Writing"),
            Producers = Crew(c => c.Text("job") is "Producer" or "Executive Producer"),
        };
    }
}
