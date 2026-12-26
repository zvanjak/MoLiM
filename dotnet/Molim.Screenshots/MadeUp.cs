using System.Net.Http;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Molim.Core;
using Molim.Core.Lookup;
using Molim.ViewModels;

namespace Molim.Screenshots;

/// <summary>Titles that do not exist, with people who do not exist.</summary>
internal static class MadeUp
{
    private static readonly DateOnly Saved = new(2026, 1, 2);

    private static readonly (string Title, int Year, double Rating, string Genres, string Director)[] Movies =
    [
        ("Šuma u snijegu", 1995, 8.3, "Drama, Mystery, ", "Đurđa Primjer"), ("Žabac i čaplja", 2004, 7.4, "Animation, Family, ", "Ćiril Uzorak"),
        ("Posljednji tramvaj", 1987, 9.1, "Crime, Drama, ", "Ana Primjer"), ("Kvar na mjesecu", 2019, 5.8, "Sci-Fi, ", "Ivo Uzorak"),
        ("The Paper Lighthouse", 2011, 6.9, "Adventure, Comedy, ", "Jane Example"), ("Dva kišobrana", 1976, 7.9, "Romance, Comedy, ", "Ana Primjer"),
        ("Tišina iznad grada", 2022, 6.2, "Thriller, ", "Marko Primjerić"), ("A Clock for Nobody", 1962, 8.6, "Drama, ", "John Sample"),
        ("Crveni bicikl", 2008, 7.1, "Family, Adventure, ", "Ćiril Uzorak"), ("Ponoćna pošta", 1999, 8.0, "Mystery, Thriller, ", "Đurđa Primjer"),
        ("Vrt bez sunca", 2015, 6.6, "Drama, ", "Ivo Uzorak"), ("Winter Has a Number", 1983, 7.7, "Sci-Fi, Drama, ", "Jane Example"),
    ];

    public const string PosterAddress = "https://image.tmdb.org/t/p/w342/madeup.png";

    private const string Cast = "Mia Uzorak, Žarko Primjer, Čedo Izmišljeni, Šime Nitko, Alex Sample, Đuro Primjerić, ";

    public static MovieData Movie(string title, int year, double rating, string genres, string director) => new()
    {
        Name = title, ImdbName = title, Year = year, Rating = rating, Votes = 48_213, Genres = genres, Directors = director, Writers = "Čedo Izmišljeni", ImdbId = "tt0000100",
        CastLeads = "Mia Uzorak, Žarko Primjer, ", CastComplete = Cast, Runtime = "112", Countries = "Croatia", Languages = "Croatian", Released = "12 Nov " + year,
        Plot = "A made-up story for this picture: two neighbours find a map in an old piano and follow it through a town where every clock shows a different time.",
        CoverUrl = PosterAddress,
    };

    public static SeriesData Series(string title) => new()
    {
        Name = title, ImdbName = title, Year = 2018, SeasonCount = 2, Rating = 8.4, Votes = 9_120, Genres = "Drama, Comedy, ", CastLeads = "Mia Uzorak, ", CastComplete = Cast, ImdbId = "tt0000200",
        Runtime = "45", Writers = "Čedo Izmišljeni", Plot = "A made-up series about a small post office that delivers letters to the past.",
        Seasons = [.. Enumerable.Range(1, 2).Select(s => new SeasonData
        {
            Number = s, EpisodeCount = 5, Episodes = [.. new[] { "Prvo pismo", "Žuti sandučić", "A Stamp for Tomorrow", "Čekaonica", "Povratna adresa" }
                .Select((t, i) => new EpisodeData { Number = i + 1, Title = t, Rating = 7.9 + i / 10.0, AirDate = $"2018-0{s}-1{i}", Year = 2018 })],
        })],
    };

