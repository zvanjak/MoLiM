using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Molim.Store;

/// <summary>The database file cannot be used as a MoLiM library, or a change of it failed.</summary>
public sealed class StoreException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What saving a title did.</summary>
public enum SaveOutcome
{
    Added,
    Updated,

    /// <summary>The database has the same data already.</summary>
    Unchanged,

    /// <summary>The database has data that was saved later, or an IMDb id that the record lacks.</summary>
    Kept,
}

/// <summary>
/// One open library database, as molim_db/schema.sql defines it; the Python version uses the same files.
/// Nothing is kept until <see cref="Commit"/>.
/// </summary>
public sealed class LibraryStore : IDisposable
{
    // Both must match schema.sql.
    private const long ApplicationId = 1299139661;
    private const long SchemaVersion = 1;

    private readonly TimeProvider _time;
    private bool _changing;

    /// <summary>Opens a library, or makes a new one when the file does not exist or is empty.</summary>
    /// <param name="path">The database file, or ":memory:".</param>
    /// <exception cref="StoreException">The file is something else, or of another version. It is not changed.</exception>
    public LibraryStore(string path, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        // Without pooling, closing really closes the file and drops what was not committed.
        Connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString());
        try
        {
            Connection.Open();
            Prepare(path);
        }
        catch (SqliteException e)
        {
            Connection.Dispose();
            throw new StoreException($"{path}: {e.Message}", e);
        }
        catch
        {
            Connection.Dispose();
            throw;
        }
    }

    /// <summary>For queries; docs/DATABASE.md describes the tables.</summary>
    public SqliteConnection Connection { get; }

    public void Dispose() => Connection.Dispose();

    public void Commit() => End("COMMIT");

    public void Rollback() => End("ROLLBACK");

    private void End(string how)
    {
        if (!_changing)
            return;
        Run(how);
        _changing = false;
    }

    private void Prepare(string path)
    {
        if (Number("SELECT count(*) FROM sqlite_master") == 0)
        {
            // Alone, because a cover can be saved while the folders are read for the first time.
            Run("BEGIN IMMEDIATE");
            if (Number("SELECT count(*) FROM sqlite_master") > 0)
            {
                Run("ROLLBACK");
                CheckVersion(Connection, path);
                return;
            }
            using var schema = new StreamReader(typeof(LibraryStore).Assembly.GetManifestResourceStream("schema.sql")!);
            // The database keeps this text; with \n it is the same as from the Python version.
            Run($"{schema.ReadToEnd().Replace("\r\n", "\n")}\nCOMMIT;");
            return;
        }
        CheckVersion(Connection, path);
    }

    /// <exception cref="StoreException">The database is something else, or of another version.</exception>
    internal static void CheckVersion(SqliteConnection connection, string path)
    {
        long Pragma(string name)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA {name}";
            return (long)command.ExecuteScalar()!;
        }
        if (Pragma("application_id") != ApplicationId)
            throw new StoreException($"{path} is a database, but not a MoLiM library");
        var version = Pragma("user_version");
        if (version != SchemaVersion)
            throw new StoreException(string.Create(CultureInfo.InvariantCulture, $"{path} has schema version {version}; this MoLiM supports {SchemaVersion}"));
    }

    // ----------------------------------------------------------------------- //
    // Titles

    /// <summary>Adds or updates a title, found by its IMDb id or else by its name and year.</summary>
    public (long Id, SaveOutcome Outcome) Save(TitleRecord record)
    {
        var table = record.Kind == TitleKind.Movie ? "movies" : "series";
        var hash = record.Hash();
        var now = _time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        List<(string Column, object? Value)> values =
        [
            ("imdb_id", record.ImdbId), ("name", record.Name), ("imdb_name", record.ImdbName), ("year", record.Year),
            ("runtime_min", record.Runtime), ("rating", record.Rating), ("votes", record.Votes), ("countries", record.Countries),
            ("languages", record.Languages), ("plot", record.Plot), ("saved_on", record.SavedOn), ("import_hash", hash), ("updated_at", now),
        ];
        values.AddRange(record.Kind == TitleKind.Movie
            ?
            [
                ("release_date", record.ReleaseDate), ("release_date_text", record.ReleaseDateText),
                ("top250_rank", record.Top250Rank), ("box_office_text", record.BoxOfficeText),
            ]
            : [("num_seasons", record.SeasonCount)]);

        long id;
        SaveOutcome outcome;
        if (Find(table, record) is { } existing)
        {
            id = existing.Id;
            if (existing.Hash == hash)
                return (id, SaveOutcome.Unchanged);
            if (existing.ImdbId is not null && record.ImdbId is null)
                return (id, SaveOutcome.Kept);
            if (string.CompareOrdinal(record.SavedOn ?? "", existing.SavedOn ?? "") < 0)
            {
                if (record.ImdbId is not null && existing.ImdbId is null)
                    Change($"UPDATE {table} SET imdb_id = ? WHERE id = ?", record.ImdbId, id);
                return (id, SaveOutcome.Kept);
            }
            Change($"UPDATE {table} SET {string.Join(", ", values.Select(v => v.Column + " = ?"))} WHERE id = ?", [.. values.Select(v => v.Value), id]);
            outcome = SaveOutcome.Updated;
        }
        else
        {
            values.Add(("created_at", now));
            id = Insert(table, [.. values]);
            outcome = SaveOutcome.Added;
        }
        SaveDetails(record, id);
        return (id, outcome);
    }

    private sealed record Existing(long Id, string? ImdbId, string? Hash, string? SavedOn);

    private Existing? Find(string table, TitleRecord record)
    {
        var select = $"SELECT id, imdb_id, import_hash, saved_on FROM {table}";
        static Existing Row(SqliteDataReader row) => new(row.GetInt64(0), Text(row, 1), Text(row, 2), Text(row, 3));

        if (record.ImdbId is not null && Query($"{select} WHERE imdb_id = ?", Row, record.ImdbId) is [var same])
            return same;
        var withoutId = record.ImdbId is null ? "" : "AND imdb_id IS NULL";
        var rows = Query($"{select} WHERE name = ? AND year IS ? {withoutId} ORDER BY imdb_id IS NOT NULL", Row, record.Name, record.Year);
        // Two titles with different ids can share a name and year. Then a record without an id surely belongs to neither.
        return rows.Count > 0 && (rows.Count == 1 || rows[0].ImdbId is null) ? rows[0] : null;
    }

    private void SaveDetails(TitleRecord record, long id)
    {
        var kind = Kind(record.Kind);
        Change($"DELETE FROM {kind}_genres WHERE {kind}_id = ?", id);
        foreach (var (position, name) in record.Genres.Index())
            Insert($"{kind}_genres", ($"{kind}_id", id), ("genre_id", NameId("genres", name)), ("position", position + 1));

        Change($"DELETE FROM {kind}_people WHERE {kind}_id = ?", id);
        foreach (var (role, names) in record.People)
        {
            foreach (var (position, name) in names.Index())
                Insert($"{kind}_people", ($"{kind}_id", id), ("person_id", NameId("people", name)), ("role", role), ("position", position + 1));
        }

        if (record.Kind == TitleKind.Movie)
        {
            Change("DELETE FROM movie_box_office WHERE movie_id = ?", id);
            foreach (var (figure, money) in record.BoxOffice)
                Insert("movie_box_office", ("movie_id", id), ("kind", figure), ("amount", money.Amount), ("currency", money.Currency));
            return;
        }

        Change("DELETE FROM seasons WHERE series_id = ?", id);
        foreach (var season in record.Seasons)
        {
            var seasonId = Insert("seasons", ("series_id", id), ("season_number", season.Number), ("num_episodes", season.EpisodeCount));
            foreach (var e in season.Episodes)
            {
                Insert("episodes", ("season_id", seasonId), ("episode_number", e.Number), ("title", e.Title), ("air_date", e.AirDate),
                    ("air_date_text", e.AirDateText), ("year", e.Year), ("rating", e.Rating), ("votes", e.Votes), ("plot", e.Plot));
            }
        }
    }

    private long NameId(string table, string name)
    {
        Change($"INSERT INTO {table} (name) VALUES (?) ON CONFLICT (name) DO NOTHING", name);
        return Number($"SELECT id FROM {table} WHERE name = ?", name);
    }

    // ----------------------------------------------------------------------- //
    // Locations

    /// <summary>The path of every known data file, with the id of its title.</summary>
    public Dictionary<string, long> Locations(TitleKind kind) =>
        Query($"SELECT data_file, {Kind(kind)}_id FROM {Kind(kind)}_files", row => (File: row.GetString(0), Id: row.GetInt64(1))).ToDictionary(l => l.File, l => l.Id);

    public void SaveLocation(TitleKind kind, long titleId, string dataFile, string folder)
    {
        var name = Kind(kind);
        Change($"INSERT INTO {name}_files (data_file, folder_path, {name}_id) VALUES (?, ?, ?) ON CONFLICT (data_file) DO UPDATE SET"
            + $" folder_path = excluded.folder_path, {name}_id = excluded.{name}_id", dataFile, folder, titleId);
    }

    /// <summary>Forgets where a title was found. The title stays, and so does the file.</summary>
    public void RemoveLocation(TitleKind kind, string dataFile) => Change($"DELETE FROM {Kind(kind)}_files WHERE data_file = ?", dataFile);

    /// <summary>Drops the people and genres that no title has any more.</summary>
    public void RemoveUnusedNames()
    {
        foreach (var (table, key) in new[] { ("people", "person_id"), ("genres", "genre_id") })
            Change($"DELETE FROM {table} WHERE id NOT IN (SELECT {key} FROM movie_{table} UNION SELECT {key} FROM series_{table})");
    }

    // ----------------------------------------------------------------------- //
    // SQL. Table and column names in it are always from this class, values always parameters.

    private static string Kind(TitleKind kind) => kind == TitleKind.Movie ? "movie" : "series";

    private static string? Text(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    private long Insert(string table, params (string Column, object? Value)[] values)
    {
        Change($"INSERT INTO {table} ({string.Join(", ", values.Select(v => v.Column))}) VALUES ({string.Join(", ", values.Select(_ => "?"))})",
            [.. values.Select(v => v.Value)]);
        return Number("SELECT last_insert_rowid()");
    }

    private void Change(string sql, params object?[] values)
    {
        if (!_changing)
        {
            Run("BEGIN");
            _changing = true;
        }
        Run(sql, values);
    }

    private void Run(string sql, params object?[] values) => Guard(() =>
    {
        using var command = Command(sql, values);
        return command.ExecuteNonQuery();
    });

    private long Number(string sql, params object?[] values) => Query(sql, row => row.GetInt64(0), values)[0];

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values) => Guard(() =>
    {
        using var command = Command(sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    });

    private SqliteCommand Command(string sql, object?[] values)
    {
        var command = Connection.CreateCommand();
        // Microsoft.Data.Sqlite has named parameters only.
        var parts = sql.Split('?');
        if (values.Length > 0)
        {
            sql = string.Concat(parts.Select((part, i) => i < values.Length ? $"{part}$p{i.ToString(CultureInfo.InvariantCulture)}" : part));
            foreach (var (i, value) in values.Index())
                command.Parameters.AddWithValue($"$p{i.ToString(CultureInfo.InvariantCulture)}", value ?? DBNull.Value);
        }
        command.CommandText = sql;
        return command;
    }

    private T Guard<T>(Func<T> run)
    {
        try
        {
            return run();
        }
        catch (SqliteException e)
        {
            throw new StoreException($"{Connection.DataSource}: {e.Message}", e);
        }
    }
}
