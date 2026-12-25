using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Molim.Core.Lookup;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>The clients alone, and what the replayed lookups cannot show: retries, waiting, and keys.</summary>
public class LookupClientTests
{
    private const string Key = "SECRET+key/1";

    private const string Matrix = """
        {"Title":"The Matrix","Year":"1999","Released":"31 Mar 1999","Runtime":"136 min","Plot":"N/A","Language":"English",
         "Country":"United States","imdbRating":"8.7","imdbVotes":"2,000,000","imdbID":"tt0133093","Type":"movie",
         "BoxOffice":"$172,076,928","Response":"True"}
        """;

    private const string Movie = """
        {"id":603,"imdb_id":"tt0133093","title":"The Matrix","runtime":136,"release_date":"1999-03-30","vote_average":8.217,
         "credits":{"cast":[{"name":"A"},{"name":"B"},{"name":"C"},{"name":"D"},{"name":"E"},{"name":"F"}],
          "crew":[{"name":"L","job":"Director"},{"name":"L","job":"Writer","department":"Writing"},{"name":"L","job":"Story","department":"Writing"}]}}
        """;

    private readonly List<string> _log = [];
    private readonly List<double> _waits = [];

    private ApiOptions Options(int retries = 0, TimeSpan? throttle = null, TimeProvider? time = null) => new()
    {
        Retries = retries,
        Throttle = throttle ?? TimeSpan.Zero,
        Time = time ?? TimeProvider.System,
        Log = _log.Add,
        Delay = (wait, _) =>
        {
            _waits.Add(wait.TotalSeconds);
            return Task.CompletedTask;
        },
    };

    private (OmdbClient Client, FakeHttp Http) Omdb(Func<HttpRequestMessage, HttpResponseMessage> answer, ApiOptions? options = null)
    {
        var http = new FakeHttp(answer);
        return (new OmdbClient(new HttpClient(http), Key, options ?? Options()), http);
    }

    private (TmdbClient Client, FakeHttp Http) Tmdb(Func<HttpRequestMessage, HttpResponseMessage> answer, ApiOptions? options = null, int castLeads = 5)
    {
        var http = new FakeHttp(answer);
        return (new TmdbClient(new HttpClient(http), Key, options ?? Options(), castLeads), http);
    }

    // ----------------------------------------------------------------------- //
    // OMDb

    [Fact]
    public async Task Omdb_movie_is_asked_for_and_read()
    {
        var (client, http) = Omdb(_ => FakeHttp.Json(Matrix));
        var title = await client.FindMovieAsync("The Matrix", 1999);

        Assert.Equal(
            new OmdbTitle
            {
                ImdbId = "tt0133093", Title = "The Matrix", Year = 1999, Type = "movie", Rating = 8.7, Votes = 2_000_000, Runtime = 136,
                BoxOffice = "$172,076,928", Released = "31 Mar 1999", Countries = "United States", Languages = "English",
            },
            title);
        var address = Assert.Single(http.Requests);
        Assert.Equal("https", address.Scheme);
        Assert.Equal(
            new Dictionary<string, string> { ["t"] = "The Matrix", ["type"] = "movie", ["plot"] = "short", ["y"] = "1999", ["apikey"] = Key },
            FakeHttp.Query(address));
    }

    [Theory]
    [InlineData("""{"imdbRating":"N/A","imdbVotes":"N/A","Year":"N/A"}""", null, null, null)]
    [InlineData("""{"imdbRating":"9.5","imdbVotes":"51","Year":"2008–2013"}""", 9.5, 51, 2008)]
    [InlineData("""{"imdbRating":"x","imdbVotes":"","Year":"2022–"}""", null, null, 2022)]
    [InlineData("""{"imdbRating":9,"imdbVotes":5,"Year":2022}""", 9.0, 5, 2022)]
    [InlineData("{}", null, null, null)]
    public void Omdb_unknown_values_are_null(string json, double? rating, int? votes, int? year)
    {
        var title = OmdbClient.Parse(JsonDocument.Parse(json).RootElement);
        Assert.Equal((rating, votes, year), (title.Rating, title.Votes, title.Year));
    }

    [Theory]
    [InlineData(200, """{"Response":"False","Error":"Invalid API key!"}""", typeof(LookupAuthException))]
    [InlineData(401, "{}", typeof(LookupAuthException))]
    [InlineData(401, """{"Response":"False","Error":"Invalid API key!"}""", typeof(LookupAuthException))]
    [InlineData(401, """{"Response":"False","Error":"Request limit reached!"}""", typeof(LookupLimitException))]
    [InlineData(200, """{"Response":"False","Error":"Request limit reached!"}""", typeof(LookupLimitException))]
    [InlineData(200, """{"Response":"False","Error":"Movie not found!"}""", typeof(LookupNotFoundException))]
    [InlineData(500, "{}", typeof(LookupException))]
    [InlineData(200, "<html>", typeof(LookupException))]
    [InlineData(200, "[]", typeof(LookupException))]
    [InlineData(200, "", typeof(LookupException))]
    public async Task Omdb_errors(int status, string body, Type expected)
    {
        var (client, _) = Omdb(_ => FakeHttp.Json(body, (HttpStatusCode)status));
        await Assert.ThrowsAsync(expected, () => client.FindMovieAsync("Anything"));
    }

