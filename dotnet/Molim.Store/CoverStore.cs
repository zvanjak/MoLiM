using System.Globalization;
using Microsoft.Data.Sqlite;
using Molim.Core.Lookup;

namespace Molim.Store;

/// <param name="Image">Null when TMDb had none.</param>
/// <param name="SavedAt">When TMDb was asked.</param>
public sealed record StoredCover(byte[]? Image, string? Address, DateTimeOffset SavedAt);

/// <summary>
/// The covers in the library database, by IMDb id. The table is an addition that the Python version does not know and
/// does not mind, so the schema version stays. It is made with the first cover.
/// </summary>
public sealed class CoverStore(string path, TimeProvider? time = null)
{
    /// <summary>TMDb allows its pictures to be kept for 6 months.</summary>
    public static readonly TimeSpan LongestKept = TimeSpan.FromDays(180);

    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    // No CHECK that a later version could stumble over. docs/DATABASE.md describes it.
    private const string Table = """
        CREATE TABLE IF NOT EXISTS covers (
            imdb_id     TEXT PRIMARY KEY CHECK (imdb_id GLOB 'tt[0-9]*'),
            kind        TEXT NOT NULL,      -- 'movie' or 'series'
            image       BLOB,               -- the JPEG or PNG file; NULL when TMDb had none
            width       INTEGER,
            height      INTEGER,
            source_url  TEXT,
            fetched_at  TEXT NOT NULL       -- TMDb allows 6 months
        )
        """;

    // The hashes of the cover.jpg files that MoLiM wrote, wherever they are now. Without the pictures.
    private const string FileTable = """
        CREATE TABLE IF NOT EXISTS cover_files (
            sha256      TEXT NOT NULL,
            imdb_id     TEXT NOT NULL,
            fetched_at  TEXT NOT NULL,      -- when TMDb sent the picture
            PRIMARY KEY (sha256, imdb_id)
        )
        """;

    // Two covers at the same time must not both make the backup and the table.
    private static readonly Lock Writing = new();

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>What is known about the cover of a title, or null for nothing. A picture that is too old counts as nothing.</summary>
    /// <exception cref="StoreException">The database cannot be read.</exception>
    public StoredCover? Read(string imdbId) => Query("covers", "SELECT image, source_url, fetched_at FROM covers WHERE imdb_id = $id AND fetched_at > $oldest",
        row => new StoredCover(row.IsDBNull(0) ? null : row.GetFieldValue<byte[]>(0), row.IsDBNull(1) ? null : row.GetString(1), Time(row.GetString(2))), ("$id", imdbId)).FirstOrDefault();

    /// <summary>For every title, whether it has a picture and since when.</summary>
    /// <exception cref="StoreException">The database cannot be read.</exception>
    public IReadOnlyDictionary<string, (bool HasImage, DateTimeOffset SavedAt)> ReadAll() =>
        Query("covers", "SELECT imdb_id, image IS NOT NULL, fetched_at FROM covers WHERE fetched_at > $oldest", row => (Id: row.GetString(0), Has: row.GetBoolean(1), At: Time(row.GetString(2))))
            .ToDictionary(c => c.Id, c => (c.Has, c.At), StringComparer.Ordinal);

    /// <summary>The titles for which MoLiM wrote a cover.jpg with this hash. None when it wrote no such file.</summary>
    /// <exception cref="StoreException">The database cannot be read.</exception>
    public IReadOnlyList<(string ImdbId, DateTimeOffset SavedAt)> ReadFiles(string sha256) =>
        Query("cover_files", "SELECT imdb_id, fetched_at FROM cover_files WHERE sha256 = $hash", row => (row.GetString(0), Time(row.GetString(1))), ("$hash", sha256));

    /// <summary>Whether a cover.jpg of MoLiM can be from before a time.</summary>
    /// <exception cref="StoreException">The database cannot be read.</exception>
    public bool HasFilesBefore(DateTimeOffset time) => Query("cover_files", "SELECT 1 FROM cover_files WHERE fetched_at < $time LIMIT 1", _ => true, ("$time", Text(time))).Count > 0;

    /// <summary>Records a cover.jpg that MoLiM writes.</summary>
    /// <exception cref="StoreException">The database cannot be changed.</exception>
    public void SaveFile(string sha256, string imdbId, DateTimeOffset savedAt) => Change("""
        INSERT INTO cover_files (sha256, imdb_id, fetched_at) VALUES ($hash, $id, $time)
        ON CONFLICT (sha256, imdb_id) DO UPDATE SET fetched_at = max(fetched_at, excluded.fetched_at)
        """, ("$hash", sha256), ("$id", imdbId), ("$time", Text(savedAt)));

