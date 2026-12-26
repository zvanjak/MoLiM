using System.Collections.Concurrent;
using Molim.Core;
using Molim.Core.Lookup;
using Molim.Processing;
using Molim.Store;

namespace Molim.ViewModels;

/// <summary>How getting many covers went.</summary>
/// <param name="Saved">New and renewed ones.</param>
/// <param name="None">TMDb has no cover for them.</param>
/// <param name="NotAsked">Left when it ended early.</param>
/// <param name="Problem">Why it ended early, or null.</param>
public sealed record CoverRun(int Saved, int None, int Failed, int NotAsked, string? Problem);

/// <summary>
/// The covers of the titles: kept in the library database, and got from TMDb when missing or old. Nothing in the
/// folders of the library is read or changed here, and almost nothing throws: a cover is seldom worth an error.
/// </summary>
public sealed class CoverService(string dataFolder, ILookupSource lookups, TimeProvider? time = null)
{
    /// <summary>Before TMDb's 6 months are over, so that a title that is looked at now and then never loses its cover.</summary>
    internal static readonly TimeSpan RenewAfter = TimeSpan.FromDays(150);

    /// <summary>When to ask again for a title that had none.</summary>
    internal static readonly TimeSpan AskAgainAfter = TimeSpan.FromDays(30);

    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private const int MostFailures = 5;

    private readonly CoverStore _store = new(Path.Combine(dataFolder, "library.db"), time);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Task<FoundCover>> _running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new(StringComparer.Ordinal);

    /// <summary>What the database has, or null.</summary>
    public StoredCover? Read(string imdbId)
    {
        try
        {
            return _store.Read(imdbId);
        }
        catch (StoreException)
        {
            return null;
        }
    }

    /// <summary>Whether TMDb should be asked for the cover of a title that somebody looks at.</summary>
    public bool ShouldFetch(string imdbId, StoredCover? stored) =>
        !(_failed.TryGetValue(imdbId, out var failed) && _time.GetUtcNow() - failed < RetryAfter)
        && (stored is null || IsDue(stored.Image is not null, stored.SavedAt, RenewAfter));

    private bool IsDue(bool hasImage, DateTimeOffset savedAt, TimeSpan renewAfter) => _time.GetUtcNow() - savedAt > (hasImage ? renewAfter : AskAgainAfter);

    /// <summary>Gets one cover and saves it. A title that is asked for twice at the same time is looked up once.</summary>
    /// <returns>The picture, or null.</returns>
    public async Task<byte[]?> FetchAsync(string imdbId, bool isSeries)
    {
        var mine = new TaskCompletionSource<FoundCover>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = _running.GetOrAdd(imdbId, mine.Task);
        if (running == mine.Task)
        {
            var found = new FoundCover(CoverAnswer.Failed);
            try
            {
                found = await GetAsync(imdbId, isSeries, default).ConfigureAwait(false);
            }
            finally
            {
                _running.TryRemove(imdbId, out _);
                mine.SetResult(found);
            }
        }
        return (await running.ConfigureAwait(false)).Image;
    }

