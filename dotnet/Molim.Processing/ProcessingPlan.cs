using System.Text.Json;
using System.Text.Json.Serialization;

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
public sealed record DataFile(string Name, string Text);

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

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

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
    public void Save(string path)
    {
        LibraryFolder.RequireOutside(path, Root, "plan");
        try
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(file, this, Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The plan cannot be saved: {e.Message}");
        }
    }

    /// <summary>Reads a saved plan.</summary>
    /// <exception cref="ProcessingException">The file cannot be read or is no plan of this version.</exception>
    public static ProcessingPlan Load(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var plan = JsonSerializer.Deserialize<ProcessingPlan>(file, Json);
            if (plan is not { Version: CurrentVersion })
                throw new ProcessingException($"Not a plan that this version can apply: {path}");
            plan.Check();
            return plan;
        }
        catch (JsonException)
        {
            throw new ProcessingException($"Not a saved plan: {path}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The plan cannot be read: {e.Message}");
        }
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
public sealed class ProcessingException(string message) : Exception(message);
