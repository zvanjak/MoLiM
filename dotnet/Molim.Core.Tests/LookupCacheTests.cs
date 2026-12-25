using Molim.Core.Lookup;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>When the cache answers, and when it must not.</summary>
public sealed class LookupCacheTests : IDisposable
{
    private const string Id = "tt0133093";

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly ManualTime _time = new() { Now = DateTimeOffset.UtcNow };
    private readonly List<string> _log = [];
    private readonly FakeHttp _http = new(request => FakeHttp.PathOf(request.RequestUri!) switch
    {
        "omdb" => FakeHttp.Json($$"""{"Title":"T","Year":"1999","imdbRating":"8.0","imdbID":"{{Id}}","Response":"True"}"""),
        "/movie/603" => FakeHttp.Json("""{"id":603,"genres":[{"name":"Action"}]}"""),
        "/tv/7" => FakeHttp.Json("""{"id":7,"number_of_seasons":1}"""),
        "/tv/7/season/1" => FakeHttp.Json("""{"season_number":1,"episodes":[{"episode_number":1,"name":"E"}]}"""),
        "/search/tv" => FakeHttp.Json("""{"results":[{"id":7}]}"""),
        _ => FakeHttp.Json("""{"movie_results":[{"id":603}]}"""),
    });

    private string CacheFolder => Path.Combine(_root, "a", "cache");
    private string CacheFile => Path.Combine(CacheFolder, Id + ".json");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private LookupService Service(string? folder = null)
    {
        var client = new HttpClient(_http);
        var options = new ApiOptions { Throttle = TimeSpan.Zero, Retries = 0 };
        return new LookupService(new OmdbClient(client, "x", options), new TmdbClient(client, "x", options), folder ?? CacheFolder, time: _time, log: _log.Add);
    }

    /// <summary>Whether a lookup had to ask TMDb.</summary>
    private async Task<bool> AsksTmdb()
    {
        var before = _http.Requests.Count;
        var movie = await Service().FindMovieAsync("The Matrix", 1999);
        Assert.Equal(("The Matrix", "Action, ", 8.0), (movie!.Name, movie.Genres, movie.Rating));
        return _http.Requests.Skip(before).Any(r => FakeHttp.PathOf(r) != "omdb");
    }

    [Fact]
    public async Task Answers_for_thirty_days()
    {
        Assert.True(await AsksTmdb());
        Assert.False(await AsksTmdb());
        _time.Now = File.GetLastWriteTimeUtc(CacheFile) + TimeSpan.FromDays(30);
        Assert.False(await AsksTmdb());
        _time.Now += TimeSpan.FromSeconds(1);
        Assert.True(await AsksTmdb());
    }

    [Fact]
    public async Task A_refresh_asks_by_id_only_and_not_the_cache()
    {
        Assert.True(await AsksTmdb());
        var before = _http.Requests.Count;
        var movie = await Service().RefreshMovieAsync(Id, "My name");
        Assert.Equal(("My name", 8.0), (movie!.Name, movie.Rating));
        var asked = _http.Requests.Skip(before).ToList();
        Assert.True(asked.Count > 1);
        Assert.All(asked, r => Assert.DoesNotContain("search", r.AbsolutePath));
        Assert.All(asked, r => Assert.False(FakeHttp.Query(r).ContainsKey("t")));
        Assert.Equal(Id, FakeHttp.Query(asked[0])["i"]);

        // An id of a movie is not a series.
        Assert.Null(await Service().RefreshSeriesAsync(Id, "My name"));
    }

    [Theory]
    [InlineData(""), InlineData("{"), InlineData("[]"), InlineData("{}"), InlineData("""{"_v":2,"kind":"movie"}""")]
    [InlineData("""{"_v":1,"kind":"movie","fields":{}}""")]
    public async Task A_broken_or_old_file_is_replaced(string content)
    {
        Directory.CreateDirectory(CacheFolder);
        File.WriteAllText(CacheFile, content);
        Assert.True(await AsksTmdb());
        Assert.False(await AsksTmdb());
    }

    [Fact]
    public async Task A_movie_in_the_cache_is_not_taken_for_a_series()
    {
        // By id, OMDb gives a series too when a movie is asked for. The Python version then
        // returns the cached movie, a series without seasons.
        await Service().GetMovieAsync(Id, "T");
        var series = await Service().GetSeriesAsync(Id, "T");
        Assert.Equal("E", Assert.Single(Assert.Single(series!.Seasons).Episodes).Title);
    }

    [Fact]
    public async Task Without_a_usable_folder_the_lookup_still_works()
    {
        var blocked = Path.Combine(_root, "file");
        File.WriteAllText(blocked, "");
        Assert.NotNull(await Service(Path.Combine(blocked, "cache")).FindMovieAsync("The Matrix", 1999));
        Assert.Contains(_log, line => line.Contains("cannot be written"));
    }
}
