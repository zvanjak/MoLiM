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

    private const string Cast = "Mia Uzorak, Žarko Primjer, Čedo Izmišljeni, Šime Nitko, Alex Sample, Đuro Primjerić, ";

    public static MovieData Movie(string title, int year, double rating, string genres, string director) => new()
    {
        Name = title, ImdbName = title, Year = year, Rating = rating, Votes = 48_213, Genres = genres, Directors = director, Writers = "Čedo Izmišljeni", ImdbId = "tt0000000",
        CastLeads = "Mia Uzorak, Žarko Primjer, ", CastComplete = Cast, Runtime = "112", Countries = "Croatia", Languages = "Croatian", Released = "12 Nov " + year,
        Plot = "A made-up story for this picture: two neighbours find a map in an old piano and follow it through a town where every clock shows a different time.",
        CoverUrl = "made-up",
    };

    public static SeriesData Series(string title) => new()
    {
        Name = title, ImdbName = title, Year = 2018, SeasonCount = 2, Rating = 8.4, Votes = 9_120, Genres = "Drama, Comedy, ", CastLeads = "Mia Uzorak, ", CastComplete = Cast, ImdbId = "tt0000000",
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
        return title.StartsWith("Nepoznat", StringComparison.Ordinal) ? null : MadeUp.Movie(title, year, 7.8, "Sci-Fi, Adventure, ", "Đurđa Primjer");
    }

    public Task<SeriesData?> FindSeriesAsync(string title, CancellationToken cancel = default) => Task.FromResult<SeriesData?>(MadeUp.Series(title));

    public string Redact(string text) => text;

    /// <summary>A drawn poster.</summary>
    public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel)
    {
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(24, 40, 72), Color.FromRgb(120, 80, 140), 90), null, new Rect(0, 0, 300, 450));
            context.DrawEllipse(Brushes.Bisque, null, new Point(205, 120), 46, 46);
            context.DrawGeometry(Brushes.MidnightBlue, null, Geometry.Parse("M0,330 L90,250 L170,320 L240,270 L300,330 L300,450 L0,450 Z"));
        }
        var bitmap = new RenderTargetBitmap(300, 450, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        png.Save(stream);
        return Task.FromResult<byte[]?>(stream.ToArray());
    }
}
