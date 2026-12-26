using System.Text;
using Molim.Core;
using Molim.Core.Lookup;

namespace Molim.Processing;

/// <param name="Plan">With one folder.</param>
/// <param name="Found">What the lookup found; null when nothing was found or nothing was looked up.</param>
public sealed record TitleAnalysis(ProcessingPlan Plan, TitleData? Found)
{
    public PlannedFolder Folder => Plan.Folders[0];
}

/// <summary>
/// Looks up every title in a library folder and plans its new name. This is the preview: it only reads the
/// library. Folders with "IMDB" in their names are already processed and are left alone.
/// </summary>
public sealed class LibraryPlanner(ITitleLookup lookup, TimeProvider? time = null)
{
    // Many programs still cannot open a longer path.
    private const int LongestUsualPath = 259;

    private static readonly HashSet<string> VideoExtensions =
    [
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".ts", ".m2ts", ".webm", ".mpg", ".mpeg", ".flv",
    ];

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <param name="progress">Receives the name of each folder before its lookup.</param>
    /// <exception cref="ProcessingException">The folder may not be processed, or cannot be read.</exception>
    public async Task<ProcessingPlan> PlanAsync(LibraryKind kind, string folder, Action<string>? progress = null, CancellationToken cancel = default)
    {
        var (root, taken, planned, todo, processed) = Collect(folder);
        foreach (var item in todo)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(item.Name);
            planned.Add((await PlanTitleAsync(kind, root, item, taken, null, cancel).ConfigureAwait(false)).Folder);
        }
        return new ProcessingPlan { Kind = kind, Root = root, CreatedAt = _time.GetLocalNow(), AlreadyProcessed = processed, Folders = planned };
    }

    /// <summary>Plans one title of a library folder: the same as <see cref="PlanAsync"/>, with a title that the user may have corrected.</summary>
    /// <param name="name">The name of the folder, or for loose files the one that they will get.</param>
    /// <param name="title">What to look up, and the title for the new name.</param>
    /// <param name="year">0 when unknown.</param>
    /// <exception cref="ProcessingException">The folder may not be processed or cannot be read, or the title is no longer there.</exception>
    public async Task<TitleAnalysis> PlanOneAsync(LibraryKind kind, string folder, string name, string title, int year, CancellationToken cancel = default)
    {
        var (root, taken, planned, todo, processed) = Collect(folder);
        TitleData? found = null;
        if (planned.Find(p => p.Name == name) is not { } plan)
        {
            var item = todo.Find(p => p.Name == name) ?? throw new ProcessingException($"'{name}' is no longer there, or has its title already.");
            (plan, found) = await PlanTitleAsync(kind, root, item, taken, (title, year), cancel).ConfigureAwait(false);
        }
        return new(new ProcessingPlan { Kind = kind, Root = root, CreatedAt = _time.GetLocalNow(), AlreadyProcessed = processed, Folders = [plan] }, found);
    }

    private static (string Root, HashSet<string> Taken, List<PlannedFolder> Planned, List<PlannedFolder> Todo, int Processed) Collect(string folder)
    {
        var root = LibraryFolder.Require(folder);
        List<FileSystemInfo> entries;
        try
        {
            entries = [.. LibraryFolder.Entries(root)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The folder cannot be read: {e.Message}");
        }

        // Every name that is there now or will be, so that no two folders can meet.
        var taken = entries.Select(e => e.Name).ToHashSet(LibraryFolder.Names);
        var planned = new List<PlannedFolder>();
        var todo = new List<PlannedFolder>();
        var processed = 0;
        if (LibraryFolder.IsRoot(root))
            entries.RemoveAll(Roots.IsSystem);

        foreach (var entry in entries.OfType<DirectoryInfo>())
        {
            if (IsProcessed(entry.Name))
                processed++;
            else if (LibraryFolder.IsLink(entry))
                planned.Add(new() { Name = entry.Name, Status = PlanStatus.Blocked, Message = "a link to another folder is not processed" });
            else
                todo.Add(new() { Name = entry.Name, Status = PlanStatus.NotFound });
        }
        foreach (var loose in LooseVideos(entries, taken))
            (loose.Status == PlanStatus.Blocked ? planned : todo).Add(loose);
        return (root, taken, planned, todo, processed);
    }

    /// <summary>True for a name that MoLiM gave.</summary>
    internal static bool IsProcessed(string name) => name.Contains("IMDB", StringComparison.Ordinal);

    /// <summary>A new folder for each video at the top of the library, with the files that share its name, such as subtitles.</summary>
    internal static IEnumerable<PlannedFolder> LooseVideos(List<FileSystemInfo> entries, HashSet<string> taken)
    {
        var files = entries.OfType<FileInfo>().Select(f => (f.Name, WindowsNames.Split(f.Name).Stem)).ToList();
        var videos = entries.OfType<FileInfo>()
            .Where(f => VideoExtensions.Contains(WindowsNames.Split(f.Name).Extension.ToLowerInvariant()))
            .Select(f => (f.Name, WindowsNames.Split(f.Name).Stem))
            .Where(v => PythonText.Strip(v.Stem).Length > 0);

        foreach (var group in videos.GroupBy(v => WindowsNames.TrimEnd(v.Stem), LibraryFolder.Names).ToList())
        {
            var stems = group.Select(v => v.Stem).ToHashSet(StringComparer.Ordinal);
            var item = new PlannedFolder
            {
                Name = group.Key,
                Status = PlanStatus.NotFound,
                LooseFiles = [.. files.Where(f => stems.Contains(f.Stem)).Select(f => f.Name)],
            };
            var problem = group.Key.Length == 0 ? "no folder can have this name"
                : taken.Add(group.Key) ? null
                : "the files stay loose, because there is already a folder or file with this name";
            yield return problem is null ? item : new()
            {
                Name = group.First().Name, Status = PlanStatus.Blocked, Message = problem,
            };
        }
    }

    /// <param name="corrected">The title and year to look up, instead of those in the name.</param>
    private async Task<(PlannedFolder Folder, TitleData? Found)> PlanTitleAsync(
        LibraryKind kind, string root, PlannedFolder item, HashSet<string> taken, (string Title, int Year)? corrected, CancellationToken cancel)
    {
        TitleData? found = null;
        return (await PlanAsync().ConfigureAwait(false), found);

        async Task<PlannedFolder> PlanAsync()
        {
            var path = Path.Combine(root, item.Name);
            PlannedFolder Blocked(string message) => item with { Status = PlanStatus.Blocked, Message = message };
            try
            {
                var loose = item.LooseFiles.Count > 0;
                item = item with { Contents = loose ? LibraryFolder.ContentsOf(root, item.LooseFiles) : LibraryFolder.ContentsOf(path) };
                if (IsProcessed(item.Name))
                    return item with { Status = PlanStatus.MoveOnly };

                var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
                var (title, year) = corrected ?? FolderNames.ParseRelease(item.Name, today.Year + 1);
                string newName;
                IReadOnlyList<(string Name, string Text)> files;
                if (kind == LibraryKind.Series)
                {
                    // Folders of series often have no year, so the whole name is the title then.
                    title = title.Length > 0 ? title : item.Name;
                    if (await lookup.FindSeriesAsync(title, cancel).ConfigureAwait(false) is not { } series)
                        return item with { Message = $"no series was found for '{title}'" };
                    found = series;
                    (newName, files) = (FolderNames.ForSeries(series), TitleFiles.ForSeries(series, today));
                }
                else
                {
                    if (title.Length == 0)
                        return item with { Message = "there is no title with a year in the name" };
                    if (await lookup.FindMovieAsync(title, year, cancel).ConfigureAwait(false) is not { } movie)
                        return item with { Message = year == 0 ? $"no movie was found for '{title}'" : $"no movie was found for '{title}' ({PythonText.Format(year)})" };
                    found = movie;
                    (newName, files) = (FolderNames.ForMovie(movie), [TitleFiles.ForMovie(movie, today)]);
                }

                var cleanName = WindowsNames.Clean(newName);
                var dataFiles = files.Select(f => new DataFile(WindowsNames.Clean(f.Name), f.Text)).ToList();
                foreach (var file in dataFiles)
                {
                    TitleFiles.Encode(file.Text);
                    if (item.LooseFiles.Contains(file.Name, LibraryFolder.Names) || LibraryFolder.Exists(Path.Combine(path, file.Name)))
                        return Blocked($"the folder already has a file '{file.Name}', which would be overwritten");
                }
                if (dataFiles.DistinctBy(f => f.Name, LibraryFolder.Names).Count() < dataFiles.Count)
                    return Blocked("the same season was found twice");
                if (dataFiles.Select(f => f.Name).Append(cleanName).FirstOrDefault(n => n.Length > WindowsNames.Longest) is { } tooLong)
                    return Blocked($"a name would be longer than {WindowsNames.Longest} characters: '{tooLong}'");
                if (!taken.Add(cleanName))
                    return Blocked($"there is or will be another folder '{cleanName}'");

                var notes = new List<string>();
                if (cleanName != WindowsNames.TrimEnd(newName))
                    notes.Add("characters that Windows forbids in names were replaced");
                if (Path.Combine(root, cleanName).Length + 1 + dataFiles.Max(f => f.Name.Length) > LongestUsualPath)
                    notes.Add("the path will be longer than 260 characters, which some programs cannot open");
                return item with
                {
                    Status = PlanStatus.Rename, NewName = cleanName, DataFiles = dataFiles, Message = notes.Count > 0 ? string.Join("; ", notes) : null,
                };
            }
            catch (LookupException e)
            {
                return item with { Message = e.Message };
            }
            catch (EncoderFallbackException)
            {
                return Blocked("the name has characters that cannot be saved in a text file");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Without its contents nothing may be done to it.
                return item with { Status = PlanStatus.Blocked, LooseFiles = [], Message = $"cannot be read: {e.Message}" };
            }
        }
    }
}
