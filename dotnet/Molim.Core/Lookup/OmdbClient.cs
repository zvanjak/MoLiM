using System.Net;
using System.Text.Json;

namespace Molim.Core.Lookup;

/// <summary>What OMDb knows of a title. A field it does not know is null.</summary>
public sealed record OmdbTitle
{
    /// <summary>"tt0133093", the id that also finds the title at TMDb; "" when missing.</summary>
    public string ImdbId { get; init; } = "";
    public string Title { get; init; } = "";

    /// <summary>The first year of a series.</summary>
    public int? Year { get; init; }

    /// <summary>"movie", "series" or "episode".</summary>
    public string Type { get; init; } = "";
    public double? Rating { get; init; }
    public int? Votes { get; init; }
    public int? Runtime { get; init; }

    /// <summary>"$172,076,928"</summary>
    public string? BoxOffice { get; init; }

    /// <summary>"31 Mar 1999"</summary>
    public string? Released { get; init; }
    public string? Countries { get; init; }
    public string? Languages { get; init; }
    public string? Plot { get; init; }
}

/// <summary>OMDb: the IMDb id, rating and number of votes.</summary>
/// <remarks>All calls throw <see cref="LookupException"/> or one of its subclasses when they fail.</remarks>
public sealed class OmdbClient
{
    /// <summary>The Python version uses http, which sends the key unencrypted.</summary>
    internal const string Address = "https://www.omdbapi.com/";

    private readonly ApiConnection _api;

    /// <exception cref="LookupAuthException">The key is empty.</exception>
    public OmdbClient(HttpClient http, string apiKey, ApiOptions? options = null)
    {
        if (string.IsNullOrEmpty(apiKey))
            throw new LookupAuthException($"The OMDb API key is missing. Set {ApiKeys.OmdbVariable} in the environment or in .env.");
        options ??= new ApiOptions();
        _api = new ApiConnection(http, "OMDb", Address, "apikey", apiKey, options.Throttle ?? TimeSpan.FromSeconds(0.1), options);
    }

    public Task<OmdbTitle> GetAsync(string imdbId, CancellationToken cancel = default)
    {
        ImdbId.Require(imdbId);
        return CallAsync([("i", imdbId), ("plot", "short")], cancel);
    }

    public Task<OmdbTitle> FindMovieAsync(string title, int? year = null, CancellationToken cancel = default) =>
        FindAsync(title, year, "movie", cancel);

    public Task<OmdbTitle> FindSeriesAsync(string title, int? year = null, CancellationToken cancel = default) =>
        FindAsync(title, year, "series", cancel);

    private Task<OmdbTitle> FindAsync(string title, int? year, string type, CancellationToken cancel)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        List<(string, string)> query = [("t", title), ("type", type), ("plot", "short")];
        if (year is { } known and not 0)
            query.Add(("y", PythonText.Format(known)));
        return CallAsync(query, cancel);
    }

    private async Task<OmdbTitle> CallAsync(List<(string Name, string Value)> query, CancellationToken cancel)
    {
        var (status, body) = await _api.GetAsync("", query, cancel).ConfigureAwait(false);
        var asked = query[0].Value;
        if (status == HttpStatusCode.Unauthorized)
        {
            // The same status is for a wrong key and for a key that has used up its day.
            if (IsLimit(ErrorIn(body)))
            {
                _api.Log("OMDb: the daily limit is reached");
                throw new LookupLimitException(LimitReached);
            }
            _api.Log($"OMDb returned 401 for {asked}");
            throw new LookupAuthException("OMDb rejected the API key (401).");
        }
        if ((int)status >= 400)
        {
            _api.Log($"OMDb returned HTTP {(int)status} for {asked}");
            throw new LookupException($"OMDb HTTP {(int)status}");
        }

        var data = _api.ParseObject(asked, body);
        if (data.Text("Response") != "False")
            return Parse(data);

        var error = data.Text("Error") ?? "OMDb error";
        var message = _api.Redact(error);
        bool Says(string text) => error.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (IsLimit(error))
            throw new LookupLimitException(LimitReached);
        if (Says("invalid api key") || Says("no api key"))
            throw new LookupAuthException(message);
        if (Says("not found") || Says("incorrect imdb"))
            throw new LookupNotFoundException(message);
        throw new LookupException(message);
    }

    private const string LimitReached = "The daily limit of OMDb is reached. A free key has 1,000 lookups a day.";

    private static bool IsLimit(string? error) => error?.Contains("limit", StringComparison.OrdinalIgnoreCase) == true;

    private static string? ErrorIn(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.Text("Error");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static OmdbTitle Parse(JsonElement data) => new()
    {
        ImdbId = data.Text("imdbID") ?? "",
        Title = data.Text("Title") ?? "",
        // "2008–2013" or "2022–" for a series, with an en dash
        Year = Number(data.Text("Year")?.Split('\u2013')[0].TrimEnd('-')),
        Type = data.Text("Type") ?? "",
        Rating = JsonFields.ToDouble(data.Known("imdbRating")),
        Votes = Number(data.Known("imdbVotes")),
        Runtime = Minutes(data.Known("Runtime")),
        BoxOffice = data.Known("BoxOffice"),
        Released = data.Known("Released"),
        Countries = data.Known("Country"),
        Languages = data.Known("Language"),
        Plot = data.Known("Plot"),
    };

    // "2,000,000"
    private static int? Number(string? text) => JsonFields.ToInt(text?.Replace(",", ""));

    // "136 min"
    private static int? Minutes(string? text)
    {
        if (text is null)
            return null;
        text = PythonText.Strip(text);
        return Number(text.EndsWith(" min", StringComparison.OrdinalIgnoreCase) ? text[..^4] : text);
    }
}
