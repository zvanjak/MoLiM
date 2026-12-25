using System.Text.Json;
using System.Text.Json.Serialization;

namespace Molim.Processing;

/// <summary>Saves a plan as a file, and reads it back.</summary>
internal static class PlanFile
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>To a new file outside the library.</summary>
    /// <exception cref="ProcessingException">The file exists, or cannot be written.</exception>
    public static void Save<T>(string path, string root, T plan)
    {
        LibraryFolder.RequireOutside(path, root, "plan");
        try
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(file, plan, Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ProcessingException($"The plan cannot be saved: {e.Message}");
        }
    }

    /// <exception cref="ProcessingException">The file cannot be read or is no such plan.</exception>
    public static T Load<T>(string path, Func<T, bool> isCurrent) where T : class
    {
        try
        {
            using var file = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(file, Json) is { } plan && isCurrent(plan) ? plan : throw new ProcessingException($"Not a plan that this version can apply: {path}");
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
}
