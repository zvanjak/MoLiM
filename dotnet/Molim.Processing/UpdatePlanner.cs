using System.Globalization;
using System.Text;
using Molim.Core;
using Molim.Core.Lookup;

namespace Molim.Processing;

/// <summary>What to look through.</summary>
/// <param name="Root">The library folder, or a folder in it.</param>
/// <param name="Titles">The full paths of the title folders, in the root or in the groups in it.</param>
public sealed record UpdateRequest(UpdateKind Kind, string Root, IReadOnlyList<string> Titles)
{
    /// <summary>What could not be read when the title folders were listed.</summary>
    public IReadOnlyList<(string Path, string Reason)> Problems { get; init; } = [];

    /// <summary>For a refresh: only titles that were saved at least so many months ago, or nobody knows when. Null for all.</summary>
    public int? OlderThanMonths { get; init; }
}

/// <param name="Done">How many of the titles are done.</param>
/// <param name="Name">The one that is next.</param>
public sealed record UpdateProgress(int Done, int Total, string Name);

/// <summary>
/// Looks titles up again that already have their names, and plans what to change. This is the preview: it only reads the
/// library. What it plans never loses what a text file has now: a lookup that failed or came back incomplete changes nothing.
/// </summary>
/// <param name="lookups">Makes the lookup, which reports every failure. Not used for the prefixes.</param>
public sealed class UpdatePlanner(Func<Action<LookupException>, ITitleLookup> lookups, TimeProvider? time = null)
{
    private const int LongestUsualPath = 259;

    /// <summary>After so many titles in a row without an answer it makes no sense to ask on.</summary>
    private const int MostFailures = 3;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly List<LookupException> _failures = [];
    private readonly Dictionary<string, HashSet<string>> _taken = new(LibraryFolder.Names);

    /// <summary>The services are free, so a long run asks slowly.</summary>
    public static readonly TimeSpan UsualPace = TimeSpan.FromSeconds(1);

    /// <summary>The pause between two titles.</summary>
    public TimeSpan Pace { get; init; } = UsualPace;

