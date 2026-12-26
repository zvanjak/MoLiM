using System.Collections.Concurrent;
using Molim.Core;
using Molim.Core.Lookup;
using Molim.Processing;
using Molim.Store;

namespace Molim.ViewModels;

/// <summary>Where the cover.jpg of a title belongs.</summary>
/// <param name="Root">The library folder that the title is in.</param>
/// <param name="Folder">The folder of the title.</param>
public sealed record CoverPlace(string Root, string Folder);

/// <summary>What is known about a cover without asking anybody.</summary>
/// <param name="IsDue">It is missing or old, so TMDb may be asked.</param>
/// <param name="ForFolder">The kept copy that the title's folder does not have yet.</param>
public sealed record KnownCover(byte[]? Image, bool IsDue, StoredCover? ForFolder = null);

/// <param name="IsKept">False when the picture is only shown, and has to be loaded again after a restart.</param>
public sealed record FetchedCover(byte[]? Image, bool IsKept, CoverAnswer Answer);

/// <summary>One cover for all folders that hold the title.</summary>
/// <param name="Stored">The kept copy, when only the folders lack it.</param>
internal sealed record CoverJob(string ImdbId, bool IsSeries, IReadOnlyList<CoverPlace> Places, StoredCover? Stored);

/// <summary>How getting many covers went.</summary>
/// <param name="Saved">Downloaded, new and renewed ones.</param>
/// <param name="Copied">Written in the folder from MoLiM's own copy, without a download.</param>
/// <param name="None">TMDb has no cover for them.</param>
/// <param name="NotInFolder">Kept in the database only, because the folder could not be written.</param>
/// <param name="NotAsked">Left when it ended early.</param>
/// <param name="Problem">Why it ended early, or null.</param>
public sealed record CoverRun(int Saved, int Copied, int None, int Failed, int NotInFolder, int NotAsked, string? Problem);

/// <summary>
/// The covers of the titles. The first one that there is counts: cover.jpg in the title's folder, the copy in the library
/// database, and only then TMDb. What came from TMDb is kept in both places. A cover is never worth an error: what
/// cannot be read is missing, and what cannot be written is told by the result.
/// </summary>
public sealed class CoverService(string dataFolder, ILookupSource lookups, TimeProvider? time = null)
{
    /// <summary>Before TMDb's 6 months are over.</summary>
    internal static readonly TimeSpan RenewAfter = TimeSpan.FromDays(150);

    /// <summary>When to ask again for a title that had none.</summary>
    internal static readonly TimeSpan AskAgainAfter = TimeSpan.FromDays(30);

    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private const int MostFailures = 5;
    private const int MostUnkept = 200;

    private readonly CoverStore _store = new(Path.Combine(dataFolder, "library.db"), time);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Task<(FoundCover Found, bool IsKept, DateTimeOffset SavedAt)>> _running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new(StringComparer.Ordinal);

    // What could be kept nowhere is at least not loaded again while MoLiM runs.
    private readonly ConcurrentDictionary<string, byte[]> _unkept = new(StringComparer.Ordinal);

    /// <param name="imdbId">Null when unknown: then only the file in the folder can be shown.</param>
    /// <param name="place">Null when the title has no folder.</param>
    public KnownCover Read(string? imdbId, CoverPlace? place)
    {
        var file = place is null ? new CoverFileContent(true) : CoverFile.Read(place.Folder);
        var isOther = false;
        if (file.Image is not null)
        {
            var ours = Try(() => _store.ReadFiles(file.Hash)) ?? [];
            // Somebody's own picture is always right.
            if (ours.Count == 0 || imdbId is null)
                return new(file.Image, false);
            if (ours.Where(o => o.ImdbId == imdbId).Select(o => (DateTimeOffset?)o.SavedAt).FirstOrDefault() is { } savedAt)
                return new(file.Image, IsDue(true, savedAt, RenewAfter));
            // The folder was taken for another title before, and this is still the cover of that one.
            isOther = true;
        }
        if (imdbId is null)
            return new(null, false);
        if (Try(() => _store.Read(imdbId)) is { } stored)
            return new(stored.Image, IsDue(stored.Image is not null, stored.SavedAt, RenewAfter), stored.Image is not null && Cover.IsJpeg(stored.Image) && (!file.Exists || isOther) ? stored : null);
        return _unkept.TryGetValue(imdbId, out var image) ? new(image, false) : new(null, true);
    }

    /// <summary>Whether TMDb should be asked for the cover of a title that somebody looks at.</summary>
    public bool ShouldFetch(string imdbId, KnownCover known) =>
        known.IsDue && !(_failed.TryGetValue(imdbId, out var failed) && _time.GetUtcNow() - failed < RetryAfter);

    /// <summary>Lets TMDb be asked again at once, because the user wants it.</summary>
    public void ForgetFailures() => _failed.Clear();

    private bool IsDue(bool hasImage, DateTimeOffset savedAt, TimeSpan renewAfter) => _time.GetUtcNow() - savedAt > (hasImage ? renewAfter : AskAgainAfter);

