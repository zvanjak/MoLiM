using Molim.Core.Lookup;

namespace Molim.Cli;

/// <summary>Makes the lookup service from the API keys. The keys leave this class only for the two services.</summary>
internal sealed class Lookups(Func<ApiKeys> loadKeys, string cacheFolder, HttpMessageHandler? handler = null, ApiOptions? options = null) : IDisposable
{
    private HttpClient? _http;
    private ApiKeys? _keys;

    /// <exception cref="UsageException">A key is missing.</exception>
    public ITitleLookup Create(Action<string> log)
    {
        _keys = loadKeys();
        string[] missing = [.. _keys.Omdb.Length == 0 ? [ApiKeys.OmdbVariable] : Array.Empty<string>(), .. _keys.Tmdb.Length == 0 ? [ApiKeys.TmdbVariable] : Array.Empty<string>()];
        if (missing.Length > 0)
            throw new UsageException($"Missing: {string.Join(" and ", missing)}. Set them as environment variables, or in a file named .env in the current folder.");

        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        // Every attempt has its own time limit.
        _http.Timeout = Timeout.InfiniteTimeSpan;
        var with = (options ?? new ApiOptions()) with { Log = log };
        return new LookupService(new OmdbClient(_http, _keys.Omdb, with), new TmdbClient(_http, _keys.Tmdb, with), cacheFolder, log: log);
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