    [Fact]
    public async Task Clients_refuse_empty_keys_titles_and_odd_ids()
    {
        Assert.Throws<LookupAuthException>(() => new OmdbClient(new HttpClient(), ""));
        Assert.Throws<LookupAuthException>(() => new TmdbClient(new HttpClient(), ""));

        var (omdb, omdbHttp) = Omdb(_ => FakeHttp.Json(Matrix));
        var (tmdb, tmdbHttp) = Tmdb(_ => FakeHttp.Json(Movie));
        await Assert.ThrowsAsync<ArgumentException>(() => omdb.FindMovieAsync(""));
        await Assert.ThrowsAsync<ArgumentException>(() => omdb.GetAsync("0133093"));
        await Assert.ThrowsAsync<ArgumentException>(() => tmdb.FindMovieAsync(""));
        await Assert.ThrowsAsync<ArgumentException>(() => tmdb.FindSeriesAsync(""));
        await Assert.ThrowsAsync<ArgumentException>(() => tmdb.FindAsync("603"));
        await Assert.ThrowsAsync<ArgumentException>(() => tmdb.FindAsync("tt1/../../movie/2"));
        Assert.Empty(omdbHttp.Requests);
        Assert.Empty(tmdbHttp.Requests);
    }

    // ----------------------------------------------------------------------- //
    // TMDb

    [Fact]
    public async Task Tmdb_find_gives_the_kind_of_title()
    {
        const string both = """{"movie_results":[{"id":603}],"tv_results":[{"id":1396}]}""";
        Assert.Equal((603, false), await Tmdb(_ => FakeHttp.Json(both)).Client.FindAsync("tt0133093"));
        Assert.Equal((1396, true), await Tmdb(_ => FakeHttp.Json("""{"tv_results":[{"id":1396}]}""")).Client.FindAsync("tt0903747"));
        await Assert.ThrowsAsync<LookupNotFoundException>(() => Tmdb(_ => FakeHttp.Json("""{"movie_results":[]}""")).Client.FindAsync("tt9999999"));
        await Assert.ThrowsAsync<LookupException>(() => Tmdb(_ => FakeHttp.Json("""{"movie_results":[{}]}""")).Client.FindAsync("tt9999999"));
    }

    [Fact]
    public async Task Tmdb_movie_with_its_credits()
    {
        var (client, http) = Tmdb(_ => FakeHttp.Json(Movie), castLeads: 2);
        var movie = await client.GetMovieAsync(603);

        Assert.Equal(("tt0133093", 1999, 136, 8.217), (movie.ImdbId, movie.Year, movie.Runtime, movie.Rating));
        Assert.Equal(["A", "B", "C", "D", "E", "F"], movie.Cast);
        Assert.Equal(["A", "B"], movie.CastLeads);
        Assert.Equal(["L"], movie.Directors);
        Assert.Equal(["L"], movie.Writers);
        Assert.Equal(new Dictionary<string, string> { ["append_to_response"] = "credits", ["api_key"] = Key }, FakeHttp.Query(http.Requests[0]));
    }

    [Theory]
    [InlineData(401, typeof(LookupAuthException))]
    [InlineData(403, typeof(LookupAuthException))]
    [InlineData(404, typeof(LookupNotFoundException))]
    [InlineData(500, typeof(LookupException))]
    [InlineData(200, typeof(LookupNotFoundException))]
    public async Task Tmdb_errors_and_empty_searches(int status, Type expected)
    {
        var (client, _) = Tmdb(_ => FakeHttp.Json("""{"results":[]}""", (HttpStatusCode)status));
        await Assert.ThrowsAsync(expected, () => client.FindMovieAsync("Nothing", 2099));
        await Assert.ThrowsAsync(expected, () => client.FindSeriesAsync("Nothing"));
    }

    // ----------------------------------------------------------------------- //
    // Retries and waiting

    [Theory]
    [InlineData(429), InlineData(500), InlineData(502), InlineData(503), InlineData(504)]
    public async Task A_passing_error_is_tried_again(int status)
    {
        var calls = 0;
        var (client, http) = Omdb(_ => ++calls <= 3 ? FakeHttp.Json("{}", (HttpStatusCode)status) : FakeHttp.Json(Matrix), Options(retries: 3));

        Assert.Equal("The Matrix", (await client.FindMovieAsync("The Matrix")).Title);
        Assert.Equal(4, http.Requests.Count);
        // At once, then 1 s, then 2 s, as urllib3 does with a backoff of 0.5.
        Assert.Equal([1.0, 2.0], _waits);
    }

