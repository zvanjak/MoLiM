using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>
/// Compares Molim.Core with what the Python version returned and wrote. The data is made by
/// dotnet/golden/make_golden.py. Set MOLIM_GOLDEN to compare with another file from that script.
/// </summary>
public sealed class GoldenTests : IDisposable
{
    /// <summary>
    /// Names on which the Python version stops with an error, because it takes "²" for a digit that int() can
    /// read. Here such a part is ordinary text.
    /// </summary>
    private static readonly Dictionary<string, (string, int)> KnownDifferences = new()
    {
        ["Film.201².1999"] = ("Film 201²", 1999),
        ["Film.²⁰¹².x"] = ("", 0),
    };

    private static readonly JsonNode Golden = JsonNode.Parse(File.ReadAllBytes(
        Environment.GetEnvironmentVariable("MOLIM_GOLDEN") is { Length: > 0 } path
            ? path
            : Path.Combine(AppContext.BaseDirectory, "Golden", "golden.json")))!;

    private static readonly DateOnly SavedOn =
        DateOnly.ParseExact(Text(Golden["savedOn"]), "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private int _folders;

    /// <summary>Invariant, Croatian (decimal comma) and Turkish (its own upper and lower case i).</summary>
    public static TheoryData<string> Cultures => ["", "hr-HR", "tr-TR"];

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Croatian_culture_has_a_decimal_comma_here() =>
        Assert.Equal("7,5", 7.5.ToString(CultureInfo.GetCultureInfo("hr-HR")));

    [Theory, MemberData(nameof(Cultures))]
    public void Release_names(string culture) => Compare(culture, "releaseNames", (item, check) =>
    {
        var input = Text(item["input"]);
        var actual = Outcome(() => FolderNames.ParseRelease(input, (int)item["maxYear"]!));
        var expected = KnownDifferences.TryGetValue(input, out var different)
            ? $"{different}"
            : Expected(item, r => $"{(Text(r[0]), (int)r[1]!)}");
        check(input, expected, actual);
    });

    [Fact]
    public void Known_differences_are_still_errors_in_Python()
    {
        foreach (var name in KnownDifferences.Keys)
            Assert.Equal("ValueError", Text(Items("releaseNames").First(i => Text(i["input"]) == name)["error"]));
    }

    [Theory, MemberData(nameof(Cultures))]
    public void Saved_names(string culture) => Compare(culture, "savedNames", (item, check) =>
    {
        var input = Text(item["input"]);
        check(input, Expected(item["nameYear"]!, r => $"{(Text(r[0]), Text(r[1]))}"), Outcome(() => FolderNames.ParseSaved(input)));
        // Python's int has no limit. A "year" that does not fit here is refused, like any other text that is no year.
        check(input, Expected(item["year"]!, r => (long)r is > int.MaxValue or < int.MinValue ? "ValueError" : r.ToJsonString()), Outcome(() => FolderNames.SavedYear(input)));
        check(input, Expected(item["rating"]!, Text), Outcome(() => PythonText.Format(FolderNames.SavedRating(input))));
        check(input, $"{(bool)item["isSeries"]!}", $"{FolderNames.IsSeries(input)}");
    });

    [Theory, MemberData(nameof(Cultures))]
    public void Movies(string culture) => Compare(culture, "movies", (item, check) =>
    {
        var movie = Movie(item["movie"]!);
        check(movie.Name, Text(item["folder"]), FolderNames.ForMovie(movie));
        CheckFiles(item, movie.Name, check, folder => TitleFiles.WriteMovie(movie, folder, "title", SavedOn));
    });

    [Theory, MemberData(nameof(Cultures))]
    public void Series(string culture) => Compare(culture, "series", (item, check) =>
    {
        var series = SeriesOf(item["series"]!);
        check(series.Name, Text(item["folder"]), FolderNames.ForSeries(series));
        CheckFiles(item, series.Name, check, folder => TitleFiles.WriteSeries(series, folder, "title", SavedOn));
    });

    [Theory, MemberData(nameof(Cultures))]
    public void Reading_saved_files(string culture) => Compare(culture, "loads", (item, check) =>
    {
        var (parent, folder) = (NewFolder(), Text(item["folder"]));
        var (name, year) = (Text(item["name"]), (int)item["year"]!);
        var files = item["files"]!.AsObject();
        if (files.Count > 0)
            Directory.CreateDirectory(Path.Combine(parent, folder));
        foreach (var (file, content) in files)
            File.WriteAllBytes(Path.Combine(parent, folder, file), Convert.FromBase64String(Text(content)));

        var label = $"{folder}: {string.Join(" | ", files.Select(f => Encoding.Latin1.GetString(Convert.FromBase64String(Text(f.Value)))))}";
        check(label, Expected(item["hasId"]!, r => $"{(bool)r}"), Outcome(() => TitleFiles.HasImdbId(parent, folder, name, year)));
        check(label, Expected(item["id"]!, Text), Outcome(() => TitleFiles.ReadMovieImdbId(parent, folder, name, year)));
        check(label, Expected(item["loaded"]!, r => Describe(Movie(r))),
            Outcome(() => TitleFiles.Read(parent, folder, name, year) is { } movie ? Describe(movie) : null));
    });

    [Theory, MemberData(nameof(Cultures))]
    public void Numbers(string culture) => Compare(culture, "floats", (item, check) =>
    {
        var text = Text(item["text"]);
        var value = BitConverter.Int64BitsToDouble(long.Parse(Text(item["bits"]), CultureInfo.InvariantCulture));
        check(text, text, PythonText.Format(value));
        check(text, text, PythonText.Format(PythonText.ParseFloat(text)));
    });

    [Fact]
    public void Series_group_gives_the_year_and_title()
    {
        const string name = "___Breaking Bad  (2008, 5 seasons) IMDB-9.5 Drama,  CAST - ";
        Assert.Equal(("Breaking Bad ", "2008"), FolderNames.ParseSaved(name));
        Assert.Equal(2008, FolderNames.SavedYear(name));
        Assert.Equal(9.5, FolderNames.SavedRating(name));
        Assert.True(FolderNames.IsSeries(name));
    }

    // ----------------------------------------------------------------------- //

    /// <summary>Runs every case of a section under a culture and reports all differences together.</summary>
    private static void Compare(string culture, string section, Action<JsonNode, Action<string, string, string>> run)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        var differences = new List<string>();
        var checks = 0;
        foreach (var item in Items(section))
        {
            run(item, (input, expected, actual) =>
            {
                checks++;
                if (!string.Equals(expected, actual, StringComparison.Ordinal))
                    differences.Add($"{JsonSerializer.Serialize(input)}\n  Python: {JsonSerializer.Serialize(expected)}\n  C#:     {JsonSerializer.Serialize(actual)}");
            });
        }
        Assert.True(checks > 0, $"No cases in {section}");
        Assert.True(differences.Count == 0, $"{differences.Count} of {checks} differ:\n{string.Join("\n", differences.Take(20))}");
    }

