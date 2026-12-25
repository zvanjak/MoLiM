using Microsoft.Data.Sqlite;

namespace Molim.Store;

/// <summary>A movie or series, as the reports need it. Null means unknown.</summary>
public sealed record LibraryTitle
{
    public required TitleKind Kind { get; init; }
    public required string Name { get; init; }
    public string? ImdbId { get; init; }
    public int? Year { get; init; }
    public double? Rating { get; init; }
    public long? Votes { get; init; }

    /// <summary>Always empty for a series: its text file has no directors.</summary>
    public IReadOnlyList<string> Directors { get; init; } = [];

    /// <summary>In the order of the billing.</summary>
    public IReadOnlyList<string> Cast { get; init; } = [];

    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>The folders with this title; empty when it is no longer on the disk.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
}

/// <summary>Reads a library database. The file is opened for reading only and never made.</summary>
public static class LibraryReader
{
    /// <summary>All titles, movies first.</summary>
    /// <exception cref="StoreException">There is no such file, or it is no library that this version can read.</exception>
    public static IReadOnlyList<LibraryTitle> Read(string path)
    {
        if (!File.Exists(path))
            throw new StoreException($"The database does not exist: {path}");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        try
        {
            connection.Open();
            LibraryStore.CheckVersion(connection, path);
            // One transaction, so that an import at the same time cannot mix old and new.
            using var transaction = connection.BeginTransaction(deferred: true);
            return [.. Read(connection, TitleKind.Movie, "movie", "movies"), .. Read(connection, TitleKind.Series, "series", "series")];
        }
        catch (SqliteException e)
        {
            throw new StoreException($"{path}: {e.Message}", e);
        }
    }

    private static List<LibraryTitle> Read(SqliteConnection connection, TitleKind kind, string one, string table)
    {
        var directors = Lists(connection, $"SELECT {one}_id, p.name FROM {one}_people JOIN people p ON p.id = person_id WHERE role = 'director' ORDER BY {one}_id, position");
        var cast = Lists(connection, $"SELECT {one}_id, p.name FROM {one}_people JOIN people p ON p.id = person_id WHERE role = 'actor' ORDER BY {one}_id, position");
        var genres = Lists(connection, $"SELECT {one}_id, g.name FROM {one}_genres JOIN genres g ON g.id = genre_id ORDER BY {one}_id, position");
        var folders = Lists(connection, $"SELECT DISTINCT {one}_id, folder_path FROM {one}_files ORDER BY {one}_id, folder_path");

        var titles = new List<LibraryTitle>();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, name, imdb_id, year, rating, votes FROM {table} ORDER BY id";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            titles.Add(new LibraryTitle
            {
                Kind = kind,
                Name = reader.GetString(1),
                ImdbId = reader.IsDBNull(2) ? null : reader.GetString(2),
                Year = reader.IsDBNull(3) ? null : (int)Math.Clamp(reader.GetInt64(3), int.MinValue, int.MaxValue),
                Rating = reader.IsDBNull(4) ? null : reader.GetDouble(4),
                Votes = reader.IsDBNull(5) ? null : reader.GetInt64(5),
                Directors = directors.GetValueOrDefault(id, []),
                Cast = cast.GetValueOrDefault(id, []),
                Genres = genres.GetValueOrDefault(id, []),
                Folders = folders.GetValueOrDefault(id, []),
            });
        }
        return titles;
    }

    private static Dictionary<long, List<string>> Lists(SqliteConnection connection, string sql)
    {
        var lists = new Dictionary<long, List<string>>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            if (!lists.TryGetValue(id, out var list))
                lists[id] = list = [];
            list.Add(reader.GetString(1));
        }
        return lists;
    }
}
