using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Molim.Processing;

/// <summary>One line of a <see cref="ChangeLog"/> that says what was done.</summary>
internal sealed record LogStep(int Id, DateTimeOffset Time, string Action, string Path, string From, string To, string? Sha256, int? Undoes)
{
    /// <summary>The replaced file: its hash, when it was written, and the name of its copy beside the log.</summary>
    public string? OldSha256 { get; init; }

    public DateTime Written { get; init; }
    public string Backup { get; init; } = "";

    /// <summary>The network share where it was, if any.</summary>
    public string? Share { get; init; }

    /// <summary>The drive went away meanwhile, so nobody knows whether it was done.</summary>
    public bool IsUnsure { get; init; }
}

/// <summary>What an earlier run did with one title, from its log.</summary>
public sealed record RecordedChange
{
    public required string LogPath { get; init; }
    public required DateTimeOffset Time { get; init; }

    /// <summary>The library folder.</summary>
    public required string Root { get; init; }

    /// <summary>The name before; for loose files the one of the folder that they got.</summary>
    public required string OldName { get; init; }

    /// <summary>The name that the change gave.</summary>
    public required string NewName { get; init; }

    public required string Title { get; init; }

    public required bool IsUndone { get; init; }

    /// <summary>It gave the folder another name, or moved files into it. Otherwise only text files changed.</summary>
    public required bool IsRenamed { get; init; }

    internal string? Share { get; init; }

    /// <summary>What is still to be put back, in the order in which it was done.</summary>
    internal IReadOnlyList<LogStep> Steps { get; init; } = [];
}

/// <summary>Reads the logs of the changes. It never writes.</summary>
public static class ChangeHistory
{
    /// <summary>The recent changes, the newest first. A log that cannot be read is left out.</summary>
    /// <param name="most">No further log is read after so many. The changes of one log always come together.</param>
    public static IReadOnlyList<RecordedChange> Read(string logFolder, int most = 50)
    {
        var changes = new List<RecordedChange>();
        try
        {
            if (!Directory.Exists(logFolder))
                return [];
            // The names have the time after the kind: "movies-20261225-181000-000.jsonl".
            foreach (var path in Directory.GetFiles(logFolder, "*.jsonl").OrderByDescending(p => Path.GetFileName(p)[(Path.GetFileName(p).IndexOf('-', StringComparison.Ordinal) + 1)..], StringComparer.Ordinal))
            {
                try
                {
                    changes.AddRange(ReadLog(path));
                }
                catch (ProcessingException)
                {
                    // Something else, or damaged: nothing may be undone with it.
                }
                if (changes.Count >= most)
                    break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return [.. changes.GroupBy(c => c.LogPath).OrderByDescending(l => l.Max(c => c.Time)).SelectMany(l => l.OrderByDescending(c => c.Time))];
    }

    /// <summary>The changes in one log, without what failed or what the run itself has put back.</summary>
    /// <exception cref="ProcessingException">It cannot be read or is no log.</exception>
    internal static IReadOnlyList<RecordedChange> ReadLog(string path)
    {
        string text;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file, Encoding.UTF8);
            text = reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The log of the change cannot be read: {e.Message}");
        }

        var steps = Parse(text, path).Steps;
        var undone = steps.Where(s => s.Undoes is not null).Select(s => s.Undoes!.Value).ToHashSet();
        var changes = new List<RecordedChange>();
        foreach (var group in steps.Where(s => s.Undoes is null).GroupBy(FolderOf, StringComparer.Ordinal))
        {
            var all = group.ToList();
            var isMain = MainOf(all);
            // An empty folder alone is no change of a title.
            if (!all.Any(isMain))
                continue;
            Check(group.Key, all, path);
            var name = Path.GetFileName(group.Key);
            var newName = all.Find(s => s.Action == "rename") is { } rename ? Path.GetFileName(rename.To) : name;
            var left = all.Where(s => !undone.Contains(s.Id)).ToList();
            changes.Add(new RecordedChange
            {
                LogPath = path, Time = all[0].Time, Root = Path.GetDirectoryName(group.Key)!, OldName = name, NewName = newName,
                Share = all[0].Share,
                Title = LibraryPlanner.IsProcessed(newName) ? LibraryContents.Titled(newName).Title : newName,
                IsRenamed = all.Any(s => s.Action is "rename" or "move"), IsUndone = !left.Any(isMain), Steps = left,
            });
        }
        return changes;
    }