    /// <returns>The folder with movies.</returns>
    public static string Library(string root)
    {
        var films = Directory.CreateDirectory(Path.Combine(root, "Films")).FullName;
        foreach (var (title, year, rating, genres, director) in Movies)
        {
            var movie = Movie(title, year, rating, genres, director);
            var name = FolderNames.ForMovie(movie).TrimEnd();
            Directory.CreateDirectory(Path.Combine(films, name));
            TitleFiles.WriteMovie(movie, films, name, Saved);
        }
        Directory.CreateDirectory(Path.Combine(films, "__Ana Primjer", "_Naslov  (1990) IMDB-7.0 Drama,  CAST - Mia,"));
        Untitled(films);

        var series = Directory.CreateDirectory(Path.Combine(root, "Series")).FullName;
        var post = Series("Pošta u prošlost");
        var folder = FolderNames.ForSeries(post).TrimEnd();
        Directory.CreateDirectory(Path.Combine(series, folder));
        TitleFiles.WriteSeries(post, series, folder, Saved);
        Directory.CreateDirectory(Path.Combine(series, "Susjedi.S01.720p", "Season 1"));
        return films;
    }

    /// <summary>For the thumbnail view: also titles without a cover, without some values, and one with a cover of an odd shape.</summary>
    public static string ToShow(string library)
    {
        Directory.CreateDirectory(library);
        foreach (var (i, (title, year, rating, genres, director)) in Movies.Index())
        {
            var movie = Movie(title, year, rating, genres, director);
            (movie.ImdbId, movie.Runtime) = ($"tt{i + 1:0000000}", $"{87 + (i * 13 % 70)}");
            if (title == "Žabac i čaplja")
                (movie.ImdbId, movie.Runtime) = ("0", "");
            if (title == "Kvar na mjesecu")
                movie.Genres = "Sci-Fi, Adventure, Comedy, Mystery, ";
            if (title == "Winter Has a Number")
                (movie.Rating, movie.Runtime, movie.Genres, movie.ImdbId) = (0, "", "", "0");
            var name = FolderNames.ForMovie(movie).TrimEnd();
            Directory.CreateDirectory(Path.Combine(library, name));
            TitleFiles.WriteMovie(movie, library, name, Saved);
            if (title == "Vrt bez sunca")
                File.WriteAllBytes(Path.Combine(library, name, "cover.jpg"), MadeUpLookups.Draw(Colors.DarkSeaGreen, Brushes.DarkGreen, 900, 500));
        }
        var post = Series("Pošta u prošlost");
        var folder = FolderNames.ForSeries(post).TrimEnd();
        Directory.CreateDirectory(Path.Combine(library, folder));
        TitleFiles.WriteSeries(post, library, folder, Saved);
        Directory.CreateDirectory(Path.Combine(library, "__Ana Primjer", "_Naslov  (1990) IMDB-7.0 Drama,  CAST - Mia,"));
        Untitled(library);
        return library;
    }

    /// <summary>Titles for the three updates: wrong prefixes, missing ids, and old ratings.</summary>
    public static string ToUpdate(string library, MadeUpLookups lookups)
    {
        Directory.CreateDirectory(library);
        for (var i = 0; i < Movies.Length; i++)
        {
            var (title, year, rating, genres, director) = Movies[i];
            var movie = Movie(title, year, rating, genres, director);
            movie.ImdbId = $"tt{i + 1:0000000}";
            var name = FolderNames.ForMovie(movie).TrimEnd();
            if (i is 1 or 4 or 7 or 9)
                name = (i == 4 ? "_" : "") + name.TrimStart('_', 'z');
            var folder = i == 9 ? Directory.CreateDirectory(Path.Combine(library, "__Đurđa Primjer")).FullName : library;
            Directory.CreateDirectory(Path.Combine(folder, name));
            File.WriteAllText(Path.Combine(folder, name, "video.mkv"), "made up");
            if (i is not (2 or 5 or 8 or 11))
                TitleFiles.WriteMovie(movie, folder, name, Saved);
            var now = Movie(title, year, Math.Round(rating + (i % 3 - 1) * 0.3, 1), genres, director);
            (now.ImdbId, now.Votes) = (movie.ImdbId, 48_213 + 1_777 * i);
            lookups.ById[movie.ImdbId] = now;
            var found = Movie(i == 5 ? "Dva kišobrana i pas" : title, i == 8 ? 2006 : year, now.Rating, genres, director);
            (found.ImdbId, found.Votes) = (now.ImdbId, now.Votes);
            if (i != 11)
                lookups.ByTitle[title] = found;
        }
        return library;
    }

