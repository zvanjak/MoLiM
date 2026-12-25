using System.Text.Json;
using Molim.Processing;

namespace Molim.Reports;

/// <summary>The settings file cannot be used, or a report was asked for something that is not there.</summary>
public sealed class ReportException(string message) : Exception(message);

/// <summary>
/// The folders and names that the reports are about. The user writes this file by hand; see
/// molim.settings.example.json.
/// </summary>
public sealed record ReportSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Named groups of folders that hold title folders, such as "genres" and "decades".</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Groups { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The directors to compare. A part of a name is enough: "Coen" stands for both brothers.</summary>
    public IReadOnlyList<string> Directors { get; init; } = [];

    public IReadOnlyList<string> Actors { get; init; } = [];

    /// <summary>Folders with one subfolder for each director. The names of the subfolders are added to the directors.</summary>
    public IReadOnlyList<string> DirectorFolders { get; init; } = [];

    /// <summary>The same for actors.</summary>
    public IReadOnlyList<string> ActorFolders { get; init; } = [];

    /// <exception cref="ReportException">The file cannot be read, or is not right.</exception>
    public static ReportSettings Load(string path)
    {
        ReportSettings settings;
        try
        {
            settings = JsonSerializer.Deserialize<ReportSettings>(File.ReadAllText(path), Json) ?? throw new ReportException($"The settings file is empty: {path}");
        }
        catch (JsonException e)
        {
            throw new ReportException($"The settings file is not right: {path}: {e.Message}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ReportException($"The settings file cannot be read: {e.Message}");
        }
        foreach (var folder in settings.Groups.Values.SelectMany(f => f).Concat(settings.DirectorFolders).Concat(settings.ActorFolders))
        {
            if (!Path.IsPathFullyQualified(folder))
                throw new ReportException($"The settings file needs whole paths, not '{folder}'.");
        }
        if (settings.Directors.Concat(settings.Actors).Any(string.IsNullOrWhiteSpace))
            throw new ReportException($"The settings file has an empty name: {path}");
        return settings;
    }

    /// <exception cref="ReportException">There is no such group.</exception>
    public IReadOnlyList<string> Group(string name) =>
        Groups.FirstOrDefault(g => LibraryFolder.Names.Equals(g.Key, name)).Value
        ?? throw new ReportException($"The settings file has no group '{name}'. It has: {string.Join(", ", Groups.Keys)}");
}