    internal static int LastId(string text) => Parse(text, "").LastId;

    /// <summary>The steps without which there is no change any more: new text files count only when there is nothing else.</summary>
    private static Func<LogStep, bool> MainOf(List<LogStep> steps)
    {
        Func<LogStep, bool> main = s => s.Action is "rename" or "move" or "replace";
        return steps.Any(main) ? main : s => s.Action == "write";
    }

    /// <summary>The folder of the title, with the name that it had before it was renamed.</summary>
    private static string FolderOf(LogStep step) => step.Action switch
    {
        "create" => step.Path,
        "write" or "replace" => Path.GetDirectoryName(step.Path) ?? "",
        "move" => Path.GetDirectoryName(step.To) ?? "",
        _ => step.From,
    };

    private static (List<LogStep> Steps, int LastId) Parse(string text, string path)
    {
        var steps = new List<LogStep>();
        var dropped = new HashSet<int>();
        var unsure = new HashSet<int>();
        var last = 0;
        try
        {
            // What follows the last line end is half a line, of a change that never started.
            foreach (var line in text.Split('\n')[..^1].Where(l => l.Trim().Length > 0))
            {
                using var json = JsonDocument.Parse(line);
                var root = json.RootElement;
                var id = root.GetProperty("id").GetInt32();
                last = Math.Max(last, id);
                if (root.TryGetProperty("failed", out _) || root.TryGetProperty("undone", out _))
                {
                    dropped.Add(id);
                    continue;
                }
                if (root.TryGetProperty("unsure", out _))
                {
                    unsure.Add(id);
                    continue;
                }
                string Text(string name) => root.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
                steps.Add(new LogStep(
                    id, DateTimeOffset.Parse(Text("time"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), Text("action"), Text("path"), Text("from"), Text("to"),
                    Text("sha256") is { Length: > 0 } hash ? hash : null, root.TryGetProperty("undoes", out var undoes) ? undoes.GetInt32() : null)
                {
                    OldSha256 = Text("old") is { Length: > 0 } old ? old : null, Backup = Text("backup"), Share = Text("share") is { Length: > 0 } share ? share : null,
                    Written = Text("written") is { Length: > 0 } written ? DateTime.Parse(written, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : default,
                });
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new ProcessingException($"The log is damaged: {path}");
        }
        // Whether something was put back is unsure: then it is unsure whether it is still there.
        foreach (var undo in steps.Where(s => s.Undoes is not null && unsure.Contains(s.Id) && !dropped.Contains(s.Id)))
        {
            dropped.Add(undo.Id);
            unsure.Add(undo.Undoes!.Value);
        }
        return ([.. steps.Where(s => !dropped.Contains(s.Id)).Select(s => unsure.Contains(s.Id) ? s with { IsUnsure = true } : s)], last);
    }

    /// <summary>A log is a file that anybody can edit, so nothing in it may lead out of the title's folder and its library.</summary>
    private static void Check(string folder, List<LogStep> steps, string log)
    {
        var root = Path.GetDirectoryName(folder);
        bool In(string path, string? parent) => WindowsNames.IsPlain(Path.GetFileName(path)) && Path.GetDirectoryName(path) == parent;
        var fits = root is not null && Path.IsPathFullyQualified(folder) && Path.GetFullPath(folder) == folder && In(folder, root)
            && steps.Count(s => s.Action == "rename") <= 1 && steps.Count(s => s.Action == "create") <= 1
            && steps.All(s => s.Action switch
            {
                "create" => s.Path == folder,
                "write" => In(s.Path, folder),
                "replace" => In(s.Path, folder) && In(s.From, folder) && WindowsNames.IsPlain(s.Backup) && s is { Sha256: not null, OldSha256: not null },
                "move" => In(s.From, root) && In(s.To, folder) && Path.GetFileName(s.From) == Path.GetFileName(s.To),
                "rename" => In(s.To, root),
                _ => false,
            });
        if (!fits)
            throw new ProcessingException($"The log is damaged: {log}");
    }
}