    [Theory]
    [InlineData(500, 4), InlineData(400, 1), InlineData(401, 1), InlineData(404, 1), InlineData(413, 1)]
    public async Task Retries_end_and_other_errors_are_final(int status, int requests)
    {
        var (client, http) = Omdb(_ => FakeHttp.Json("{}", (HttpStatusCode)status), Options(retries: 3));
        await Assert.ThrowsAnyAsync<LookupException>(() => client.FindMovieAsync("The Matrix"));
        Assert.Equal(requests, http.Requests.Count);
    }

    [Theory]
    [InlineData(7, 7.0), InlineData(3600, 60.0)]
    public async Task Waits_as_long_as_asked_but_a_minute_at_most(int asked, double waited)
    {
        var calls = 0;
        var (client, _) = Tmdb(_ =>
        {
            if (++calls > 1)
                return FakeHttp.Json(Movie);
            var busy = FakeHttp.Json("{}", HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new(TimeSpan.FromSeconds(asked));
            return busy;
        }, Options(retries: 1));
        await client.GetMovieAsync(603);
        Assert.Equal([waited], _waits);
    }

    [Fact]
    public async Task Network_errors_are_tried_again()
    {
        var calls = 0;
        var (client, http) = Tmdb(_ => ++calls < 3 ? throw new HttpRequestException("down") : FakeHttp.Json(Movie), Options(retries: 3));
        Assert.Equal(603, (await client.GetMovieAsync(603)).Id);
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task A_slow_answer_fails_but_a_cancelled_call_is_cancelled()
    {
        using var client = new HttpClient(new NeverAnswers());
        var omdb = new OmdbClient(client, Key, Options() with { Timeout = TimeSpan.FromMilliseconds(20) });
        Assert.Contains("no answer", (await Assert.ThrowsAsync<LookupException>(() => omdb.FindMovieAsync("x"))).Message);

        using var cancel = new CancellationTokenSource(20);
        var patient = new OmdbClient(client, Key, Options(retries: 3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => patient.FindMovieAsync("x", cancel: cancel.Token));
    }

    [Fact]
    public async Task Calls_keep_their_distance()
    {
        var time = new ManualTime();
        var (client, _) = Omdb(_ => FakeHttp.Json(Matrix), Options(throttle: TimeSpan.FromSeconds(0.1), time: time));
        await client.FindMovieAsync("a");
        time.Now += TimeSpan.FromSeconds(0.04);
        await client.FindMovieAsync("b");
        time.Now += TimeSpan.FromSeconds(5);
        await client.FindMovieAsync("c");
        Assert.Equal([0.06], _waits.Select(w => Math.Round(w, 6)));
    }

    // ----------------------------------------------------------------------- //
    // Keys

    [Fact]
    public async Task Keys_stay_out_of_messages_and_logs()
    {
        var messages = new List<string>();
        async Task Fails(Func<HttpRequestMessage, HttpResponseMessage> answer)
        {
            messages.Add($"{await Assert.ThrowsAnyAsync<LookupException>(() => Omdb(answer).Client.FindMovieAsync("x"))}");
            messages.Add($"{await Assert.ThrowsAnyAsync<LookupException>(() => Tmdb(answer).Client.GetMovieAsync(1))}");
        }
        // The worst case: everything that fails repeats the whole address.
        await Fails(r => throw new HttpRequestException($"Cannot reach {r.RequestUri!.AbsoluteUri} with {Key}"));
        await Fails(r => throw new IOException(r.RequestUri!.AbsoluteUri));
        await Fails(r => FakeHttp.Json($"<html>{r.RequestUri!.AbsoluteUri}"));
        await Fails(r => FakeHttp.Json("{}", HttpStatusCode.Unauthorized));
        await Fails(r => FakeHttp.Json(r.RequestUri!.AbsoluteUri, HttpStatusCode.InternalServerError));
        var echo = new JsonObject { ["Response"] = "False", ["Error"] = $"Invalid API key {Key}" }.ToJsonString();
        messages.Add($"{await Assert.ThrowsAsync<LookupAuthException>(() => Omdb(_ => FakeHttp.Json(echo)).Client.FindMovieAsync("x"))}");

        Assert.NotEmpty(_log);
        Assert.All(messages.Concat(_log), text =>
        {
            Assert.DoesNotContain("SECRET", text);
            Assert.DoesNotContain(Uri.EscapeDataString(Key), text);
        });
        Assert.DoesNotContain("SECRET", $"{new ApiKeys(Key, Key)}");
    }

    [Fact]
    public void The_environment_wins_over_the_env_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "OMDB_API_KEY=file\nTMDB_API_KEY=file\n");
            var keys = ApiKeys.Load(file, name => name == ApiKeys.OmdbVariable ? " environment " : null);
            Assert.Equal(("environment", "file"), (keys.Omdb, keys.Tmdb));
            Assert.Equal(("", ""), (ApiKeys.Load(null, _ => null).Omdb, ApiKeys.Load(file + ".missing", _ => null).Tmdb));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }
}

/// <summary>A clock that moves only when told to.</summary>
internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Now.Ticks;
}