    /// <summary>Gets one cover and keeps it. A title that is asked for twice at the same time is looked up once.</summary>
    public async Task<FetchedCover> FetchAsync(string imdbId, bool isSeries, CoverPlace? place)
    {
        var mine = new TaskCompletionSource<(FoundCover, bool, DateTimeOffset)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = _running.GetOrAdd(imdbId, mine.Task);
        if (running == mine.Task)
        {
            var now = _time.GetUtcNow();
            (FoundCover, bool, DateTimeOffset) got = (new(CoverAnswer.Failed), false, now);
            try
            {
                // The list, the thumbnails and the details may all want it, one just after the other.
                if (Try(() => _store.Read(imdbId)) is { Image: not null } stored && !IsDue(true, stored.SavedAt, RenewAfter))
                {
                    got = (new(CoverAnswer.Found, stored.Image, stored.Address), true, stored.SavedAt);
                }
                else
                {
                    var (answer, isSaved) = await GetAsync(imdbId, isSeries, default).ConfigureAwait(false);
                    got = (answer, isSaved, now);
                }
            }
            finally
            {
                _running.TryRemove(imdbId, out _);
                mine.SetResult(got);
            }
        }
        var (found, isKept, savedAt) = await running.ConfigureAwait(false);
        if (found.Image is not { } image)
            return new(null, true, found.Answer);
        isKept |= place is not null && await Task.Run(() => SaveInFolder(place, imdbId, image, savedAt)).ConfigureAwait(false) == CoverFileResult.Saved;
        if (!isKept && _unkept.Count < MostUnkept)
            _unkept[imdbId] = image;
        return new(image, isKept, CoverAnswer.Found);
    }

