using System.Globalization;
using Molim.Processing;
using Molim.Store;

namespace Molim.ViewModels;

/// <summary>A name and a value in the details.</summary>
public sealed record Fact(string Name, string Value);

/// <param name="Name">"Season 1"</param>
public sealed record SeasonRow(string Name, IReadOnlyList<EpisodeRow> Episodes);

public sealed record EpisodeRow(string Number, string Title, string Rating, string AirDate);

/// <summary>What the pane on the right shows for the selected line.</summary>
public sealed record DetailsViewModel
{
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";

    /// <summary>Why there is not more to show.</summary>
    public string? Message { get; init; }

    /// <summary>It has a name from MoLiM, so there is a place for its cover.</summary>
    public bool HasCover { get; init; }

    /// <summary>For the cover; null when unknown.</summary>
    public string? ImdbId { get; init; }

    public bool IsSeries { get; init; }

    // For the thumbnail; null and empty when unknown.
    public string Genres { get; init; } = "";
    public long? Year { get; init; }
    public long? Runtime { get; init; }
    public double? Rating { get; init; }

    public string? Plot { get; init; }
    public IReadOnlyList<Fact> Facts { get; init; } = [];
    public IReadOnlyList<SeasonRow> Seasons { get; init; } = [];

    /// <summary>Reads the text file of a title that MoLiM named. The file is only read.</summary>
    internal static DetailsViewModel Read(string source, LibraryItem item)
    {
        var plain = new DetailsViewModel { Title = item.Title };
        switch (item.State)
        {
            case ItemState.Untitled when item.LooseFiles.Count > 0:
                return plain with
                {
                    Subtitle = "Loose file without a title",
                    Message = "Analyze looks the title up and shows what it found. If you say it is right, the files get a folder with that name.",
                    Facts = [new("Files", string.Join("\n", item.LooseFiles))],
                };
            case ItemState.Untitled:
                return plain with { Subtitle = "Folder without a title", Message = "Analyze looks the title up and shows what it found. Nothing changes until you say that it is right." };
            case ItemState.Group:
                return plain with { Subtitle = "Folder that holds titles", Message = "Add it as a source to see what is in it." };
            case ItemState.Blocked:
                return plain with { Subtitle = "In the way", Message = new ItemRow(item).WhyNoAnalyze };
        }

        plain = plain with { HasCover = true };
        try
        {
            var folder = new DirectoryInfo(Path.Combine(source, item.Name));
            if (item.LooseFiles.Count > 0)
                return plain with { Message = "This is a loose file." };
            return folder.EnumerateFiles().OrderBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault(f => TitleFileReader.IsTitleFile(f.Name)) is { } file
                ? From(TitleFileReader.Read(file.FullName))
                : plain with { Message = "The folder has a title, but no text file with the details." };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TextFileException)
        {
            return plain with { Message = $"The details cannot be read: {e.Message}" };
        }
    }

    private static DetailsViewModel From(TitleRecord title)
    {
        string People(string role) => string.Join(", ", title.People.GetValueOrDefault(role) ?? []);
        string?[] subtitle = [Number(title.Year), title.SeasonCount is { } n ? $"{Number(n)} seasons" : null, title.Runtime is { } r ? $"{Number(r)} min" : null];
        Fact[] facts =
        [
            new("Rating", title.Rating is { } rating ? $"{RatingText(rating)}{(title.Votes is { } votes ? $"  ({votes.ToString("N0", CultureInfo.CurrentCulture)} votes)" : "")}" : ""),
            new("Genres", string.Join(", ", title.Genres)), new("Directors", People("director")), new("Writers", People("writer")), new("Cast", People("actor")),
            new("Original title", title.ImdbName == title.Name ? "" : title.ImdbName ?? ""), new("Released", title.ReleaseDateText ?? ""),
            new("Countries", title.Countries ?? ""), new("Languages", title.Languages ?? ""), new("IMDb id", title.ImdbId ?? ""),
        ];
        return new()
        {
            Title = title.Name,
            HasCover = true,
            ImdbId = Core.Lookup.ImdbId.Normalize(title.ImdbId),
            IsSeries = title.Kind == TitleKind.Series,
            Genres = string.Join(", ", title.Genres),
            Year = title.Year,
            Runtime = title.Runtime,
            Rating = title.Rating,
            Subtitle = string.Join("  ·  ", subtitle.Where(s => !string.IsNullOrEmpty(s))),
            Plot = title.Plot,
            Facts = [.. facts.Where(f => f.Value.Length > 0)],
            Seasons = [.. title.Seasons.Select(s => new SeasonRow($"Season {Number(s.Number)}",
                [.. s.Episodes.Select((e, i) => new EpisodeRow(Number(i + 1), e.Title ?? "", e.Rating is { } r ? RatingText(r) : "", e.AirDate ?? e.AirDateText ?? ""))]))],
        };
    }

    private static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string RatingText(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
}
