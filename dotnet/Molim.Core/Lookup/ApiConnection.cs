using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Molim.Core.Lookup;

/// <summary>How a client calls its service.</summary>
public sealed record ApiOptions
{
    /// <summary>The time allowed for one attempt.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The least time between two calls; null takes the default of the client.</summary>
    public TimeSpan? Throttle { get; init; }

    /// <summary>How often a call is repeated after a network error, a 429 or a passing server error.</summary>
    public int Retries { get; init; } = 3;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Receives a line for each failure, without API keys.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>Waits between calls and attempts; replaced in tests.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
}

/// <summary>
/// GET requests to one service: throttling, retries, and an API key that stays out of messages and logs.
/// </summary>
internal sealed class ApiConnection(HttpClient http, string service, string baseUrl, string keyName, string key, TimeSpan throttle, ApiOptions options)
{
    // A longer wait asked for by the service is cut to this, so that a run never seems to hang.
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _gate = new(1);
    private long? _lastCall;

    /// <summary>The status and body of the answer, whatever the status is.</summary>
    /// <exception cref="LookupException">No answer after all attempts.</exception>
    public async Task<(HttpStatusCode Status, byte[] Body)> GetAsync(
        string path, IEnumerable<(string Name, string Value)> query, CancellationToken cancel)
    {
        await ThrottleAsync(cancel).ConfigureAwait(false);
        var parameters = query.Append((keyName, key)).Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}");
        var url = $"{baseUrl}{path}?{string.Join('&', parameters)}";

        for (var attempt = 0; ; attempt++)
        {
            string failure;
            TimeSpan? retryAfter = null;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timeout.CancelAfter(options.Timeout);
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.UserAgent.ParseAdd("movie-library-client/1.0");
                    using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                    var body = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
                    retryAfter = RetryAfter(response);
                    if (attempt >= options.Retries || !IsPassing(response.StatusCode, retryAfter))
                        return (response.StatusCode, body);
                    failure = $"HTTP {(int)response.StatusCode}";
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    failure = $"no answer in {options.Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s";
                }
                catch (Exception e) when (e is HttpRequestException or IOException)
                {
                    failure = e.Message;
                }
            }

            if (attempt >= options.Retries)
            {
                // Without the original exception, which could hold the address and so the key.
                Log($"{service} network error for {path}: {failure}");
                throw new LookupException(Redact($"{service} request failed: {failure}"));
            }

            // 0, 1, 2, 4 ... seconds, as the Python version waits.
            var wait = retryAfter is { } asked && asked > TimeSpan.Zero
                ? asked
                : TimeSpan.FromSeconds(attempt == 0 ? 0 : 0.5 * Math.Pow(2, attempt));
            if (wait > TimeSpan.Zero)
                await options.Delay(wait < LongestWait ? wait : LongestWait, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>The JSON object in an answer.</summary>
    /// <exception cref="LookupException">The answer is something else.</exception>
    public JsonElement ParseObject(string path, byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Reported below; the parser's message could quote the answer.
        }
        Log($"{service} returned something other than a JSON object for {path}");
        throw new LookupException($"{service} returned malformed JSON");
    }

    public void Log(string line) => options.Log?.Invoke(Redact(line));

    public string Redact(string text) =>
        text.Replace(key, "***", StringComparison.OrdinalIgnoreCase)
            .Replace(Uri.EscapeDataString(key), "***", StringComparison.OrdinalIgnoreCase);

    private async Task ThrottleAsync(CancellationToken cancel)
    {
        if (throttle <= TimeSpan.Zero)
            return;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (_lastCall is { } last && options.Time.GetElapsedTime(last) is var elapsed && elapsed < throttle)
                await options.Delay(throttle - elapsed, cancel).ConfigureAwait(false);
            _lastCall = options.Time.GetTimestamp();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool IsPassing(HttpStatusCode status, TimeSpan? retryAfter) =>
        (int)status is 429 or 500 or 502 or 503 or 504 || ((int)status == 413 && retryAfter is not null);

    private TimeSpan? RetryAfter(HttpResponseMessage response) =>
        response.Headers.RetryAfter is { } header ? header.Delta ?? header.Date - options.Time.GetUtcNow() : null;
}