    private static readonly string[] First = ["Ana", "Ivo", "Žarko", "Đurđa", "Čedo", "Mia", "Šime", "Ćiril", "Jane", "Alex", "Luka", "Nives"];
    private static readonly string[] Last = ["Primjer", "Uzorak", "Izmišljeni", "Nitko", "Žarić", "Šimunić-Primjer", "Example", "Sample"];
    private static readonly string[] Words = ["Šuma", "Most", "Tišina", "Žaba", "Lighthouse", "Kiša", "Otok", "Čuvar", "Winter", "Vlak", "Đerdan", "Clock"];
    private static readonly string[] Genres = ["Drama", "Comedy", "Crime", "Thriller", "Adventure", "Sci-Fi", "Romance", "Family", "Mystery", "Animation", "War", "Western"];

    /// <summary>A library with many movies and a few things to fix, always the same.</summary>
    /// <param name="groups">The number of folders for directors, genres and so on; 0 puts the titles directly in the library.</param>
    public static string Many(string library, int count, int groups)
    {
        var random = new Random(7);
        string[] names = ["__Ana Primjer", "__Đurđa Primjer", "____Drama & Crime", "____Žanr i ostalo", "_1980's", "_1990's"];
        string Person() => $"{First[random.Next(First.Length)]} {Last[random.Next(Last.Length)]}";
        for (var i = 0; i < count; i++)
        {
            var folder = Directory.CreateDirectory(groups == 0 ? library : Path.Combine(library, names[i % groups])).FullName;
            var cast = string.Concat(Enumerable.Range(0, 14).Select(_ => Person()).Distinct().Select(p => p + ", "));
            var movie = Movie($"{Words[random.Next(Words.Length)]} {i + 1}", 1950 + (int)(75 * Math.Sqrt(random.NextDouble())), Math.Round(4.5 + 5 * (random.NextDouble() + random.NextDouble()) / 2, 1),
                string.Concat(Enumerable.Range(0, 3).Select(_ => Genres[(int)(Genres.Length * random.NextDouble() * random.NextDouble())]).Distinct().Select(g => g + ", ")), Person());
            (movie.ImdbId, movie.CastComplete, movie.CastLeads) = (i % 40 == 5 ? "0" : $"tt{i + 1:0000000}", cast, "Mia Uzorak, ");
            var name = FolderNames.ForMovie(movie).TrimEnd();
            if (groups > 0 && i % 60 == 9)
                name = "__" + name.TrimStart('_', 'z'); // The rating was corrected by hand.
            Directory.CreateDirectory(Path.Combine(folder, name));
            TitleFiles.WriteMovie(movie, folder, name, Saved);
            if (groups > 0 && i % 9 == 4)
                BigFile(Path.Combine(folder, name, "video.mkv"), (long)(1e9 * (0.4 + 8 * random.NextDouble())));
            if (groups > 0 && i % 80 == 20)
                Directory.CreateDirectory(Path.Combine(folder, $"Novi.film.{1990 + i % 30}.1080p"));
        }
        if (groups > 0)
            File.WriteAllText(Path.Combine(library, names[0], Directory.CreateDirectory(Path.Combine(library, names[0], "_Oštećen  (2001) IMDB-7.2 Drama,  CAST - Mia")).Name, "Film data - Oštećen (2001).txt"), "nothing useful");
        return library;
    }

    /// <summary>A file that says it is big and takes no space.</summary>
    private static void BigFile(string path, long size)
    {
        using var file = new FileStream(path, FileMode.CreateNew);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("fsutil.exe") { ArgumentList = { "sparse", "setflag", path }, CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit();
        file.SetLength(size);
    }

    private static void Untitled(string films)
    {
        foreach (var name in new[] { "Zvjezdani.brod.2003.1080p.BluRay.x264", "Prozor.na.istok.1991.DVDRip" })
        {
            Directory.CreateDirectory(Path.Combine(films, name));
            File.WriteAllText(Path.Combine(films, name, "video.mkv"), "made up");
        }
        File.WriteAllText(Path.Combine(films, "Plavi šešir 2014.mkv"), "made up");
        File.WriteAllText(Path.Combine(films, "Plavi šešir 2014.srt"), "made up");
    }

    /// <summary>Makes the renamed title untitled again, for the next theme.</summary>
    public static void Undo(string films)
    {
        foreach (var folder in Directory.GetDirectories(films, "*Zvjezdani brod*"))
            Directory.Delete(folder, recursive: true);
        Untitled(films);
    }
}

/// <summary>Answers without the internet.</summary>
internal sealed class MadeUpLookups : ILookupSource, ITitleLookup
{
    private Action<LookupException> _failed = _ => { };

