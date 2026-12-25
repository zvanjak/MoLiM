namespace Molim.Core.Lookup;

/// <summary>Finds titles by name. Null means that nothing was found or that the lookup failed.</summary>
public interface ITitleLookup
{
    /// <param name="year">0 when unknown.</param>
    Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default);

    Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default);
}