    /// <summary>Saves a cover, or that there is none. A picture that is there stays when there is none now.</summary>
    /// <exception cref="ArgumentException">The file is no cover.</exception>
    /// <exception cref="StoreException">The database cannot be changed. It is as it was.</exception>
    /// <param name="savedAt">When TMDb sent it; null for now.</param>
    public void Save(string imdbId, TitleKind kind, byte[]? image, string? address, DateTimeOffset? savedAt = null)
    {
        (int Width, int Height)? size = image is null ? null : Cover.SizeOf(image) ?? throw new ArgumentException("This is no picture that can be a cover.", nameof(image));
        Change($"""
            INSERT INTO covers (imdb_id, kind, image, width, height, source_url, fetched_at) VALUES ($id, $kind, $image, $width, $height, $address, $now)
            ON CONFLICT (imdb_id) DO UPDATE SET kind = excluded.kind, image = excluded.image, width = excluded.width, height = excluded.height,
                source_url = excluded.source_url, fetched_at = excluded.fetched_at
            {(image is null ? "WHERE covers.image IS NULL" : "")}
            """,
            ("$id", imdbId), ("$kind", kind == TitleKind.Movie ? "movie" : "series"), ("$image", image), ("$width", size?.Width), ("$height", size?.Height),
            ("$address", address), ("$now", Text(savedAt ?? _time.GetUtcNow())));
    }

    private void Change(string sql, params (string Name, object? Value)[] values)
    {
        lock (Writing)
        {
            Guard(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                using var store = new LibraryStore(path, _time);
                Prepare(store.Connection);
                using var command = store.Connection.CreateCommand();
                command.CommandText = sql;
                foreach (var (name, value) in values)
                    command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                return command.ExecuteNonQuery();
            });
        }
    }

    /// <summary>Deletes the pictures that were kept as long as TMDb allows.</summary>
    /// <exception cref="StoreException">The database cannot be changed.</exception>
    public void RemoveOld()
    {
        if (Query("covers", "SELECT 1 FROM covers WHERE fetched_at <= $oldest LIMIT 1", _ => true).Count == 0)
            return;
        lock (Writing)
        {
            Guard(() =>
            {
                using var store = new LibraryStore(path, _time);
                using var command = store.Connection.CreateCommand();
                command.CommandText = "DELETE FROM covers WHERE fetched_at <= $oldest";
                command.Parameters.AddWithValue("$oldest", Oldest);
                return command.ExecuteNonQuery();
            });
        }
    }

    private void Prepare(SqliteConnection connection)
    {
        long Number(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return (long)command.ExecuteScalar()!;
        }
        if (HasTable(connection, "covers") && HasTable(connection, "cover_files"))
            return;
        // A library from before the covers is copied first, although adding a table changes nothing in the others.
        if (Number("SELECT EXISTS (SELECT 1 FROM movies) OR EXISTS (SELECT 1 FROM series)") != 0)
        {
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "backups")).FullName;
            using var copy = connection.CreateCommand();
            copy.CommandText = "VACUUM INTO $copy";
            copy.Parameters.AddWithValue("$copy", Path.Combine(folder, $"library.before-covers-{_time.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.db"));
            copy.ExecuteNonQuery();
        }
        using var make = connection.CreateCommand();
        make.CommandText = $"BEGIN IMMEDIATE; {Table}; {FileTable}; COMMIT;";
        make.ExecuteNonQuery();
    }

    private static bool HasTable(SqliteConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", name);
        return (long)command.ExecuteScalar()! > 0;
    }

    private List<T> Query<T>(string table, string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] values) 
    {
        // In turn with the saves of this program. A save can wait long for the library while the folders are read into it,
        // and the window must not wait with it: reading beside it works too.
        var isAlone = Writing.TryEnter(TimeSpan.FromMilliseconds(500));
        try
        {
            return Guard(() => QueryNow(table, sql, read, values));
        }
        finally
        {
            if (isAlone)
                Writing.Exit();
        }
    }

    private List<T> QueryNow<T>(string table, string sql, Func<SqliteDataReader, T> read, (string Name, object Value)[] values)
    {
        if (!File.Exists(path))
            return [];
        // Not read-only: a reader that meets the journal of a save, or of a crash, must be able to deal with it.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadWrite }.ToString());
        connection.Open();
        // First, because a library that is just being made is still empty.
        if (!HasTable(connection, table))
            return [];
        LibraryStore.CheckVersion(connection, path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values.Append(("$oldest", Oldest)).Where(v => sql.Contains(v.Item1, StringComparison.Ordinal)))
            command.Parameters.AddWithValue(name, value);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    }

    private T Guard<T>(Func<T> run)
    {
        try
        {
            return run();
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or FormatException)
        {
            throw new StoreException($"{path}: {e.Message}", e);
        }
    }

    private string Oldest => Text(_time.GetUtcNow() - LongestKept);

    private static string Text(DateTimeOffset time) => time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string text) => DateTimeOffset.ParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
