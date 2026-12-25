using System.Text.Json.Serialization;

namespace Molim.Processing;

/// <summary>What can be done with titles that already have their names.</summary>
public enum UpdateKind
{
    /// <summary>The prefix (___, __, _, none or zzz_) that fits the rating in the name. Without lookups.</summary>
    Prefixes,

    /// <summary>The data of titles whose text file is missing or has no IMDb id, looked up by title and year.</summary>
    Ids,

    /// <summary>The data again, by the IMDb id in the text file.</summary>
    Refresh,
}

public enum UpdateStatus
{
    Ready,

    /// <summary>It may be another title. <see cref="TitleUpdate.Doubt"/> says why. Only somebody who looked at it may make it ready.</summary>
    Doubtful,

    /// <summary>Nothing will be done; <see cref="TitleUpdate.Message"/> says why.</summary>
    Skipped,
}

/// <summary>A text file to write into the folder of a title.</summary>
/// <param name="Replaces">The name of the file that it replaces, which can be the same; null for a new one.</param>
/// <param name="OldSha256">The hash of that file when the plan was made.</param>
public sealed record FileChange(string Name, string Text, string? Replaces = null, string? OldSha256 = null);

/// <summary>What will happen to one title.</summary>
public sealed record TitleUpdate
{
    /// <summary>The path of its folder inside the root: "Heat …", or "_1990's\Heat …" for one in a group.</summary>
    public required string Folder { get; init; }

    public required UpdateStatus Status { get; init; }

    /// <summary>Null when the folder keeps its name.</summary>
    public string? NewName { get; init; }

    public IReadOnlyList<FileChange> Files { get; init; } = [];

    /// <summary>Why nothing is done, or something worth knowing.</summary>
    public string? Message { get; init; }

    public string? Doubt { get; init; }

    /// <summary>What was found, after a lookup.</summary>
    public string? FoundTitle { get; init; }

    public int? FoundYear { get; init; }
    public string? ImdbId { get; init; }
    public double? OldRating { get; init; }
    public double? NewRating { get; init; }
    public long? OldVotes { get; init; }
    public long? NewVotes { get; init; }

    /// <summary>What the folder held when the plan was made.</summary>
    public string Contents { get; init; } = "";

    [JsonIgnore]
    public string Name => Path.GetFileName(Folder);

    [JsonIgnore]
    public bool ChangesSomething => NewName is not null || Files.Count > 0;

    /// <summary>The same without a new name for the folder.</summary>
    public TitleUpdate KeepName() => this with { NewName = null };
}

/// <summary>
/// Everything that an update of titles will do. Making it changes nothing in the library. Applying it does what it says
/// and nothing else, without another lookup, also after it was saved and read back.
/// </summary>
public sealed record UpdatePlan
{
    private const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public required UpdateKind Kind { get; init; }

    /// <summary>The full path of the folder that was looked through.</summary>
    public required string Root { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The titles with something to do or to say.</summary>
    public required IReadOnlyList<TitleUpdate> Titles { get; init; }

    /// <summary>How many titles need nothing.</summary>
    public int UpToDate { get; init; }

    /// <summary>Why it ended before the last title, or null. What was found until then is in the plan.</summary>
    public string? Stopped { get; init; }

    /// <summary>How many titles were not looked up because of that.</summary>
    public int NotLookedUp { get; init; }

    /// <summary>Saves the plan to a new file outside the library.</summary>
    /// <exception cref="ProcessingException">The file exists, or cannot be written.</exception>
    public void Save(string path) => PlanFile.Save(path, Root, this);

    /// <exception cref="ProcessingException">The file cannot be read or is no plan of this version.</exception>
    public static UpdatePlan Load(string path)
    {
        var plan = PlanFile.Load<UpdatePlan>(path, p => p.Version == CurrentVersion);
        plan.Check();
        return plan;
    }

    /// <summary>A plan can come from a file, so no name in it may lead out of the folder.</summary>
    internal void Check()
    {
        foreach (var title in Titles)
        {
            var names = title.Folder.Split('\\', '/').Concat(title.Files.SelectMany(f => new[] { f.Name, f.Replaces ?? f.Name }));
            if (title.NewName is not null)
                names = names.Append(title.NewName);
            if (names.Any(n => !WindowsNames.IsPlain(n)) || (title.Status == UpdateStatus.Skipped && title.ChangesSomething) || title.Files.Any(f => f.Replaces is null != f.OldSha256 is null))
                throw new ProcessingException($"The plan for '{title.Folder}' is damaged.");
        }
    }
}
