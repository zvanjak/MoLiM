using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Molim.Core.Lookup;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>
/// Replays the answers with which dotnet/golden/make_lookup_golden.py ran the Python service, and compares
/// requests, results and cache files. Set MOLIM_LOOKUP_GOLDEN to use another file from that script.
/// </summary>
public sealed class LookupGoldenTests : IDisposable
{
    /// <summary>
    /// Lookups that find nothing here, without a request. The Python version stops with an error on a series
    /// without a title, and asks for tt0000000 when the id is only "tt".
    /// </summary>
    private static readonly HashSet<string> KnownDifferences = ["series, no title", "id 'tt'"];

    // Python keeps a result without the data of TMDb for 30 days when TMDb could not be asked. Here the next lookup asks again.
    private static readonly HashSet<string> NotKept = ["TMDb 401", "TMDb 500", "TMDb not JSON", "series, TMDb down"];

    private static readonly JsonNode Golden = JsonNode.Parse(File.ReadAllBytes(
        Environment.GetEnvironmentVariable("MOLIM_LOOKUP_GOLDEN") is { Length: > 0 } path
            ? path
            : Path.Combine(AppContext.BaseDirectory, "Golden", "lookup.json")))!;

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        Directory.Delete(_root, recursive: true);
    }

    [Theory, InlineData(""), InlineData("hr-HR"), InlineData("tr-TR")]
    public async Task Same_requests_results_and_cache_as_Python(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        var differences = new List<string>();
        var lookups = Golden["lookups"]!.AsArray();
        for (var i = 0; i < lookups.Count; i++)
        {
            var lookup = lookups[i]!;
            var name = (string)lookup["name"]!;
            var cache = Path.Combine(_root, $"{i}", "cache");
            var http = new FakeHttp(request =>
                lookup["answers"]![FakeHttp.PathOf(request.RequestUri!)] is { } answer
                    ? FakeHttp.Json((string)answer["body"]!, (HttpStatusCode)(int)answer["status"]!)
                    : FakeHttp.Json("{}", HttpStatusCode.NotFound));
            var options = new ApiOptions { Throttle = TimeSpan.Zero, Retries = 0 };
            using var client = new HttpClient(http);
            var service = new LookupService(new OmdbClient(client, "k", options), new TmdbClient(client, "k", options), cache);

            var first = await CallAsync(service, lookup);
            if (KnownDifferences.Contains(name))
            {
                Assert.Null(first);
                Assert.Empty(http.Requests);
                continue;
            }
            Assert.True(lookup["error"] is null, $"{name}: Python stops with {lookup["error"]}");
            var count = http.Requests.Count;
            var second = await CallAsync(service, lookup);

            void Check(string what, JsonNode? expected, JsonNode? actual)
            {
                if (!JsonNode.DeepEquals(expected, actual))
                    differences.Add($"{name}, {what}\n  Python: {expected?.ToJsonString() ?? "null"}\n  C#:     {actual?.ToJsonString() ?? "null"}");
            }
            Check("requests", lookup["requests"], Requests(http.Requests.Take(count)));
            Check("result", lookup["result"], first);
            if (NotKept.Contains(name))
            {
                Check("result again", lookup["result"], second);
                Check("requests again", Requests(http.Requests.Take(count)), Requests(http.Requests.Skip(count)));
                Assert.False(Directory.Exists(cache) && Directory.EnumerateFiles(cache).Any());
                continue;
            }
            Check("requests again", lookup["requestsAgain"], Requests(http.Requests.Skip(count)));
            Check("result again", lookup["resultAgain"], second);
            CheckCache(lookup["cache"]!.AsObject(), cache, Check);
        }
        Assert.True(differences.Count == 0, $"{differences.Count} differences:\n{string.Join("\n", differences.Take(15))}");
    }

    [Fact]
    public void Rounds_like_Python()
    {
        var expected = ((string)Golden["rounding"]!).Split(' ');
        Assert.Equal(10001, expected.Length);
        Assert.Equal(expected, Enumerable.Range(0, 10001).Select(i => PythonText.Format(PythonText.RoundToTenth(i / 1000.0))));
    }

    [Fact]
    public void Reads_env_files_like_Python()
    {
        var file = Path.Combine(_root, ".env");
        foreach (var item in Golden["envFiles"]!.AsArray())
        {
            File.WriteAllText(file, (string)item!["text"]!);
            var keys = ApiKeys.Load(file, _ => null);
            Assert.Equal((string)item[ApiKeys.OmdbVariable]!, keys.Omdb);
            Assert.Equal((string)item[ApiKeys.TmdbVariable]!, keys.Tmdb);
        }
    }

    private static async Task<JsonNode?> CallAsync(LookupService service, JsonNode lookup)
    {
        var title = (string)lookup["title"]!;
        var id = (string?)lookup["id"];
        return (string)lookup["call"]! switch
        {
            "findMovie" => Movie(await service.FindMovieAsync(title, (int)lookup["year"]!)),
            "getMovie" => Movie(await service.GetMovieAsync(id, title)),
            "findSeries" => Series(await service.FindSeriesAsync(title)),
            "getSeries" => Series(await service.GetSeriesAsync(id, title)),
            var other => throw new InvalidOperationException(other),
        };
    }

    private static JsonArray Requests(IEnumerable<Uri> addresses) => [.. addresses.Select(address => (JsonNode)new JsonObject
    {
        ["path"] = FakeHttp.PathOf(address),
        ["query"] = new JsonObject(FakeHttp.Query(address).Where(p => p.Key is not ("apikey" or "api_key"))
            .Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
    })];

    /// <summary>The same files with the same content; the order of the fields and the escaping may differ.</summary>
    private static void CheckCache(JsonObject expected, string folder, Action<string, JsonNode?, JsonNode?> check)
    {
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        check("cache files", new JsonArray([.. expected.Select(f => (JsonNode)f.Key)]),
            new JsonArray([.. files.Select(f => (JsonNode)Path.GetFileName(f)).OrderBy(f => (string)f!, StringComparer.Ordinal)]));
        foreach (var file in files)
        {
            if (expected[Path.GetFileName(file)] is not { } content)
                continue;
            var text = File.ReadAllText(file);
            check("cache", JsonNode.Parse((string)content!), JsonNode.Parse(text));
            // Python must read a rating of 8.0 as a float, so "8" would be wrong although it is equal.
            static JsonArray Ratings(string json) => [.. json.Split('\n').Where(l => l.Contains("\"rating\"")).Select(l => (JsonNode)l.Trim().TrimEnd(','))];
            check("cached ratings", Ratings((string)content!), Ratings(text));
        }
    }

    private static JsonObject? Movie(MovieData? movie)
    {
        if (movie is null)
            return null;
        var json = Common(movie);
        json["directors"] = movie.Directors;
        json["producers"] = movie.Producers;
        json["box_office"] = movie.BoxOffice;
        json["top250rank"] = movie.Top250Rank;
        return json;
    }

    private static JsonObject? Series(SeriesData? series)
    {
        if (series is null)
            return null;
        var json = Common(series);
        json["num_seasons"] = series.SeasonCount;
        json["seasons"] = new JsonArray([.. series.Seasons.Select(s => new JsonObject
        {
            ["seasonID"] = s.Number, ["title"] = s.Title, ["num_episodes"] = s.EpisodeCount, ["year"] = s.Year, ["plot"] = s.Plot,
            ["episodes"] = new JsonArray([.. s.Episodes.Select(e => new JsonObject
            {
                ["episodeId"] = e.Number, ["title"] = e.Title, ["movieID"] = 0, ["year"] = e.Year, ["runtime"] = e.Runtime,
                ["rating"] = PythonText.Format(e.Rating), ["votes"] = e.Votes, ["plot"] = e.Plot, ["original_air_date"] = e.AirDate,
            })]),
        })]);
        return json;
    }

    private static JsonObject Common(TitleData data) => new()
    {
        ["name"] = data.Name, ["imdb_name"] = data.ImdbName, ["movieID"] = data.ImdbId, ["year"] = data.Year,
        ["runtime"] = data.Runtime, ["rating"] = PythonText.Format(data.Rating), ["votes"] = data.Votes, ["writers"] = data.Writers,
        ["genres"] = data.Genres, ["countries"] = data.Countries, ["languages"] = data.Languages, ["cover_url"] = data.CoverUrl,
        ["cast_leads"] = data.CastLeads, ["cast_complete"] = data.CastComplete, ["plot"] = data.Plot, ["releaseDate"] = data.Released,
    };
}