    private async Task<FoundCover> GetAsync(string imdbId, bool isSeries, CancellationToken cancel)
    {
        FoundCover found;
        try
        {
            found = await lookups.FindCoverAsync(imdbId, isSeries, cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            found = new(CoverAnswer.Failed);
        }
        if (found.Answer is CoverAnswer.Failed or CoverAnswer.NoKey)
        {
            // Without a key nothing was asked, and it can be entered at any time.
            if (found.Answer == CoverAnswer.Failed)
                _failed[imdbId] = _time.GetUtcNow();
            return found;
        }
        _failed.TryRemove(imdbId, out _);
        return await Task.Run(() => Save(imdbId, isSeries, found.Image, found.Address), CancellationToken.None).ConfigureAwait(false) ? found : NotSaved();

        // Shown all the same, but not asked for again and again.
        FoundCover NotSaved()
        {
            _failed[imdbId] = _time.GetUtcNow();
            return found with { Answer = CoverAnswer.Failed };
        }
    }

    /// <summary>Saves the cover that Analyze showed for a title that got its name. Without one, the title is looked up when it is shown.</summary>
    public Task SaveAsync(TitleData found, byte[]? image) =>
        image is not null && ImdbId.Normalize(found.ImdbId) is { } id && Cover.AddressOf(found.CoverUrl) is { } address
            ? Task.Run(() => Save(id, found is SeriesData, image, address.AbsoluteUri)) : Task.CompletedTask;

    private bool Save(string imdbId, bool isSeries, byte[]? image, string? address)
    {
        try
        {
            _store.Save(imdbId, isSeries ? TitleKind.Series : TitleKind.Movie, image, address);
            return true;
        }
        catch (Exception e) when (e is StoreException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Deletes what TMDb does not allow to be kept any longer.</summary>
    public void RemoveOld()
    {
        try
        {
            _store.RemoveOld();
        }
        catch (StoreException)
        {
            // They are not shown either way, and the next start tries again.
        }
    }

    /// <summary>Those of the titles whose cover is missing or old, each once.</summary>
    /// <param name="renewAfter">How old a cover may be.</param>
    /// <exception cref="StoreException">The database cannot be read.</exception>
    internal IReadOnlyList<(string ImdbId, bool IsSeries)> Missing(IEnumerable<(string ImdbId, bool IsSeries)> titles, TimeSpan? renewAfter = null)
    {
        var known = _store.ReadAll();
        return [.. titles.DistinctBy(t => t.ImdbId, StringComparer.Ordinal).Where(t => !known.TryGetValue(t.ImdbId, out var cover) || IsDue(cover.HasImage, cover.SavedAt, renewAfter ?? RenewAfter))];
    }

    /// <summary>Gets many covers, a few at a time. What was saved stays when it is stopped.</summary>
    /// <param name="progress">Receives the number of titles that are done.</param>
    internal async Task<CoverRun> FetchAllAsync(IReadOnlyList<(string ImdbId, bool IsSeries)> titles, Action<int> progress, CancellationToken cancel)
    {
        var (saved, none, failed, done, inARow) = (0, 0, 0, 0, 0);
        string? problem = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            await Parallel.ForEachAsync(titles, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = stop.Token }, async (title, token) =>
            {
                // Stopping takes a moment, and no more are to be asked meanwhile.
                if (Volatile.Read(ref problem) is not null)
                    return;
                var found = await GetAsync(title.ImdbId, title.IsSeries, token).ConfigureAwait(false);
                switch (found.Answer)
                {
                    case CoverAnswer.NoKey:
                        problem = "MoLiM needs a working TMDb key to get covers. Close this and choose API keys, below the source folders.";
                        await stop.CancelAsync().ConfigureAwait(false);
                        return;
                    case CoverAnswer.Failed:
                        Interlocked.Increment(ref failed);
                        if (Interlocked.Increment(ref inARow) == MostFailures)
                        {
                            problem = "TMDb does not answer, so it ended here. Try again later.";
                            await stop.CancelAsync().ConfigureAwait(false);
                        }
                        break;
                    case CoverAnswer.Found:
                        Interlocked.Increment(ref saved);
                        Interlocked.Exchange(ref inARow, 0);
                        break;
                    default:
                        Interlocked.Increment(ref none);
                        Interlocked.Exchange(ref inARow, 0);
                        break;
                }
                progress(Interlocked.Increment(ref done));
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        return new(saved, none, failed, titles.Count - done, problem);
    }

    /// <summary>The id in the text file of a title folder, or null. The file is only read.</summary>
    internal static (string ImdbId, bool IsSeries)? IdOf(string titleFolder)
    {
        try
        {
            return new DirectoryInfo(titleFolder).EnumerateFiles().OrderBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault(f => TitleFileReader.IsTitleFile(f.Name)) is { } file
                && TitleFileReader.Read(file.FullName) is { ImdbId: { } id } title && ImdbId.Normalize(id) is { } normal ? (normal, title.Kind == TitleKind.Series) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TextFileException)
        {
            return null;
        }
    }
}
