namespace Molim.Core;

/// <summary>What a movie and a series have in common.</summary>
public abstract class TitleData
{
    /// <summary>The title as it stands in the folder name.</summary>
    public required string Name { get; set; }

    /// <summary>The title on IMDb.</summary>
    public string ImdbName { get; set; } = "";

    /// <summary>"tt0113277"; older files have the digits only, and "0" means unknown.</summary>
    public string ImdbId { get; set; } = "0";

    /// <summary>0 when unknown.</summary>
    public int Year { get; set; }

    /// <summary>Minutes, as the text in the file: some old files have no number there.</summary>
    public string Runtime { get; set; } = "0";

    /// <summary>0 when unknown.</summary>
    public double Rating { get; set; }

    public long Votes { get; set; }

    public string Genres { get; set; } = "";
    public string Writers { get; set; } = "";
    public string Countries { get; set; } = "";
    public string Languages { get; set; } = "";

    /// <summary>The few names that go into the folder name.</summary>
    public string CastLeads { get; set; } = "";

    public string CastComplete { get; set; } = "";

    /// <summary>Null is written as "None", like the Python version does.</summary>
    public string? Plot { get; set; } = "";
}

public sealed class MovieData : TitleData
{
    /// <summary>0 when the movie is not among the top 250.</summary>
    public int Top250Rank { get; set; }

    /// <summary>The date as the source writes it, for example "15 Dec 1995".</summary>
    public string Released { get; set; } = "";

    public string Directors { get; set; } = "";
    public string Producers { get; set; } = "";
    public string BoxOffice { get; set; } = "";
}

public sealed class SeriesData : TitleData
{
    public int SeasonCount { get; set; }
    public List<SeasonData> Seasons { get; init; } = [];
}

public sealed class SeasonData
{
    public required int Number { get; set; }
    public int EpisodeCount { get; set; }
    public List<EpisodeData> Episodes { get; init; } = [];
}

public sealed class EpisodeData
{
    public required string Title { get; set; }
    public double Rating { get; set; }
    public long Votes { get; set; }
    public string AirDate { get; set; } = "";
    public int Year { get; set; }
    public string Plot { get; set; } = "";
}
