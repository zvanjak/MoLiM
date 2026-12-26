using Molim.Core.Lookup;

namespace Molim.ViewModels;

/// <summary>
/// Fills the tiles that are on the screen. Nothing is queued: whoever is free takes the first tile that is wanted now, so
/// what was only scrolled past costs nothing. TMDb is asked only for tiles that stay on the screen for a while.
/// </summary>
/// <param name="makePicture">Makes what the window shows from a picture file; runs in the background. Null when it is no picture.</param>
/// <param name="say">Receives why no more covers are looked for.</param>
/// <param name="sayNotKept">Called when a cover could be kept nowhere.</param>
internal sealed class TileLoader(CoverService covers, Func<byte[], object?> makePicture, Action<string> say, Action sayNotKept)
{
    private const int Readers = 4;
    private const int Downloads = 3;
    private const int MostFailures = 5;

    /// <summary>The number of pictures in memory, some ten screens.</summary>
    internal const int MostPictures = 200;

    private readonly Lock _lock = new();
    private readonly HashSet<Task> _running = [];
    private readonly HashSet<ItemRow> _withPicture = [];
    private readonly List<(ItemRow Row, int Visit)> _due = [];
    private string? _folder;
    private IReadOnlyList<ItemRow> _visible = [];
    private IReadOnlyList<ItemRow> _wanted = [];
    private bool _isActive;
    private bool _isStopped;
    private int _readers;
    private int _downloads;
    private int _failuresInARow;
    private long _shown;

    /// <summary>How long a tile has to stay on the screen before TMDb is asked.</summary>
    internal TimeSpan Stay { get; set; } = TimeSpan.FromMilliseconds(800);

    internal int Pictures
    {
        get
        {
            lock (_lock)
                return _withPicture.Count;
        }
    }

    /// <summary>Only while the tiles can be seen, and no dialog is open that may rename their folders.</summary>
    public void SetActive(bool isActive)
    {
        lock (_lock)
        {
            if (_isActive == isActive)
                return;
            _isActive = isActive;
            foreach (var row in _visible)
                row.Tile.Visit++;
            _due.Clear();
        }
        if (isActive)
            Start(_visible);
    }

    /// <param name="visible">On the screen now, in their order.</param>
    /// <param name="ahead">Those that come next: they are read, and nobody is asked for them.</param>
    public void Show(string folder, IReadOnlyList<ItemRow> visible, IReadOnlyList<ItemRow> ahead)
    {
        List<ItemRow> entered;
        lock (_lock)
        {
            var before = _visible.ToHashSet();
            entered = [.. visible.Where(r => !before.Remove(r))];
            foreach (var row in before)
                row.Tile.Visit++;
            foreach (var row in visible)
                row.Tile.LastShown = ++_shown;
            (_folder, _visible, _wanted) = (folder, visible, [.. visible, .. ahead]);
            if (!_isActive)
                return;
        }
        Start(entered);
    }

