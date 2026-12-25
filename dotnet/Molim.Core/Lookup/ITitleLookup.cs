namespace Molim.Core.Lookup;

/// <summary>Finds titles by name. Null means that nothing was found or that the lookup failed.</summary>
public interface ITitleLookup
{
    /// <param name="year">0 when unknown.</param>
    Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default);

    Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default);

    /// <summary>
    /// Asks for a movie again by its IMDb id: never by its title, and without the results kept from before. What the id
    /// is not a movie of is not taken.
    /// </summary>
    /// <param name="name">The title for the result, as it stands in the folder name.</param>
    Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default);

    /// <summary>The same for a series.</summary>
    Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default);
}
