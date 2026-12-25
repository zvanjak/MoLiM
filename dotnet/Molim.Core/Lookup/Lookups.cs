namespace Molim.Core.Lookup;

/// <summary>One of the API keys, or both, are not set. The message has their names.</summary>
public sealed class MissingKeysException(string message) : Exception(message);

/// <summary>Makes the lookup service from the API keys. The keys leave this class only for the two services.</summary>
public sealed class Lookups(Func<ApiKeys> loadKeys, string cacheFolder, HttpMessageHandler? handler = null, ApiOptions? options = null) : IDisposable
{
    private HttpClient? _http;
    private ApiKeys? _keys;

    /// <exception cref="MissingKeysException">A key is missing.</exception>
    public ITitleLookup Create(Action<string> log, Action<LookupException>? failed = null)
    {
        _keys = loadKeys();
        string[] missing = [.. _keys.Omdb.Length == 0 ? [ApiKeys.OmdbVariable] : Array.Empty<string>(), .. _keys.Tmdb.Length == 0 ? [ApiKeys.TmdbVariable] : Array.Empty<string>()];
        if (missing.Length > 0)
            throw new MissingKeysException($"Missing: {string.Join(" and ", missing)}.");

        _http?.Dispose();
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        // Every attempt has its own time limit.
        _http.Timeout = Timeout.InfiniteTimeSpan;
        var with = (options ?? new ApiOptions()) with { Log = log };
        return new LookupService(new OmdbClient(_http, _keys.Omdb, with), new TmdbClient(_http, _keys.Tmdb, with), cacheFolder, log: log, failed: failed);
    }

    /// <summary>The text without the keys, for errors that nobody expected.</summary>
    public string Redact(string text)
    {
        foreach (var key in new[] { _keys?.Omdb, _keys?.Tmdb })
        {
            if (!string.IsNullOrEmpty(key))
                text = text.Replace(key, "***", StringComparison.OrdinalIgnoreCase).Replace(Uri.EscapeDataString(key), "***", StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    public void Dispose() => _http?.Dispose();
}
