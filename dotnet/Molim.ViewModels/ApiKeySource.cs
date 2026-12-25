using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Molim.Core.Lookup;

namespace Molim.ViewModels;

/// <summary>Encrypts for the Windows user, so that nobody else can read it, also not from a copy of the file.</summary>
public interface IProtector
{
    byte[] Protect(byte[] data);

    /// <exception cref="CryptographicException">It was encrypted by another user, or is damaged.</exception>
    byte[] Unprotect(byte[] data);
}

public enum KeyOrigin
{
    None,
    Saved,
    Environment,
    EnvFile,
}

public enum KeyTest
{
    Works,
    /// <summary>The key is right, and has no lookups left today.</summary>
    LimitReached,
    Refused,
    NoAnswer,
}

/// <summary>
/// The API keys: each one from keys.json in MoLiM's folder, where the window saves it encrypted, or else from the
/// environment, or else from the first .env file that exists.
/// </summary>
public sealed class ApiKeySource(string dataFolder, IProtector protector, params IReadOnlyList<string> envFiles)
{
    // A film that both services know.
    private const string KnownId = "tt0133093";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly string _path = Path.Combine(dataFolder, "keys.json");

    internal Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>For the tests, in place of the internet.</summary>
    internal HttpMessageHandler? Handler { get; init; }

    /// <summary>The encrypted keys in base64. A class, so that no ToString prints them.</summary>
    private sealed class KeyFile
    {
        public string? Omdb { get; init; }
        public string? Tmdb { get; init; }
    }

    public ApiKeys Load() => LoadWithOrigins(out _, out _, out _);

    /// <param name="problem">Why a saved key cannot be used, or null.</param>
    public ApiKeys LoadWithOrigins(out KeyOrigin omdb, out KeyOrigin tmdb, out string? problem)
    {
        var saved = ReadSaved(out problem);
        var environment = ApiKeys.Load(null, Environment);
        ApiKeys file;
        try
        {
            file = ApiKeys.Load(envFiles.FirstOrDefault(File.Exists), _ => null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            file = new("", "");
            problem ??= $"The .env file cannot be read: {e.Message}";
        }
        (string, KeyOrigin) First(Func<ApiKeys, string> key) =>
            key(saved) is { Length: > 0 } a ? (a, KeyOrigin.Saved) : key(environment) is { Length: > 0 } b ? (b, KeyOrigin.Environment) : key(file) is { Length: > 0 } c ? (c, KeyOrigin.EnvFile) : ("", KeyOrigin.None);
        (var omdbKey, omdb) = First(k => k.Omdb);
        (var tmdbKey, tmdb) = First(k => k.Tmdb);
        return new(omdbKey, tmdbKey);
    }

    private ApiKeys ReadSaved(out string? problem)
    {
        problem = null;
        if (!File.Exists(_path))
            return new("", "");
        try
        {
            var file = JsonSerializer.Deserialize<KeyFile>(File.ReadAllText(_path), Json);
            return new(Decrypt(file?.Omdb), Decrypt(file?.Tmdb));
        }
        catch (Exception e) when (e is JsonException or FormatException or CryptographicException)
        {
            problem = "The saved keys cannot be read. They can only be used by the Windows user who saved them, on the same computer. Enter them again.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"The saved keys cannot be read: {e.Message}";
        }
        return new("", "");
    }

    private string Decrypt(string? text) => text is null ? "" : Encoding.UTF8.GetString(protector.Unprotect(Convert.FromBase64String(text)));

    private string? Encrypt(string key) => key.Length == 0 ? null : Convert.ToBase64String(protector.Protect(Encoding.UTF8.GetBytes(key)));

    /// <summary>Saves the keys that are given, and keeps a saved one where the text is empty.</summary>
    /// <returns>What went wrong, or null.</returns>
    public string? Save(string omdb, string tmdb)
    {
        var old = ReadSaved(out _);
        try
        {
            JsonFile.Save(_path, new KeyFile { Omdb = Encrypt(omdb.Length > 0 ? omdb : old.Omdb), Tmdb = Encrypt(tmdb.Length > 0 ? tmdb : old.Tmdb) }, Json);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return $"The keys cannot be saved: {e.Message}";
        }
    }

    public bool HasSaved => File.Exists(_path);

    /// <summary>Forgets the saved keys.</summary>
    /// <returns>What went wrong, or null.</returns>
    public string? Remove()
    {
        try
        {
            File.Delete(_path);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The saved keys cannot be removed: {e.Message}";
        }
    }

    /// <summary>Asks the service for one film. At OMDb that is one of the lookups of the day.</summary>
    public async Task<KeyTest> TestAsync(bool omdb, string key, CancellationToken cancel = default)
    {
        using var http = Handler is null ? new HttpClient() : new HttpClient(Handler, disposeHandler: false);
        var options = new ApiOptions { Retries = 0 };
        try
        {
            if (omdb)
                await new OmdbClient(http, key, options).GetAsync(KnownId, cancel).ConfigureAwait(false);
            else
                await new TmdbClient(http, key, options).FindAsync(KnownId, cancel).ConfigureAwait(false);
            return KeyTest.Works;
        }
        catch (LookupLimitException)
        {
            return KeyTest.LimitReached;
        }
        catch (LookupAuthException)
        {
            return KeyTest.Refused;
        }
        catch (LookupNotFoundException)
        {
            return KeyTest.Works; // It answered.
        }
        catch (LookupException)
        {
            return KeyTest.NoAnswer;
        }
    }
}