    /// <summary>Another folder, so nothing of this is needed any more.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            foreach (var row in _visible)
                row.Tile.Visit++;
            (_visible, _wanted) = ([], []);
            _due.Clear();
            _withPicture.Clear();
        }
    }

    /// <summary>The same folder was read again: the tiles stay as they are until they are loaded anew.</summary>
    public void Replace(IReadOnlyList<ItemRow> old, IReadOnlyList<ItemRow> rows)
    {
        var tiles = new Dictionary<string, ItemRow>(StringComparer.Ordinal);
        foreach (var row in old)
            tiles[row.Item.Name] = row;
        Clear();
        lock (_lock)
        {
            foreach (var row in rows)
            {
                if (!tiles.TryGetValue(row.Item.Name, out var before) || before.Item.State != row.Item.State)
                    continue;
                row.Tile.TakeFrom(before.Tile);
                if (row.Tile.Picture is not null)
                    _withPicture.Add(row);
            }
        }
    }

    /// <summary>Something about these may have changed. They are read again when they are on the screen.</summary>
    public void Reload(IEnumerable<ItemRow> rows)
    {
        lock (_lock)
        {
            foreach (var tile in rows.Select(r => r.Tile))
                (tile.IsLoaded, tile.Version) = (false, tile.Version + 1);
        }
        Start([]);
    }

    /// <summary>Asks TMDb again, after it did not answer or another key was entered.</summary>
    public void Restart()
    {
        lock (_lock)
            (_isStopped, _failuresInARow) = (false, 0);
    }

    /// <summary>For tests and the screenshots.</summary>
    internal async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_lock)
                running = [.. _running];
            if (running.Length == 0)
                return;
            await Task.WhenAll(running);
        }
    }

    private void Run(Func<Task> work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
            _running.Add(done.Task);
        _ = RunAsync();

        async Task RunAsync()
        {
            try
            {
                await work();
            }
            finally
            {
                lock (_lock)
                    _running.Remove(done.Task);
                done.SetResult();
            }
        }
    }

    private void Start(IReadOnlyList<ItemRow> entered)
    {
        foreach (var row in entered)
            WaitForDownload(row);
        while (true)
        {
            lock (_lock)
            {
                if (!_isActive || _readers >= Readers || _wanted.Count(IsUnread) <= _readers)
                    return;
                _readers++;
            }
            Run(ReadAsync);
        }
    }

    private static bool IsUnread(ItemRow row) => !row.Tile.IsLoaded && !row.Tile.IsBusy;

    private async Task ReadAsync()
    {
        while (true)
        {
            ItemRow? row;
            string folder;
            int version;
            lock (_lock)
            {
                row = _isActive ? _wanted.FirstOrDefault(IsUnread) : null;
                if (row is null)
                {
                    _readers--;
                    return;
                }
                (row.Tile.IsBusy, version, folder) = (true, row.Tile.Version, _folder!);
            }
            var tile = row.Tile;
            var content = await Task.Run(() => Read(folder, row));
            bool isWanted;
            lock (_lock)
            {
                (tile.IsBusy, tile.IsLoaded) = (false, tile.Version == version);
                tile.Missing = content.ShouldFetch || content.Known.ForFolder is not null ? content : null;
                // Meanwhile another folder may be shown.
                isWanted = _wanted.Contains(row);
                if (!isWanted)
                    tile.IsLoaded = false;
            }
            if (!isWanted)
                continue;
            tile.Set(content);
            Keep(row);
            WaitForDownload(row);
        }
    }

    private TileContent Read(string folder, ItemRow row)
    {
        var details = DetailsViewModel.Read(folder, row.Item);
        var place = MainViewModel.PlaceOf(folder, row.Item);
        var known = details.HasCover ? covers.Read(details.ImdbId, place) : new KnownCover(null, false);
        return new(details, known, place, details.ImdbId is { } id && covers.ShouldFetch(id, known), known.Image is { } image ? makePicture(image) : null);
    }

    /// <summary>Lets go of the pictures that were not shown for the longest time.</summary>
    private void Keep(ItemRow row)
    {
        List<ItemRow> old = [];
        lock (_lock)
        {
            if (row.Tile.Picture is null)
                _withPicture.Remove(row);
            else
                _withPicture.Add(row);
            if (_withPicture.Count > MostPictures)
            {
                old = [.. _withPicture.Except(_wanted).OrderBy(r => r.Tile.LastShown).Take(MostPictures / 4)];
                foreach (var one in old)
                {
                    _withPicture.Remove(one);
                    (one.Tile.IsLoaded, one.Tile.Version) = (false, one.Tile.Version + 1);
                }
            }
        }
        foreach (var one in old)
            one.Tile.Picture = null;
    }

    // ----------------------------------------------------------------------- //
    // Covers that are missing

    private void WaitForDownload(ItemRow row)
    {
        int visit;
        lock (_lock)
        {
            if (!_isActive || row.Tile.Missing is null || !_visible.Contains(row))
                return;
            visit = row.Tile.Visit;
        }
        Run(async () =>
        {
            await Task.Delay(Stay);
            lock (_lock)
            {
                if (!_isActive || row.Tile.Visit != visit || row.Tile.Missing is null || _due.Contains((row, visit)))
                    return;
                _due.Add((row, visit));
                if (_downloads >= Downloads)
                    return;
                _downloads++;
            }
            await DownloadAsync();
        });
    }

    private async Task DownloadAsync()
    {
        while (true)
        {
            ItemRow row;
            TileContent content;
            bool mayAsk;
            lock (_lock)
            {
                _due.RemoveAll(d => d.Row.Tile.Visit != d.Visit || d.Row.Tile.Missing is null);
                if (_due.Count == 0)
                {
                    _downloads--;
                    return;
                }
                row = _due[0].Row;
                _due.RemoveAt(0);
                (content, row.Tile.Missing, mayAsk) = (row.Tile.Missing!, null, !_isStopped);
            }
            var id = content.Details.ImdbId!;
            var (fetched, picture) = await Task.Run(async () =>
            {
                if (content.Known.ForFolder is { Image: { } kept } stored && content.Place is not null)
                    covers.SaveInFolder(content.Place, id, kept, stored.SavedAt);
                if (!content.ShouldFetch || !mayAsk)
                    return ((FetchedCover?)null, (object?)null);
                var got = await covers.FetchAsync(id, content.Details.IsSeries, content.Place).ConfigureAwait(false);
                return ((FetchedCover?)got, got.Image is { } image ? makePicture(image) : null);
            });
            if (fetched is null)
                continue;
            if (picture is not null)
            {
                bool isWanted;
                lock (_lock)
                {
                    isWanted = _wanted.Contains(row);
                    // The next look finds the saved one.
                    if (!isWanted)
                        row.Tile.IsLoaded = false;
                }
                if (isWanted)
                {
                    (row.Tile.Picture, row.Tile.HasNoPicture) = (picture, false);
                    Keep(row);
                }
            }
            Judge(fetched);
        }
    }

    /// <summary>Stops asking when it is of no use.</summary>
    private void Judge(FetchedCover fetched)
    {
        string? problem = null;
        lock (_lock)
        {
            _failuresInARow = fetched.Answer == CoverAnswer.Failed ? _failuresInARow + 1 : 0;
            if (!_isStopped && (fetched.Answer == CoverAnswer.NoKey || _failuresInARow >= MostFailures))
            {
                _isStopped = true;
                problem = fetched.Answer == CoverAnswer.NoKey ? "Some covers are missing, and MoLiM needs a working TMDb key to get them. Choose API keys, below the source folders."
                    : "TMDb does not answer, so MoLiM stopped looking for missing covers. Choose Refresh to try again.";
            }
        }
        if (problem is not null)
            say(problem);
        if (fetched is { Image: not null, IsKept: false })
            sayNotKept();
    }
}
