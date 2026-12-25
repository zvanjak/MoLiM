using System.Globalization;
using Molim.Reports;
using Molim.Store;

namespace Molim.Cli;

internal enum ReportKind
{
    Ratings,
    Decades,
    Genres,
    Directors,
    Actors,
    Missing,
    Sizes,
    Unprocessed,
    Prefixes,
    Search,
}

/// <summary>A report or a search. All of them only read.</summary>
internal sealed record ReportCommand(ReportKind Kind) : Command
{
    /// <summary>Null only for <see cref="ReportKind.Unprocessed"/> and <see cref="ReportKind.Prefixes"/>, which look at folders.</summary>
    public string? Database { get; init; }

    public string? SettingsFile { get; init; }
    public IReadOnlyList<string> Groups { get; init; } = [];
    public IReadOnlyList<string> Folders { get; init; } = [];
    public TitleKind? Titles { get; init; }
    public bool Removed { get; init; }
    public TableFormat Format { get; init; }
    public string? OutputFile { get; init; }

    // Directors and actors
    /// <summary>Null for all titles.</summary>
    public int? Best { get; init; } = 10;
    public int? Least { get; init; }
    public bool ShowTitles { get; init; }

    // Search
    public SearchQuery Query { get; init; } = new();
    public int? Limit { get; init; }

    private static readonly string[] Common = ["--settings", "--group", "--format", "--out"];
    private static readonly string[] FromDatabase = [.. Common, "--db", "--folder", "--kind"];

    public static ReportCommand From(IReadOnlyList<string> args)
    {
        ReportKind kind;
        if (args[0] == "stats")
        {
            var name = args.Count > 1 ? args[1] : "";
            kind = name switch
            {
                "ratings" => ReportKind.Ratings,
                "decades" => ReportKind.Decades,
                "genres" => ReportKind.Genres,
                "directors" => ReportKind.Directors,
                "actors" => ReportKind.Actors,
                "missing" => ReportKind.Missing,
                "sizes" => ReportKind.Sizes,
                _ => throw new UsageException($"Choose one of: stats ratings, decades, genres, directors, actors, missing, sizes{(name.Length > 0 ? $"; not '{name}'" : "")}."),
            };
            args = [$"stats {name}", .. args.Skip(2)];
        }
        else
        {
            kind = args[0] switch { "search" => ReportKind.Search, "prefixes" => ReportKind.Prefixes, _ => ReportKind.Unprocessed };
        }

        var ofFolders = kind is ReportKind.Unprocessed or ReportKind.Prefixes;
        var people = kind is ReportKind.Directors or ReportKind.Actors;
        string[] flags = [.. ofFolders || kind == ReportKind.Sizes ? Array.Empty<string>() : ["--removed"], .. people ? ["--titles"] : Array.Empty<string>()];
        string[] withValue = kind switch
        {
            _ when ofFolders => Common,
            ReportKind.Search => [.. FromDatabase, "--director", "--actor", "--genre", "--title", "--min-rating", "--year", "--limit"],
            _ when people => [.. FromDatabase, "--best", "--least"],
            _ => FromDatabase,
        };
        var (rest, options) = Split(args, flags, withValue, ["--group", "--folder", "--director", "--actor", "--genre"]);
        if (!ofFolders && rest.Count > 0)
            throw new UsageException($"Not an option: {rest[0]}");

        string? One(string name) => options.GetValueOrDefault(name)?[0];
        IReadOnlyList<string> Many(string name) => options.GetValueOrDefault(name) ?? [];
        int? Count(string name) => One(name) is not { } text ? null
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number
            : throw new UsageException($"{name} needs a whole number from 1: {text}");

        var command = new ReportCommand(kind)
        {
            Database = One("--db"),
            SettingsFile = One("--settings"),
            Groups = Many("--group"),
            Folders = ofFolders ? rest : Many("--folder"),
            Titles = One("--kind") switch
            {
                null => null,
                "movies" => TitleKind.Movie,
                "series" => TitleKind.Series,
                var other => throw new UsageException($"--kind is movies or series, not {other}"),
            },
            Removed = options.ContainsKey("--removed"),
            Format = One("--format") switch
            {
                null or "table" => TableFormat.Table,
                "json" => TableFormat.Json,
                "csv" => TableFormat.Csv,
                var other => throw new UsageException($"--format is table, json or csv, not {other}"),
            },
            OutputFile = One("--out"),
            Best = One("--best") == "all" ? null : Count("--best") ?? 10,
            Least = Count("--least"),
            ShowTitles = options.ContainsKey("--titles"),
            Limit = Count("--limit"),
            Query = new SearchQuery
            {
                Directors = Many("--director"),
                Actors = Many("--actor"),
                Genres = Many("--genre"),
                Title = One("--title"),
                MinRating = Rating(One("--min-rating")),
                FromYear = Years(One("--year")).From,
                ToYear = Years(One("--year")).To,
            },
        };
        if (!ofFolders && command.Database is null)
            throw new UsageException("No database was given. Add --db FILE.");
        if (command.Groups.Count > 0 && command.SettingsFile is null)
            throw new UsageException("--group needs --settings FILE, which has the groups.");
        if (command.Removed && (command.Groups.Count > 0 || command.Folders.Count > 0))
            throw new UsageException("--removed cannot be used with --folder or --group: a removed title is in no folder.");
        if (ofFolders && command.Folders.Count == 0 && command.SettingsFile is null)
            throw new UsageException("No folder was given. Name the folders, or add --settings FILE.");
        return command;
    }

    private static double? Rating(string? text) =>
        text is null ? null
        : double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rating) && rating <= 10 ? rating
        : throw new UsageException($"--min-rating needs a number from 0 to 10, such as 7.5: {text}");

    /// <summary>"1995", "1990-1999", "1990-" or "-1989".</summary>
    private static (int? From, int? To) Years(string? text)
    {
        if (text is null)
            return default;
        var parts = text.Split('-');
        int? Year(string part) => part.Length == 0 ? null
            : part.Length == 4 && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? year
            : throw new UsageException($"--year needs a year or years, such as 1995, 1990-1999 or 1990-: {text}");
        if (parts.Length == 1)
            return (Year(text), Year(text));
        if (parts.Length > 2 || text == "-")
            throw new UsageException($"--year needs a year or years, such as 1995, 1990-1999 or 1990-: {text}");
        var (from, to) = (Year(parts[0]), Year(parts[1]));
        return from > to ? throw new UsageException($"The years are the wrong way round: {text}") : (from, to);
    }
}
