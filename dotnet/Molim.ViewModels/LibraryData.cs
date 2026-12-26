using Molim.Core;
using System.Globalization;
using System.Text.Json;
using Molim.Processing;
using Molim.Reports;
using Molim.Store;

namespace Molim.ViewModels;

/// <param name="LastRead">When its titles were last read; null for never.</param>
/// <param name="IsConnected">Whether it could be read at the last update.</param>
public sealed record SourceState(string Path, DateTimeOffset? LastRead, bool IsConnected);

/// <summary>What is known about the library data besides the database.</summary>
public sealed record LibraryState
{
    public DateTimeOffset? LastUpdate { get; init; }

    /// <summary>MoLiM changed a title after the last update.</summary>
    public bool IsOutOfDate { get; init; }

    public IReadOnlyList<SourceState> Sources { get; init; } = [];
    public IReadOnlyList<Finding> Findings { get; init; } = [];
}

/// <param name="Summary">"5,012 title files read: 4,900 titles, 12 of them new."</param>
/// <param name="Problems">A line for each, with the path. A source that is not connected is in the state instead.</param>
public sealed record UpdateResult(LibraryState State, string Summary, IReadOnlyList<string> Problems);

/// <summary>
/// The data for the statistics: the library database and library.json, in MoLiM's own folder. The source folders are
/// only read.
/// </summary>
public sealed class LibraryData(string dataFolder, TimeProvider? time = null)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, RespectNullableAnnotations = true };

    private readonly string _database = Path.Combine(dataFolder, "library.db");
    private readonly string _state = Path.Combine(dataFolder, "library.json");

    /// <summary>The state from the last time; empty when there is none, or when the file is damaged. The next update makes it again.</summary>
    public LibraryState LoadState()
    {
        try
        {
            if (File.Exists(_state) && JsonSerializer.Deserialize<LibraryState>(File.ReadAllText(_state), Json) is { } state && !state.Sources.Contains(null!) && !state.Findings.Contains(null!))
                return state;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Only the times and the findings are missing then.
        }
        return new();
    }

    /// <returns>What went wrong, or null.</returns>
    public string? SaveState(LibraryState state)
    {
        try
        {
            JsonFile.Save(_state, state, Json);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The date of the update cannot be saved: {e.Message}";
        }
    }

    /// <exception cref="StoreException">The database cannot be read.</exception>
    public IReadOnlyList<LibraryTitle> ReadTitles() => File.Exists(_database) ? OnePlaceOnce(LibraryReader.Read(_database)) : [];

    /// <summary>A folder that was read under a drive letter and under its share is one folder.</summary>
    private static List<LibraryTitle> OnePlaceOnce(IReadOnlyList<LibraryTitle> titles)
    {
        var real = Roots.Resolver();
        return [.. titles.Select(t => t.Folders.Count < 2 ? t : t with { Folders = [.. t.Folders.DistinctBy(real, Paths)] })];
    }

    /// <summary>
    /// Reads all sources into the database. What is known about a source that is not connected stays.
    /// </summary>
    /// <param name="progress">Receives a line now and then.</param>
    /// <exception cref="OperationCanceledException">Nothing was changed.</exception>
    /// <exception cref="StoreException">The database failed. It is as it was before.</exception>
    public UpdateResult Update(LibraryState old, IReadOnlyList<string> sources, Action<string> progress, CancellationToken cancel)
    {
        var problems = new List<string>();
        progress("Looking for the folders");
        var connected = sources.Where(Directory.Exists).ToList();
        cancel.ThrowIfCancellationRequested();

        // The same place under two names is read once, or every title in it would be there twice.
        var read = new List<string>();
        foreach (var source in connected)
        {
            if (read.Find(r => !Paths.Equals(r, source) && Roots.IsSame(r, source)) is { } same)
            {
                problems.Add($"{source} is the same place as {same}, so it was read once.");
                continue;
            }
            if (read.Find(r => Roots.MayBeSame(r, source)) is { } maybe)
                problems.Add($"{source} may be the same place as {maybe}. MoLiM cannot tell. If it is, remove one of them, or its titles are counted twice.");
            read.Add(source);
        }

        var scan = LibraryScan.Run(read, cancel);
        ImportReport report;
        Directory.CreateDirectory(dataFolder);
        try
        {
            using var store = new LibraryStore(_database, time);
            report = LibraryImport.Run(store, read, progress, cancel);
        }
        catch (DirectoryNotFoundException e)
        {
            throw new StoreException($"A folder went away during the update, so nothing was changed: {e.Message}", e);
        }

        // The database is saved; what follows is quick and is not cancelled.
        progress("Checking the titles");
        var titles = ReadTitles();
        var withData = titles.SelectMany(t => t.Folders).ToHashSet(Paths);
        var unread = scan.Problems.Concat(report.Errors).Select(p => p.Path).ToList();
        // An unreadable text file is reported as that, and not as missing.
        var withErrors = report.Errors.Select(e => Path.GetDirectoryName(e.Path)).ToHashSet(Paths);
        var withoutData = scan.TitleFolders.Where(f => !withData.Contains(f) && !withErrors.Contains(f) && !unread.Contains(f, Paths))
            .Select(f => new Finding(FindingKind.NoData, Path.GetDirectoryName(f)!, Path.GetFileName(f), Core.FolderNames.IsSeries(Path.GetFileName(f))));
        var kept = old.Findings.Where(f => sources.Any(s => LibraryReports.IsInside(f.Path, s))
            && (!connected.Exists(s => LibraryReports.IsInside(f.Path, s)) || scan.Problems.Exists(p => LibraryReports.IsInside(f.Folder, p.Path))));

        problems.AddRange(report.FoldersWithoutFiles.Select(f => $"No titles found in {f}. What was known about it stays."));
        problems.AddRange(scan.Problems.Concat(report.Errors).DistinctBy(p => p.Path, Paths).Select(p => $"{p.Path}: {p.Reason}"));
        problems.AddRange(report.SkippedLinks.Where(l => !unread.Contains(l, Paths)).Select(l => $"{l}: a link to another folder is not followed"));

        var now = (time ?? TimeProvider.System).GetUtcNow();
        var failed = scan.Problems.Select(p => p.Path).ToHashSet(Paths);
        var state = new LibraryState
        {
            LastUpdate = now,
            Sources = [.. sources.Select(s => connected.Contains(s) && !failed.Contains(s) ? new SourceState(s, now, true) : new(s, LastRead(s), false))],
            Findings = [.. scan.Findings.Concat(withoutData).Concat(kept).Distinct()],
        };
        if (SaveState(state) is { } problem)
            problems.Add(problem);

        int Sum(SaveOutcome outcome) => report.Movies.GetValueOrDefault(outcome) + report.Series.GetValueOrDefault(outcome);
        var all = report.Movies.Values.Sum() + report.Series.Values.Sum();
        string[] changes = [Changes(Sum(SaveOutcome.Added), "new"), Changes(Sum(SaveOutcome.Updated), "changed"), Changes(report.RemovedLocations, "no longer there")];
        var summary = string.Create(CultureInfo.CurrentCulture, $"{all:N0} {(all == 1 ? "title" : "titles")} read{string.Concat(changes)}.");
        return new(state, summary, problems);

        DateTimeOffset? LastRead(string source) => old.Sources.FirstOrDefault(s => Paths.Equals(s.Path, source))?.LastRead;
        static string Changes(int count, string what) => count == 0 ? "" : string.Create(CultureInfo.CurrentCulture, $", {count:N0} {what}");
    }
}

internal static class JsonFile
{
    /// <summary>First all of it beside the old file, so that a crash cannot leave half a file.</summary>
    public static void Save<T>(string path, T value, JsonSerializerOptions options)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, options));
        File.Move(temporary, path, overwrite: true);
    }
}
