using System.Text.Encodings.Web;
using System.Text.Json;

namespace Molim.ViewModels;

/// <summary>What the window remembers.</summary>
public sealed record AppSettings
{
    /// <summary>The source folders, as full paths.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    public string? SelectedSource { get; init; }
    public bool DarkTheme { get; init; }
}

/// <summary>Keeps the settings in window.json in MoLiM's own folder, never in a library.</summary>
public sealed class SettingsStore(string dataFolder, TimeProvider? time = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        RespectNullableAnnotations = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _path = Path.Combine(dataFolder, "window.json");

    /// <param name="problem">What went wrong, or null.</param>
    public AppSettings Load(out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(_path))
                return new();
            if (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) is { } settings && !settings.Sources.Contains(null!))
                return settings;
        }
        catch (JsonException)
        {
            // Handled below, with an empty file.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"The settings cannot be read: {e.Message}";
            return new();
        }
        // Kept, so that a list of folders can still be rescued by hand.
        var kept = $"{_path}.damaged-{(time ?? TimeProvider.System).GetLocalNow():yyyyMMddHHmmss}";
        try
        {
            File.Move(_path, kept, overwrite: true);
            problem = $"The settings file was damaged, so MoLiM starts without it. It is kept as {kept}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"The settings file is damaged: {_path}";
        }
        return new();
    }

    /// <returns>What went wrong, or null.</returns>
    public string? Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(dataFolder);
            // First all of it beside the old file, so that a crash cannot leave half a file.
            var temporary = _path + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Json));
            File.Move(temporary, _path, overwrite: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The settings cannot be saved: {e.Message}";
        }
    }
}