    private DateOnly Today => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    /// <param name="cancel">Ends the lookups. What was found until then is in the plan.</param>
    /// <exception cref="ProcessingException">The folder may not be changed, or a title is not in it.</exception>
    /// <exception cref="MissingKeysException">An API key is not set.</exception>
    public async Task<UpdatePlan> PlanAsync(UpdateRequest request, Action<UpdateProgress>? progress = null, CancellationToken cancel = default)
    {
        var root = LibraryFolder.Require(request.Root);
        foreach (var path in request.Titles)
            RequireInside(path, root);
        var lookup = request.Kind == UpdateKind.Prefixes ? null : lookups(Failed);
        var titles = request.Problems.Select(p => Skipped(Path.GetRelativePath(root, p.Path), p.Reason)).ToList();
        var (upToDate, notLookedUp, done) = (0, 0, 0);
        string? stopped = null;

        // First without lookups: which titles need one.
        var todo = new List<(string Path, DateOnly? SavedOn)>();
        foreach (var path in request.Titles)
        {
            if (cancel.IsCancellationRequested)
            {
                stopped = "It was stopped.";
                notLookedUp = request.Titles.Count;
                return Plan();
            }
            var folder = Path.GetRelativePath(root, path);
            if (request.Kind == UpdateKind.Prefixes)
            {
                if (FolderNames.HasWrongPrefix(Path.GetFileName(path)))
                    titles.Add(PlanPrefix(root, folder));
                else
                    upToDate++;
                continue;
            }
            var title = Read(root, folder);
            if (title.Problem is not null)
                titles.Add(Skipped(folder, title.Problem));
            else if (request.Kind == UpdateKind.Ids)
                Sort(title.Text?.ImdbId is null);
            else if (title.Text?.ImdbId is null)
                titles.Add(Skipped(folder, title.Text is null ? "there is no text file with an IMDb id; find the id first" : "there is no IMDb id in the text file; find it first"));
            else
                Sort(request.OlderThanMonths is not { } months || title.Text.SavedOn is not { } saved || saved <= Today.AddMonths(-months));

            void Sort(bool needsLookup)
            {
                if (needsLookup)
                    todo.Add((path, title.Text?.SavedOn));
                else
                    upToDate++;
            }
        }

        if (titles.Count > 0 && !Directory.Exists(root))
            throw new LibraryLostException($"The connection to {root} was lost. Nothing was changed.");

        // The oldest first: when the daily limit ends it, the next run goes on with the others.
        var inARow = 0;
        foreach (var (path, _) in request.Kind == UpdateKind.Refresh ? [.. todo.OrderBy(t => t.SavedOn ?? DateOnly.MinValue)] : todo)
        {
            var folder = Path.GetRelativePath(root, path);
            progress?.Invoke(new(done, todo.Count, Path.GetFileName(path)));
            TitleUpdate update;
            try
            {
                if (done > 0)
                    await Task.Delay(Pace, _time, cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                update = await PlanTitleAsync(request.Kind, root, folder, null, lookup!, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                stopped = "It was stopped.";
                break;
            }
            if (Failure<LookupLimitException>() is { } limit)
            {
                stopped = limit.Message;
                break;
            }
            if (Failure<LookupAuthException>() is { } auth)
            {
                stopped = $"The API key was not accepted: {auth.Message}";
                break;
            }
            if (update.Status == UpdateStatus.Skipped && !Directory.Exists(root))
            {
                stopped = $"The connection to {root} was lost.";
                break;
            }
            titles.Add(update);
            done++;
            inARow = NoAnswer() is null ? 0 : inARow + 1;
            if (inARow == MostFailures)
            {
                stopped = $"The lookups did not get through for {MostFailures.ToString(CultureInfo.InvariantCulture)} titles in a row. Check the internet connection.";
                break;
            }
        }
        notLookedUp = todo.Count - done;
        return Plan();

        UpdatePlan Plan() => new()
        {
            Kind = request.Kind, Root = root, CreatedAt = _time.GetLocalNow(), Titles = titles, UpToDate = upToDate,
            Stopped = notLookedUp > 0 ? stopped : null, NotLookedUp = notLookedUp,
        };
    }

    /// <summary>
    /// Looks one title up with what the user says that it is. The answer to whether it is the right one is the user's, so
    /// nothing in this plan is doubtful.
    /// </summary>
    /// <param name="folder">The path of the title folder inside the root.</param>
    /// <exception cref="ProcessingException">The folder may not be changed.</exception>
    /// <exception cref="MissingKeysException">An API key is not set.</exception>
    public async Task<(UpdatePlan Plan, TitleData? Found)> PlanOneAsync(string root, string folder, string title, int year, bool isSeries, CancellationToken cancel = default)
    {
        root = LibraryFolder.Require(root);
        RequireInside(Path.Combine(root, folder), root);
        var asked = new Asked(title, year, isSeries);
        var update = await PlanTitleAsync(UpdateKind.Ids, root, folder, asked, lookups(Failed), cancel).ConfigureAwait(false);
        return (new() { Kind = UpdateKind.Ids, Root = root, CreatedAt = _time.GetLocalNow(), Titles = [update] }, asked.Found);
    }

    private sealed class Asked(string title, int year, bool isSeries)
    {
        public (string Title, int Year, bool IsSeries) For { get; } = (title, year, isSeries);
        public TitleData? Found { get; set; }
    }

    private static void RequireInside(string path, string root)
    {
        var full = Path.GetFullPath(path);
        if (!Roots.IsInside(full, root) || full.Length <= Path.TrimEndingDirectorySeparator(root).Length + 1)
            throw new ProcessingException($"This title is not in {root}: {path}");
        LibraryFolder.RequireNoSystem(root, [Path.GetRelativePath(root, full)]);
    }

    private static TitleUpdate Skipped(string folder, string message) => new() { Folder = folder, Status = UpdateStatus.Skipped, Message = message };

    // ----------------------------------------------------------------------- //
    // Failures of the lookups

    private void Failed(LookupException failure)
    {
        lock (_failures)
            _failures.Add(failure);
    }

    private T? Failure<T>() where T : LookupException
    {
        lock (_failures)
            return _failures.OfType<T>().FirstOrDefault();
    }

    /// <summary>That a service does not know a title is an answer.</summary>
    private LookupException? NoAnswer()
    {
        lock (_failures)
            return _failures.Find(f => f is not LookupNotFoundException);
    }

    // ----------------------------------------------------------------------- //
    // One title

    private TitleUpdate PlanPrefix(string root, string folder)
    {
        var name = Path.GetFileName(folder);
        if (FolderNames.RatingOf(name) is not { } rating)
            return Skipped(folder, "there is no rating in the name");
        try
        {
            var path = Path.Combine(root, folder);
            var title = new TitleUpdate { Folder = folder, Status = UpdateStatus.Ready, OldRating = rating, NewRating = rating, Contents = LibraryFolder.ContentsOf(path) };
            var (newName, problem) = Rename(path, FolderNames.WithPrefix(name, rating));
            return newName is null ? Skipped(folder, problem ?? "the name would not change") : title with { NewName = newName };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Skipped(folder, $"cannot be read: {e.Message}");
        }
    }

    /// <summary>The new name when the folder can get it. Otherwise null, with the reason unless it is the name that it has.</summary>
    private (string? Name, string? Problem) Rename(string path, string wanted)
    {
        var name = WindowsNames.Clean(wanted);
        if (LibraryFolder.Names.Equals(name, Path.GetFileName(path)))
            return (null, null);
        if (name.Length > WindowsNames.Longest)
            return (null, $"the new name would be longer than {WindowsNames.Longest.ToString(CultureInfo.InvariantCulture)} characters");
        var parent = Path.GetDirectoryName(path)!;
        if (!_taken.TryGetValue(parent, out var taken))
            _taken[parent] = taken = LibraryFolder.Entries(parent).Select(e => e.Name).ToHashSet(LibraryFolder.Names);
        return taken.Add(name) ? (name, null) : (null, $"there is or will be another folder '{name}'");
    }

    private sealed record TitleFolder(string Contents, bool IsSeries, string? FileName, byte[]? Bytes, TitleText? Text, string? Problem = null);

    private static TitleFolder Read(string root, string folder)
    {
        var path = Path.Combine(root, folder);
        var isSeries = FolderNames.IsSeries(Path.GetFileName(path));
        TitleFolder Problem(string problem) => new("", isSeries, null, null, null, problem);
        try
        {
            if (!Directory.Exists(path))
                return Problem("the folder is gone");
            if (LibraryFolder.IsLink(new DirectoryInfo(path)))
                return Problem("a link to another folder is not changed");
            // Before the file is read, so that a change after that is noticed.
            var contents = LibraryFolder.ContentsOf(path);
            var files = LibraryFolder.Entries(path).OfType<FileInfo>().Select(f => f.Name).Where(IsTitleFile).ToList();
            if (files.Count > 1)
                return Problem($"there are {files.Count.ToString(CultureInfo.InvariantCulture)} text files with the data of a title: {string.Join(", ", files)}");
            if (files.Count == 0)
                return new(contents, isSeries, null, null, null);
            var bytes = File.ReadAllBytes(Path.Combine(path, files[0]));
            if (TextOf(bytes) is not { } text)
                return Problem($"the text file cannot be read as text: {files[0]}");
            return new(contents, files[0].StartsWith("Series", StringComparison.OrdinalIgnoreCase), files[0], bytes, TitleText.Parse(text));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Problem($"cannot be read: {e.Message}");
        }

        static bool IsTitleFile(string name) => name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            && (name.StartsWith("Film data - ", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Series data - ", StringComparison.OrdinalIgnoreCase));
    }

    private static string? TextOf(byte[] bytes) => TitleFiles.Decode(bytes) is { } text && !text.Contains('\0') ? text : null;

    private async Task<TitleUpdate> PlanTitleAsync(UpdateKind kind, string root, string folder, Asked? asked, ITitleLookup lookup, CancellationToken cancel)
    {
        lock (_failures)
            _failures.Clear();
        var path = Path.Combine(root, folder);
        var name = Path.GetFileName(path);
        var old = Read(root, folder);
        if (old.Problem is not null)
            return Skipped(folder, old.Problem);
        if (old.Text is { IsTitle: false } && old.Bytes!.Length > 0)
            return Skipped(folder, $"the text file is not one of MoLiM, so it stays as it is: {old.FileName}");
        if (old.Text?.Unknown is { } unknown)
            return Skipped(folder, $"the text file has a line that MoLiM does not know, so it stays as it is: \"{Short(unknown)}\"");

        var saved = LibraryContents.Titled(name);
        var isSeries = asked?.For.IsSeries ?? old.IsSeries;
        if (old.FileName is not null && old.IsSeries != isSeries)
            return Skipped(folder, $"the folder has the text file of a {(old.IsSeries ? "series" : "movie")}: {old.FileName}. Delete that file first, when it is wrong");
        var (title, year) = asked is null ? (saved.Title, saved.Year ?? 0) : (asked.For.Title, asked.For.Year);
        TitleData? found;
        try
        {
            found = (kind, isSeries) switch
            {
                (UpdateKind.Refresh, false) => await lookup.RefreshMovieAsync(old.Text!.ImdbId!, old.Text.Name ?? title, cancel).ConfigureAwait(false),
                (UpdateKind.Refresh, true) => await lookup.RefreshSeriesAsync(old.Text!.ImdbId!, old.Text.Name ?? title, cancel).ConfigureAwait(false),
                (_, false) => await lookup.FindMovieAsync(title, year, cancel).ConfigureAwait(false),
                (_, true) => await lookup.FindSeriesAsync(title, cancel).ConfigureAwait(false),
            };
        }
        catch (LookupException e)
        {
            Failed(e);
            found = null;
        }
        if (asked is not null)
            asked.Found = found;

        var update = new TitleUpdate
        {
            Folder = folder, Status = UpdateStatus.Ready, Contents = old.Contents,
            OldRating = old.Text?.Rating ?? (FolderNames.RatingOf(name) is > 0 and var rating ? rating : null), OldVotes = old.Text?.Votes,
            FoundTitle = found is null ? null : found.ImdbName.Length > 0 ? found.ImdbName : found.Name, FoundYear = found?.Year is > 0 and var y ? y : null,
            ImdbId = ImdbId.Normalize(found?.ImdbId), NewRating = found?.Rating is > 0 and var r ? r : null, NewVotes = found?.Votes is > 0 and var v ? v : null,
        };
        TitleUpdate Skip(string message) => update with { Status = UpdateStatus.Skipped, Message = message };
        if (NoAnswer() is { } failure)
            return Skip($"the lookup did not get through: {failure.Message}");
        if (found is null)
        {
            return Skip(kind == UpdateKind.Refresh ? $"nothing was found for {old.Text!.ImdbId}: {Failure<LookupNotFoundException>()?.Message ?? "no answer"}"
                : $"no {(isSeries ? "series" : "movie")} was found for \"{title}\"{(year > 0 && !isSeries ? $" ({PythonText.Format(year)})" : "")}");
        }
        if (update.ImdbId is null)
            return Skip("it was found, but without an IMDb id");
        if (update.NewRating is null)
            return Skip("it was found, but without a rating, so everything stays as it is");
        if (found.CastComplete.Length == 0)
            return Skip("it was found, but without the cast, so everything stays as it is");
        if (found is SeriesData s && (s.SeasonCount == 0 || s.Seasons.Count < s.SeasonCount))
            return Skip("it was found, but without all its seasons, so everything stays as it is");
        try
        {
            return Plan(update, found, old, path, saved, kind, asked is not null);
        }
        catch (EncoderFallbackException)
        {
            return Skip("what was found has characters that cannot be saved in a text file");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Skip($"cannot be read: {e.Message}");
        }
    }

    private TitleUpdate Plan(TitleUpdate update, TitleData found, TitleFolder old, string path, LibraryItem saved, UpdateKind kind, bool isConfirmed)
    {
        var notes = new List<string>();
        var sameTitle = SameTitle(found.ImdbName, saved.Title) || (old.Text is { } t && (SameTitle(found.ImdbName, t.ImdbName) || SameTitle(found.ImdbName, t.Name ?? "")));
        var sameYear = saved.Year is { } year && year == found.Year;
        string[] doubts = [sameTitle ? "" : "another title", saved.Year is null ? "no year in the name" : sameYear ? "" : "another year"];
        // An id is an id: only when nothing fits it is likely the wrong one.
        var doubt = isConfirmed || (kind == UpdateKind.Refresh && (sameTitle || sameYear)) ? "" : string.Join(", ", doubts.Where(d => d.Length > 0));

        // What an old file knows is only of use when it is about the same title.
        if (sameTitle || kind == UpdateKind.Refresh)
            old.Text?.FillGaps(found);

        IReadOnlyList<(string Name, string Text)> files = found is SeriesData series ? TitleFiles.ForSeries(series, Today) : [TitleFiles.ForMovie((MovieData)found, Today)];
        var changes = new List<FileChange>();
        var (fileName, text) = (WindowsNames.Clean(files[0].Name), files[0].Text);
        if (old.Text is null)
        {
            changes.Add(new(fileName, text));
        }
        else
        {
            if ((sameTitle || kind == UpdateKind.Refresh) && old.Text.LostIn(text) is { } lost)
                return update with { Status = UpdateStatus.Skipped, Message = $"the text file has something that would be lost, so everything stays as it is: {lost}" };
            // A refresh is about what is in the file, and not about its name.
            if (kind == UpdateKind.Refresh || LibraryFolder.Names.Equals(fileName, old.FileName))
                fileName = old.FileName!;
            changes.Add(new(fileName, old.Text.WithAdded(text), old.FileName, ChangeLog.HashOf(old.Bytes!)));
        }
        if (found is SeriesData seasons)
        {
            foreach (var (season, (seasonFile, seasonText)) in seasons.Seasons.Zip(files.Skip(1)))
            {
                var seasonPath = Path.Combine(path, seasonFile);
                if (!File.Exists(seasonPath))
                {
                    changes.Add(new(seasonFile, seasonText));
                    continue;
                }
                var bytes = File.ReadAllBytes(seasonPath);
                var oldText = TextOf(bytes);
                if (oldText == seasonText)
                    continue;
                if ((oldText is null ? "it cannot be read" : TitleText.WhyKeepSeason(oldText, season)) is { } why)
                    notes.Add($"{seasonFile} stays, because {why}");
                else
                    changes.Add(new(seasonFile, seasonText, seasonFile, ChangeLog.HashOf(bytes)));
            }
            if (kind == UpdateKind.Refresh && SeasonsIn(saved.Name) is { } count && count != seasons.SeasonCount)
                notes.Add($"the name says {PythonText.Format(count)} seasons, and there are {PythonText.Format(seasons.SeasonCount)}");
        }
        if (changes.DistinctBy(f => f.Name, LibraryFolder.Names).Count() < changes.Count)
            return update with { Status = UpdateStatus.Skipped, Message = "the same season was found twice" };
        foreach (var file in changes)
        {
            TitleFiles.Encode(file.Text);
            if (file.Name.Length > WindowsNames.Longest)
                return update with { Status = UpdateStatus.Skipped, Message = "the name of the text file would be too long" };
            if (!LibraryFolder.Names.Equals(file.Name, file.Replaces) && LibraryFolder.Exists(Path.Combine(path, file.Name)))
                return update with { Status = UpdateStatus.Skipped, Message = $"there is another '{file.Name}' in the folder" };
        }

        string? wanted;
        if (kind == UpdateKind.Refresh)
        {
            // Only the rating and its prefix: the rest of the name can be the user's own.
            wanted = FolderNames.RatingOf(saved.Name) is not { } rating ? null
                : rating == found.Rating && !FolderNames.HasWrongPrefix(saved.Name) ? saved.Name : FolderNames.WithRating(saved.Name, found.Rating);
            if (wanted is null)
                notes.Add("the folder keeps its name, because there is no rating in it");
        }
        else
        {
            wanted = found is SeriesData x ? FolderNames.ForSeries(x) : FolderNames.ForMovie((MovieData)found);
        }
        string? newName = null;
        if (wanted is not null)
        {
            (newName, var problem) = Rename(path, wanted);
            if (problem is not null)
                notes.Add($"the folder keeps its name, because {problem}");
        }
        if (newName is not null && Path.GetDirectoryName(path)!.Length + newName.Length + 2 + changes.Max(f => f.Name.Length) > LongestUsualPath)
            notes.Add("the path will be longer than 260 characters, which some programs cannot open");

        return update with
        {
            Status = doubt.Length > 0 ? UpdateStatus.Doubtful : UpdateStatus.Ready, Doubt = doubt.Length > 0 ? doubt : null,
            NewName = newName, Files = changes, Message = notes.Count > 0 ? string.Join("; ", notes) : null,
        };
    }

    private static int? SeasonsIn(string name)
    {
        var part = FolderNames.IsSeries(name) ? name[..name.LastIndexOf(" season", StringComparison.Ordinal)].Split(' ', ',')[^1] : "";
        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;
    }

    private static string Short(string text) => text.Length > 60 ? text[..60] + "…" : text;

    /// <summary>The same letters and digits, whatever the case, the marks and what stands between them: "Šuma: 2" is "suma 2".</summary>
    internal static bool SameTitle(string a, string b)
    {
        return Plain(a) is { Length: > 0 } x && x == Plain(b);

        static string Plain(string text) => string.Concat(text.Replace("&", "and", StringComparison.Ordinal).Replace('đ', 'd').Replace('Đ', 'd').Normalize(NormalizationForm.FormD)
            .Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }
}