    private void CheckFiles(JsonNode item, string label, Action<string, string, string> check, Action<string> write)
    {
        var parent = NewFolder();
        var folder = Directory.CreateDirectory(Path.Combine(parent, "title")).FullName;
        write(parent);

        var expected = item["files"]!.AsObject().ToDictionary(f => f.Key, f => new UTF8Encoding(false).GetBytes(Text(f.Value)));
        var actual = Directory.GetFiles(folder).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
        check(label, string.Join(" | ", expected.Keys.Order(StringComparer.Ordinal)), string.Join(" | ", actual.Keys.Order(StringComparer.Ordinal)));
        foreach (var (name, bytes) in expected)
            check($"{label}: {name}", Convert.ToHexString(bytes), Convert.ToHexString(actual.GetValueOrDefault(name, [])));
    }

    private string NewFolder() => Directory.CreateDirectory(Path.Combine(_root, $"{++_folders}")).FullName;

    private static IEnumerable<JsonNode> Items(string section) => Golden[section]!.AsArray().Select(i => i!);

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    private static string Expected(JsonNode outcome, Func<JsonNode, string> show) =>
        outcome["error"] is { } error ? Text(error) : outcome["result"] is { } result ? show(result) : "null";

    private static string Outcome<T>(Func<T> function)
    {
        try
        {
            return function() is { } result ? Convert.ToString(result, CultureInfo.InvariantCulture)! : "null";
        }
        catch (FormatException)
        {
            return "ValueError";
        }
        catch (DecoderFallbackException)
        {
            return "UnicodeDecodeError";
        }
    }

    private static string Describe(MovieData movie) => JsonSerializer.Serialize(new
    {
        movie.Name, movie.ImdbName, movie.ImdbId, movie.Year, movie.Runtime, Rating = PythonText.Format(movie.Rating),
        movie.Votes, movie.Top250Rank, movie.Genres, movie.Directors, movie.Producers, movie.Writers, movie.Countries,
        movie.Languages, movie.CastLeads, movie.CastComplete, movie.Plot, movie.BoxOffice, movie.Released,
    });

    internal static MovieData Movie(JsonNode node)
    {
        var movie = new MovieData
        {
            Name = Text(node["name"]),
            Top250Rank = (int)node["top250rank"]!,
            Released = Text(node["releaseDate"]),
            Directors = Text(node["directors"]),
            Producers = Text(node["producers"]),
            BoxOffice = Text(node["box_office"]),
        };
        Fill(movie, node);
        return movie;
    }

    internal static SeriesData SeriesOf(JsonNode node)
    {
        var series = new SeriesData { Name = Text(node["name"]), SeasonCount = (int)node["num_seasons"]! };
        Fill(series, node);
        foreach (var season in node["seasons"]!.AsArray())
        {
            series.Seasons.Add(new SeasonData
            {
                Number = (int)season!["seasonID"]!,
                EpisodeCount = (int)season["num_episodes"]!,
                Episodes = [.. season["episodes"]!.AsArray().Select(e => new EpisodeData
                {
                    Title = Text(e!["title"]),
                    Rating = Rating(e),
                    Votes = (long)e["votes"]!,
                    AirDate = Text(e["original_air_date"]),
                    Year = (int)e["year"]!,
                    Plot = Text(e["plot"]),
                })],
            });
        }
        return series;
    }

    private static void Fill(TitleData data, JsonNode node)
    {
        data.ImdbName = Text(node["imdb_name"]);
        data.ImdbId = node["movieID"]!.ToString();
        data.Year = (int)node["year"]!;
        data.Runtime = node["runtime"]!.ToString();
        data.Rating = Rating(node);
        data.Votes = (long)node["votes"]!;
        data.Genres = Text(node["genres"]);
        data.Writers = Text(node["writers"]);
        data.Countries = Text(node["countries"]);
        data.Languages = Text(node["languages"]);
        data.CastLeads = Text(node["cast_leads"]);
        data.CastComplete = Text(node["cast_complete"]);
        data.Plot = node["plot"]?.GetValue<string>();
    }

    // Read with .NET's own parser, so that a fault in PythonText cannot hide itself.
    private static double Rating(JsonNode node) =>
        double.Parse(Text(node["rating"]), NumberStyles.Float, CultureInfo.InvariantCulture);
}