    /// <returns>Whether the picture is in the database.</returns>
    private async Task<(FoundCover Found, bool IsKept)> GetAsync(string imdbId, bool isSeries, CancellationToken cancel)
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
        // Without a key nothing was asked, and it can be entered at any time.
        if (found.Answer == CoverAnswer.NoKey)
            return (found, false);
        var isKept = found.Answer != CoverAnswer.Failed && await Task.Run(() => SaveInDatabase(imdbId, isSeries, found.Image, found.Address, _time.GetUtcNow()), CancellationToken.None).ConfigureAwait(false);
        // Also when TMDb took a cover away: the old one stays, and is not to be asked for at every click.
        if (found.Answer == CoverAnswer.Found)
            _failed.TryRemove(imdbId, out _);
        else
            _failed[imdbId] = _time.GetUtcNow();
        return (found, isKept);
    }

    /// <summary>The kept picture, when it is the one that a lookup found, so that it need not be loaded again.</summary>
    internal StoredCover? FindKept(TitleData found) =>
        ImdbId.Normalize(found.ImdbId) is { } id && Cover.AddressOf(found.CoverUrl) is { } address && Try(() => _store.Read(id)) is { Image: not null } stored
        && stored.Address == address.AbsoluteUri && !IsDue(true, stored.SavedAt, RenewAfter) ? stored : null;

    /// <summary>Keeps the cover that Analyze showed for a title that got its name. Without one, the title is looked up when it is shown.</summary>
    /// <param name="savedAt">When TMDb sent it; null for just now.</param>
    public Task SaveAsync(TitleData found, byte[]? image, DateTimeOffset? savedAt, CoverPlace place)
    {
        if (image is null || ImdbId.Normalize(found.ImdbId) is not { } id || Cover.AddressOf(found.CoverUrl) is not { } address)
            return Task.CompletedTask;
        return Task.Run(() =>
        {
            var time = savedAt ?? _time.GetUtcNow();
            SaveInDatabase(id, found is SeriesData, image, address.AbsoluteUri, time);
            SaveInFolder(place, id, image, time);
        });
    }

    private bool SaveInDatabase(string imdbId, bool isSeries, byte[]? image, string? address, DateTimeOffset savedAt)
    {
        try
        {
            _store.Save(imdbId, isSeries ? TitleKind.Series : TitleKind.Movie, image, address, savedAt);
            return true;
        }
        catch (Exception e) when (e is StoreException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Writes cover.jpg in the folder of a title, unless one from somebody else is there.</summary>
    internal CoverFileResult SaveInFolder(CoverPlace place, string imdbId, byte[] image, DateTimeOffset savedAt)
    {
        if (!Cover.IsJpeg(image))
            return CoverFileResult.NotOurs;
        // The same picture from somebody else stays somebody else's.
        if (CoverFile.Read(place.Folder) is { Image: not null } there && !IsOurs(there.Hash))
            return CoverFileResult.NotOurs;
        try
        {
            // First, so that no file of MoLiM is ever taken for somebody else's.
            _store.SaveFile(ChangeUndoer.HashOf(image), imdbId, savedAt);
        }
        catch (StoreException)
        {
            return CoverFileResult.NotPossible;
        }
        return CoverFile.Save(place.Root, place.Folder, image, IsOurs);
    }

    /// <summary>Whether MoLiM wrote the cover.jpg with this hash.</summary>
    public bool IsOurs(string hash) => Try(() => _store.ReadFiles(hash)) is { Count: > 0 };

    private static T? Try<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (StoreException)
        {
            return null;
        }
    }

    /// <summary>Deletes the pictures in the database that TMDb does not allow to be kept any longer. Files in the library stay.</summary>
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

    /// <summary>What has to be done so that all titles have a cover in their folder, each title once.</summary>
    /// <param name="renewAfter">How old a cover may be.</param>
    /// <exception cref="StoreException">The database cannot be read.</exception>
    internal IReadOnlyList<CoverJob> Missing(IEnumerable<(string ImdbId, bool IsSeries, CoverPlace Place)> titles, TimeSpan? renewAfter = null, CancellationToken cancel = default)
    {
        var age = renewAfter ?? RenewAfter;
        // Only then the files themselves have to be read, which takes a while on a network drive.
        var hasOld = _store.HasFilesBefore(_time.GetUtcNow() - age);
        var known = _store.ReadAll();
        var jobs = new List<CoverJob>();
        foreach (var title in titles.GroupBy(t => t.ImdbId, StringComparer.Ordinal))
        {
            cancel.ThrowIfCancellationRequested();
            var isDue = !known.TryGetValue(title.Key, out var cover) || IsDue(cover.HasImage, cover.SavedAt, age);
            var (without, old) = (new List<CoverPlace>(), new List<CoverPlace>());
            foreach (var (_, _, place) in title)
            {
                if (!CoverFile.Exists(place.Folder))
                    without.Add(place);
                else if (hasOld && CoverFile.Read(place.Folder) is { Image: not null } file
                    && _store.ReadFiles(file.Hash) is { Count: > 0 } ours && ours.All(o => IsDue(true, o.SavedAt, age)))
                    old.Add(place);
            }
            if (without.Count + old.Count == 0)
                continue;
            List<CoverPlace> places = [.. without, .. old];
            if (isDue)
                jobs.Add(new(title.Key, title.First().IsSeries, places, null));
            else if (cover.HasImage && _store.Read(title.Key) is { Image: { } image } stored && Cover.IsJpeg(image))
                jobs.Add(new(title.Key, title.First().IsSeries, places, stored with { Image = null }));
        }
        return jobs;
    }

    /// <summary>Gets many covers, a few at a time. What was saved stays when it is stopped.</summary>
    /// <param name="progress">Receives the number of titles that are done.</param>
    internal async Task<CoverRun> FetchAllAsync(IReadOnlyList<CoverJob> jobs, Action<int> progress, CancellationToken cancel)
    {
        var (saved, copied, none, failed, notInFolder, done, inARow) = (0, 0, 0, 0, 0, 0, 0);
        string? problem = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = stop.Token }, async (job, token) =>
            {
                // Stopping takes a moment, and no more are to be asked meanwhile.
                if (Volatile.Read(ref problem) is not null)
                    return;
                bool Place(byte[] image, DateTimeOffset savedAt)
                {
                    var results = job.Places.Select(p => SaveInFolder(p, job.ImdbId, image, savedAt)).ToList();
                    if (results.Contains(CoverFileResult.NotPossible))
                        Interlocked.Increment(ref notInFolder);
                    return results.Contains(CoverFileResult.Saved);
                }
                if (job.Stored is not null)
                {
                    if (Try(() => _store.Read(job.ImdbId)) is { Image: { } image } stored && Place(image, stored.SavedAt))
                        Interlocked.Increment(ref copied);
                    progress(Interlocked.Increment(ref done));
                    return;
                }
                var (found, isKept) = await GetAsync(job.ImdbId, job.IsSeries, token).ConfigureAwait(false);
                switch (found.Answer)
                {
                    case CoverAnswer.NoKey:
                        problem = "MoLiM needs a working TMDb key to get covers. Close this and choose API keys, below the source folders.";
                        await stop.CancelAsync().ConfigureAwait(false);
                        return;
                    case CoverAnswer.Found when Place(found.Image!, _time.GetUtcNow()) || isKept:
                        Interlocked.Increment(ref saved);
                        Interlocked.Exchange(ref inARow, 0);
                        break;
                    case CoverAnswer.None:
                        Interlocked.Increment(ref none);
                        Interlocked.Exchange(ref inARow, 0);
                        break;
                    default:
                        Interlocked.Increment(ref failed);
                        if (Interlocked.Increment(ref inARow) == MostFailures)
                        {
                            problem = found.Answer == CoverAnswer.Found ? "The covers cannot be saved, so it ended here. The database of MoLiM cannot be written."
                                : "TMDb does not answer, so it ended here. Try again later.";
                            await stop.CancelAsync().ConfigureAwait(false);
                        }
                        break;
                }
                progress(Interlocked.Increment(ref done));
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        return new(saved, copied, none, failed, notInFolder, jobs.Count - done, problem);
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
