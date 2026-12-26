using System.Text.Json.Serialization;
using Molim.Core;

namespace Molim.Processing;

public enum LibraryKind
{
    Movies,
    Series,
}

public enum PlanStatus
{
    /// <summary>The folder gets its data files and its new name.</summary>
    Rename,

    /// <summary>Loose files get a folder, which already has the name of a processed one.</summary>
    MoveOnly,

    /// <summary>No title was found. The folder keeps its name; loose files still get their folder.</summary>
    NotFound,

    /// <summary>Something is in the way; <see cref="PlannedFolder.Message"/> says what. The folder keeps its name.</summary>
    Blocked,
}

/// <summary>A text file to write into a title's folder, with its line endings.</summary>
public sealed record DataFile(string Name, string Text)
{
    /// <summary>
    /// The hash of the file with this name that it replaces; null for a new one. Only for one title that somebody looks at,
    /// and therefore never in a saved plan.
    /// </summary>
    [JsonIgnore]
    public string? OldSha256 { get; init; }
}

/// <summary>A text file of MoLiM in the folder that gets fresh data.</summary>
/// <param name="Old">What it says now; null for the file of a season.</param>
/// <param name="Losses">What the new one will not have.</param>
internal sealed record ReplacedFile(string Name, TitleText? Old, IReadOnlyList<string> Losses);

/// <summary>What will happen to one folder of the library.</summary>
public sealed record PlannedFolder
{
    /// <summary>The folder now, or the one that the loose files will get.</summary>
    public required string Name { get; init; }

    public required PlanStatus Status { get; init; }

    /// <summary>Loose files that will be moved into a new folder with this name; empty for a folder that exists.</summary>
    public IReadOnlyList<string> LooseFiles { get; init; } = [];

    /// <summary>The new name, only for <see cref="PlanStatus.Rename"/>.</summary>
    public string? NewName { get; init; }

    public IReadOnlyList<DataFile> DataFiles { get; init; } = [];

    [JsonIgnore]
    internal IReadOnlyList<ReplacedFile> Replaced { get; init; } = [];

    /// <summary>Other text files with the data of a title, which stay.</summary>
    [JsonIgnore]
    internal IReadOnlyList<string> OtherFiles { get; init; } = [];

    /// <summary>Why the folder is not renamed, or something worth knowing about a rename.</summary>
    public string? Message { get; init; }

    /// <summary>What the folder or the loose files held when the plan was made.</summary>
    public string Contents { get; init; } = "";

    [JsonIgnore]
    public bool ChangesSomething => LooseFiles.Count > 0 || Status == PlanStatus.Rename;
}

/// <summary>
/// Everything that processing a library folder will do. Making a plan changes nothing in the library. Applying it
/// does what it says and nothing else, without another lookup, also after it was saved and read back.
/// </summary>
public sealed record ProcessingPlan
{
    private const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public required LibraryKind Kind { get; init; }

    /// <summary>The full path of the library folder.</summary>
    public required string Root { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Folders with "IMDB" in their names. They are left alone.</summary>
    public int AlreadyProcessed { get; init; }

    public required IReadOnlyList<PlannedFolder> Folders { get; init; }

    /// <summary>Saves the plan to a new file outside the library.</summary>
    /// <exception cref="ProcessingException">The file exists, or cannot be written.</exception>
    public void Save(string path) => PlanFile.Save(path, Root, this);

    /// <summary>Reads a saved plan.</summary>
    /// <exception cref="ProcessingException">The file cannot be read or is no plan of this version.</exception>
    public static ProcessingPlan Load(string path)
    {
        var plan = PlanFile.Load<ProcessingPlan>(path, p => p.Version == CurrentVersion);
        plan.Check();
        return plan;
    }

    /// <summary>A plan can come from a file, so no name in it may lead out of the library folder.</summary>
    internal void Check()
    {
        foreach (var folder in Folders)
        {
            var names = folder.LooseFiles.Append(folder.Name).Concat(folder.DataFiles.Select(f => f.Name));
            if (folder.NewName is not null)
                names = names.Append(folder.NewName);
            if (names.Any(n => !WindowsNames.IsPlain(n)) || folder.Status == PlanStatus.Rename != folder.NewName is not null)
                throw new ProcessingException($"The plan for '{folder.Name}' is damaged.");
        }
    }
}

/// <summary>Processing could not start. Nothing in the library was changed.</summary>
public class ProcessingException(string message) : Exception(message);

/// <summary>The drive of the library went away. Unlike with the others, something may have been changed before that; the message says so.</summary>
public sealed class LibraryLostException(string message) : ProcessingException(message);