    public Dictionary<string, MovieData> ById { get; } = [];
    public Dictionary<string, MovieData> ByTitle { get; } = [];

    /// <summary>Answers until the daily limit is reached.</summary>
    public int Left { get; set; } = int.MaxValue;

    public async Task<MovieData?> RefreshMovieAsync(string imdbId, string name, CancellationToken cancel = default)
    {
        if (Slow && Left < 6)
            await Task.Delay(Timeout.Infinite, cancel);
        if (Left-- > 0)
            return ById.GetValueOrDefault(imdbId);
        _failed(new LookupLimitException("The daily limit of OMDb is reached. A free key has 1,000 lookups a day."));
        return null;
    }

    public Task<SeriesData?> RefreshSeriesAsync(string imdbId, string name, CancellationToken cancel = default) => Task.FromResult<SeriesData?>(MadeUp.Series(name));

    public ApiKeySource? Keys { get; init; }
    public bool Offline { get; set; }
    public bool Slow { get; set; }

    public ITitleLookup Create(Action<LookupException> failed)
    {
        _failed = failed;
        return this;
    }

    public async Task<MovieData?> FindMovieAsync(string title, int year, CancellationToken cancel = default)
    {
        if (Slow)
            await Task.Delay(Timeout.Infinite, cancel);
        if (Offline)
        {
            _failed(new LookupException("OMDb request failed: the name of the service cannot be resolved"));
            return null;
        }
        if (ByTitle.Count > 0)
            return ByTitle.GetValueOrDefault(title);
        return title.StartsWith("Nepoznat", StringComparison.Ordinal) ? null : MadeUp.Movie(title, year, 7.8, "Sci-Fi, Adventure, ", "Đurđa Primjer");
    }

    public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => Task.FromResult<SeriesData?>(MadeUp.Series(title));

    public string Redact(string text) => text;

    /// <summary>The number of answers before the others wait.</summary>
    public int CoversLeft { get; set; } = int.MaxValue;

    private int _asked;
    public int Asked => _asked;

    /// <summary>Another cover for each title.</summary>
    public bool HasOwnColours { get; init; }

    public async Task<FoundCover> FindCoverAsync(string imdbId, bool isSeries, CancellationToken cancel)
    {
        Interlocked.Increment(ref _asked);
        if (CoversLeft-- <= 0)
            await Task.Delay(Timeout.Infinite, cancel);
        return Offline ? new(CoverAnswer.Failed) : new(CoverAnswer.Found, HasOwnColours ? Draw(Colour(int.Parse(imdbId[2..], System.Globalization.CultureInfo.InvariantCulture)), Brushes.MidnightBlue) : await LoadPosterAsync("", cancel), MadeUp.PosterAddress);
    }

    /// <summary>A drawn poster.</summary>
    public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => Task.FromResult<byte[]?>(Draw(Color.FromRgb(120, 80, 140), Brushes.MidnightBlue));

    /// <summary>One for each number.</summary>
    public static Color Colour(int i) => Color.FromRgb((byte)(60 + (i * 53 % 160)), (byte)(60 + (i * 91 % 140)), (byte)(80 + (i * 37 % 150)));

    public static byte[] Draw(Color sky, Brush hills, int width = 300, int height = 450)
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(width / 300.0, height / 450.0));
            context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(24, 40, 72), sky, 90), null, new Rect(0, 0, 300, 450));
            context.DrawEllipse(Brushes.Bisque, null, new Point(205, 120), 46, 46);
            context.DrawGeometry(hills, null, Geometry.Parse("M0,330 L90,250 L170,320 L240,270 L300,330 L300,450 L0,450 Z"));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var jpeg = new JpegBitmapEncoder { QualityLevel = 90 };
        jpeg.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        jpeg.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>The services in the test of the keys: keys that start with "madeup" are right.</summary>
internal sealed class MadeUpKeys : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var right = request.RequestUri!.Query.Contains("key=madeup", StringComparison.Ordinal);
        return Task.FromResult(new HttpResponseMessage(right ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(right ? """{"Response":"True","Title":"X","imdbID":"tt0133093","movie_results":[{"id":1}]}""" : "{}"),
        });
    }
}
