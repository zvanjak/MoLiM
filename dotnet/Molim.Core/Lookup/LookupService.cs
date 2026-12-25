namespace Molim.Core.Lookup;

/// <summary>
/// Looks titles up at OMDb and TMDb and joins the answers. OMDb gives the rating, votes, box office, release
/// date, countries, languages, runtime and plot; TMDb gives the cast, crew, genres and poster, and fills what
/// OMDb does not know. When OMDb fails, except over its key, TMDb alone is asked.
/// </summary>
/// <remarks>
/// A lookup that fails returns null and logs the reason. A joined result is kept in the cache folder and taken
/// from there instead of asking TMDb again; OMDb is always asked, because it gives the id.
/// </remarks>
public sealed class LookupService : ITitleLookup
{
    public static readonly TimeSpan DefaultCacheLifetime = TimeSpan.FromDays(30);

    private readonly OmdbClient _omdb;
    private readonly TmdbClient _tmdb;
    private readonly LookupCache _cache;
    private readonly Action<string>? _log;
    private readonly Action<LookupException>? _failed;

    /// <param name="cacheFolder">Made when needed. Never a folder of the movie library.</param>
    /// <param name="failed">Receives each failure, also when the other service still found the title.</param>
    public LookupService(
        OmdbClient omdb, TmdbClient tmdb, string cacheFolder, TimeSpan? cacheLifetime = null, TimeProvider? time = null, Action<string>? log = null,
        Action<LookupException>? failed = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheFolder);
        (_omdb, _tmdb, _log, _failed) = (omdb, tmdb, log, failed);
        _cache = new LookupCache(cacheFolder, cacheLifetime ?? DefaultCacheLifetime, time ?? TimeProvider.System, log);
    }

    /// <summary>Finds a movie by its title, and by its year unless that is 0.</summary>
    public async Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default)
    {
        title = PythonText.RStrip(title);
        if (title.Length == 0)
            return null;
        int? knownYear = year == 0 ? null : year;
        OmdbTitle omdb;
        try
        {
            omdb = await _omdb.FindMovieAsync(title, knownYear, cancel).ConfigureAwait(false);
        }
        catch (LookupException e) when (e is LookupAuthException or LookupLimitException)
        {
            return Fail<MovieData>(title, e);
        }
        catch (LookupException e)
        {
            Log(title, e);
            return await FindMovieAtTmdbAsync(title, knownYear, cancel).ConfigureAwait(false);
        }
        return await JoinMovieAsync(title, omdb, cancel).ConfigureAwait(false);
    }

    /// <summary>Gets a movie by its IMDb id, in any form that <see cref="ImdbId.Normalize"/> takes.</summary>
    /// <param name="name">The title for the result, as it stands in the folder name.</param>
    public async Task<MovieData?> GetMovieAsync(string? imdbId, string name, CancellationToken cancel = default) =>
        await GetByIdAsync(imdbId, cancel).ConfigureAwait(false) is { } found
            ? await JoinMovieAsync(name.Length > 0 ? name : found.Id, found.Omdb, cancel).ConfigureAwait(false)
            : null;

    /// <summary>Finds a series by its title.</summary>
    public async Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default)
    {
        title = PythonText.RStrip(title);
        if (title.Length == 0)
            return null;
        OmdbTitle omdb;
        try
        {
            omdb = await _omdb.FindSeriesAsync(title, cancel: cancel).ConfigureAwait(false);
        }
        catch (LookupException e) when (e is LookupAuthException or LookupLimitException)
        {
            return Fail<SeriesData>(title, e);
        }
        catch (LookupException e)
        {
            Log(title, e);
            return await FindSeriesAtTmdbAsync(title, cancel).ConfigureAwait(false);
        }
        return await JoinSeriesAsync(title, omdb, cancel).ConfigureAwait(false);
    }

    /// <summary>Gets a series by its IMDb id, in any form that <see cref="ImdbId.Normalize"/> takes.</summary>
    /// <param name="name">The title for the result, as it stands in the folder name.</param>
    public async Task<SeriesData?> GetSeriesAsync(string? imdbId, string name, CancellationToken cancel = default) =>
        await GetByIdAsync(imdbId, cancel).ConfigureAwait(false) is { } found
            ? await JoinSeriesAsync(name.Length > 0 ? name : found.Id, found.Omdb, cancel).ConfigureAwait(false)
            : null;

    private async Task<(string Id, OmdbTitle Omdb)?> GetByIdAsync(string? imdbId, CancellationToken cancel)
    {
        if (ImdbId.Normalize(imdbId) is not { } id)
        {
            _log?.Invoke($"Not an IMDb id: '{imdbId}'");
            return null;
        }
        try
        {
            return (id, await _omdb.GetAsync(id, cancel).ConfigureAwait(false));
        }
        catch (LookupException e)
        {
            Log(id, e);
            return null;
        }
    }

    private async Task<MovieData> JoinMovieAsync(string name, OmdbTitle omdb, CancellationToken cancel)
    {
        if (_cache.LoadMovie(omdb.ImdbId, name) is { } cached)
            return cached;

        var movie = new MovieData { Name = name, BoxOffice = omdb.BoxOffice ?? "" };
        Apply(movie, omdb);
        var (tmdb, failed) = await AtTmdbAsync(omdb.ImdbId, false, _tmdb.GetMovieAsync, c => _tmdb.FindMovieAsync(name, omdb.Year, c), cancel).ConfigureAwait(false);
        if (tmdb is not null)
            Apply(movie, tmdb);
        if (!failed)
            _cache.Store(omdb.ImdbId, movie);
        return movie;
    }

    private async Task<SeriesData> JoinSeriesAsync(string name, OmdbTitle omdb, CancellationToken cancel)
    {
        if (_cache.LoadSeries(omdb.ImdbId, name) is { } cached)
            return cached;

        var series = new SeriesData { Name = name };
        Apply(series, omdb);
        var (tmdb, failed) = await AtTmdbAsync(omdb.ImdbId, true, _tmdb.GetSeriesAsync, c => _tmdb.FindSeriesAsync(name, c), cancel).ConfigureAwait(false);
        if (tmdb is not null)
            await ApplyAsync(series, tmdb, cancel).ConfigureAwait(false);
        if (!failed)
            _cache.Store(omdb.ImdbId, series);
        return series;
    }

    private async Task<MovieData?> FindMovieAtTmdbAsync(string title, int? year, CancellationToken cancel)
    {
        try
        {
            var tmdb = await _tmdb.FindMovieAsync(title, year, cancel).ConfigureAwait(false);
            var movie = new MovieData { Name = title, ImdbId = tmdb.ImdbId ?? "0" };
            Apply(movie, tmdb);
            return movie;
        }
        catch (LookupException e)
        {
            return Fail<MovieData>(title, e);
        }
    }

    private async Task<SeriesData?> FindSeriesAtTmdbAsync(string title, CancellationToken cancel)
    {
        try
        {
            var tmdb = await _tmdb.FindSeriesAsync(title, cancel).ConfigureAwait(false);
            var series = new SeriesData { Name = title, ImdbId = tmdb.ImdbId ?? "0" };
            await ApplyAsync(series, tmdb, cancel).ConfigureAwait(false);
            return series;
        }
        catch (LookupException e)
        {
            return Fail<SeriesData>(title, e);
        }
    }

    public async Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default)
    {
        if (await GetByIdAsync(imdbId, cancel).ConfigureAwait(false) is not { } found || !IsA(found.Omdb, series: false))
            return null;
        var movie = new MovieData { Name = name, BoxOffice = found.Omdb.BoxOffice ?? "" };
        Apply(movie, found.Omdb);
        var (tmdb, _) = await AtTmdbAsync(found.Id, false, _tmdb.GetMovieAsync, null, cancel).ConfigureAwait(false);
        if (tmdb is null)
            return movie;
        Apply(movie, tmdb);
        OnlyFromImdb(movie, found.Omdb);
        if (movie.Rating > 0)
            _cache.Store(found.Id, movie);
        return movie;
    }

    public async Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default)
    {
        if (await GetByIdAsync(imdbId, cancel).ConfigureAwait(false) is not { } found || !IsA(found.Omdb, series: true))
            return null;
        var series = new SeriesData { Name = name };
        Apply(series, found.Omdb);
        var (tmdb, _) = await AtTmdbAsync(found.Id, true, _tmdb.GetSeriesAsync, null, cancel).ConfigureAwait(false);
        if (tmdb is null)
            return series;
        await ApplyAsync(series, tmdb, cancel).ConfigureAwait(false);
        OnlyFromImdb(series, found.Omdb);
        if (series.Rating > 0 && series.Seasons.Count == series.SeasonCount)
            _cache.Store(found.Id, series);
        return series;
    }

    /// <summary>The rating of TMDb is good for a new title, but must not take the place of one from IMDb.</summary>
    private static void OnlyFromImdb(TitleData data, OmdbTitle omdb) => (data.Rating, data.Votes) = (omdb.Rating ?? 0, omdb.Votes ?? 0);

    private bool IsA(OmdbTitle omdb, bool series)
    {
        if (series ? omdb.Type == "series" : omdb.Type is not ("series" or "episode"))
            return true;
        Log(omdb.ImdbId, new LookupNotFoundException($"the id {omdb.ImdbId} is of a{(omdb.Type.StartsWith('e') ? "n" : "")} {(omdb.Type.Length > 0 ? omdb.Type : "title of an unknown kind")}: {omdb.Title}"));
        return false;
    }

    /// <summary>The title at TMDb by its IMDb id, or else by its name; null when TMDb fails.</summary>
    /// <param name="search">Null for by the id only.</param>
    /// <returns>Failed is for no answer; that TMDb does not know the title is an answer.</returns>
    private async Task<(TmdbTitle? Title, bool Failed)> AtTmdbAsync(
        string imdbId, bool series, Func<int, CancellationToken, Task<TmdbTitle>> get, Func<CancellationToken, Task<TmdbTitle>>? search, CancellationToken cancel)
    {
        try
        {
            if (imdbId.Length > 0)
            {
                try
                {
                    var found = await _tmdb.FindAsync(imdbId, cancel).ConfigureAwait(false);
                    if (found.IsSeries == series)
                        return (await get(found.Id, cancel).ConfigureAwait(false), false);
                }
                catch (Exception e) when (e is LookupNotFoundException or ArgumentException)
                {
                    // Search by name instead.
                }
            }
            return search is null
                ? throw new LookupNotFoundException($"TMDb has no {(series ? "series" : "movie")} with the id {imdbId}")
                : (await search(cancel).ConfigureAwait(false), false);
        }
        catch (LookupException e)
        {
            Log(imdbId, e);
            return (null, e is not LookupNotFoundException);
        }
    }

    private static void Apply(TitleData data, OmdbTitle omdb)
    {
        data.ImdbId = omdb.ImdbId.Length > 0 ? omdb.ImdbId : "0";
        data.ImdbName = omdb.Title;
        data.Year = omdb.Year ?? 0;
        data.Rating = omdb.Rating ?? 0;
        data.Votes = omdb.Votes ?? 0;
        data.Released = omdb.Released ?? "";
        data.Countries = omdb.Countries ?? "";
        data.Languages = omdb.Languages ?? "";
        data.Runtime = PythonText.Format(omdb.Runtime ?? 0);
        data.Plot = omdb.Plot ?? "";
    }

    private static void Apply(TitleData data, TmdbTitle tmdb)
    {
        // What OMDb gave stays.
        if (data.ImdbName.Length == 0)
            data.ImdbName = tmdb.Title;
        if (data.Year == 0)
            data.Year = tmdb.Year ?? 0;
        if (data.Runtime == "0")
            data.Runtime = PythonText.Format(tmdb.Runtime ?? 0);
        if (data.Released.Length == 0)
            data.Released = tmdb.Released ?? "";
        if (string.IsNullOrEmpty(data.Plot))
            data.Plot = tmdb.Overview ?? "";
        if (data.Countries.Length == 0)
            data.Countries = string.Join(", ", tmdb.Countries);
        if (data.Languages.Length == 0)
            data.Languages = string.Join(", ", tmdb.Languages);

        // A new release often has no IMDb rating yet, and would become "IMDB-0.0".
        if (data.Rating == 0 && tmdb.Rating is { } rating)
        {
            data.Rating = PythonText.RoundToTenth(rating);
            if (data.Votes == 0)
                data.Votes = tmdb.Votes ?? 0;
        }

        data.CoverUrl = tmdb.PosterUrl ?? "";
        data.Genres = List(tmdb.Genres);
        data.Writers = string.Join(", ", tmdb.Writers);
        data.CastComplete = List(tmdb.Cast);
        data.CastLeads = List(tmdb.CastLeads);
        if (data is MovieData movie)
        {
            movie.Directors = string.Join(", ", tmdb.Directors);
            movie.Producers = string.Join(", ", tmdb.Producers);
        }
    }

    private async Task ApplyAsync(SeriesData series, TmdbTitle tmdb, CancellationToken cancel)
    {
        Apply(series, tmdb);
        series.SeasonCount = tmdb.SeasonCount ?? 0;
        if (tmdb.Id == 0)
            return;
        // Without season 0, the specials.
        for (var number = 1; number <= series.SeasonCount; number++)
        {
            try
            {
                series.Seasons.Add(Season(await _tmdb.GetSeasonAsync(tmdb.Id, number, cancel).ConfigureAwait(false)));
            }
            catch (LookupException e)
            {
                // One missing season must not lose the series.
                Log($"{series.Name}, season {PythonText.Format(number)}", e);
            }
        }
    }

    private static SeasonData Season(TmdbSeason season) => new()
    {
        Number = season.Number,
        Title = season.Name,
        Year = JsonFields.YearOf(season.AirDate) ?? 0,
        Plot = season.Overview ?? "",
        EpisodeCount = season.Episodes.Count,
        Episodes = [.. season.Episodes.Select(e => new EpisodeData
        {
            Number = e.Number,
            Title = e.Name,
            Year = e.Year ?? 0,
            Runtime = e.Runtime ?? 0,
            Rating = e.Rating is { } rating ? PythonText.RoundToTenth(rating) : 0,
            Votes = e.Votes ?? 0,
            Plot = e.Overview ?? "",
            AirDate = e.AirDate ?? "",
        })],
    };

    // The genres and the cast end with a comma in folder names and files.
    private static string List(IReadOnlyList<string> names) => string.Concat(names.Select(n => n + ", "));

    private T? Fail<T>(string title, LookupException e) where T : class
    {
        Log(title, e);
        return null;
    }

    private void Log(string title, LookupException e)
    {
        _log?.Invoke($"{title}: {e.Message}");
        _failed?.Invoke(e);
    }
}
