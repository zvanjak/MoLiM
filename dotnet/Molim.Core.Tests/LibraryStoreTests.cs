using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Molim.Store;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>The database file, and what the comparison with Python cannot show.</summary>
public sealed class LibraryStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;

    private string Library => Path.Combine(_root, "library");
    private string Database => Path.Combine(_root, "molim.db");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Put(string folder, string name = "Heat", string id = "tt0113277", string text = "")
    {
        var path = Path.Combine(Library, folder, $"Film data - {name} (1995).txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"{name} (1995)\nMovieID:   {id}\nYear:      1995\n{text}");
        return path;
    }

    private static long Number(LibraryStore store, string sql)
    {
        using var command = store.Connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public void Refuses_other_databases_and_files_without_changing_them()
    {
        using (var other = new SqliteConnection($"Data Source={Database};Pooling=False"))
        {
            other.Open();
            using var command = other.CreateCommand();
            command.CommandText = "CREATE TABLE notes (x)";
            command.ExecuteNonQuery();
        }
        var text = Path.Combine(_root, "Film data - Heat (1995).txt");
        File.WriteAllText(text, string.Concat(Enumerable.Repeat("Heat (1995)\n", 100)));

        foreach (var (path, reason) in new[] { (Database, "not a MoLiM library"), (text, "not a database") })
        {
            var before = File.ReadAllBytes(path);
            Assert.Contains(reason, Assert.Throws<StoreException>(() => new LibraryStore(path)).Message);
            Assert.Equal(before, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public void Refuses_a_newer_schema()
    {
        using (var store = new LibraryStore(Database))
        {
            using var command = store.Connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99";
            command.ExecuteNonQuery();
        }
        Assert.Contains("schema version 99", Assert.Throws<StoreException>(() => new LibraryStore(Database)).Message);
    }

    [Fact]
    public void Nothing_is_kept_without_a_commit()
    {
        var record = new TitleRecord { Kind = TitleKind.Movie, Name = "Heat", Year = 1995, Genres = ["Crime"] };
        using (var store = new LibraryStore(Database))
            Assert.Equal(SaveOutcome.Added, store.Save(record).Outcome);
        using (var store = new LibraryStore(Database))
        {
            Assert.Equal(0, Number(store, "SELECT count(*) FROM movies"));
            store.Save(record);
            store.Commit();
        }
        using (var store = new LibraryStore(Database))
            Assert.Equal(1, Number(store, "SELECT count(*) FROM movies"));
    }

    [Fact]
    public void A_failed_import_leaves_the_database_as_it_was()
    {
        Put("a");
        using var store = new LibraryStore(Database);
        LibraryImport.Run(store, [Library]);
        using (var command = store.Connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER fail BEFORE INSERT ON movies WHEN NEW.name = 'Ronin' BEGIN SELECT RAISE(ABORT, 'no'); END";
            command.ExecuteNonQuery();
        }
        Put("a", text: "Votes:     5\n");
        Put("b", "Ronin", "tt0122690");
        Assert.Throws<StoreException>(() => LibraryImport.Run(store, [Library]));
        store.Commit();
        Assert.Equal(1, Number(store, "SELECT count(*) FROM movies WHERE votes IS NULL"));
        Assert.Equal(1, Number(store, "SELECT count(*) FROM movies"));
    }

    [Fact]
    public void A_missing_folder_stops_the_import_before_it_starts()
    {
        Put("a");
        using var store = new LibraryStore(Database);
        Assert.Throws<DirectoryNotFoundException>(() => LibraryImport.Run(store, [Library, Path.Combine(_root, "nowhere")]));
        Assert.Equal(0, Number(store, "SELECT count(*) FROM movies"));
    }

    [Fact]
    public void Two_files_for_one_season_are_reported_and_the_rest_is_imported()
    {
        Put("a");
        var folder = Directory.CreateDirectory(Path.Combine(Library, "tv")).FullName;
        File.WriteAllText(Path.Combine(folder, "Series data - Andor (2022).txt"), "Andor (2022)\nMovieID:   tt9253284\n");
        File.WriteAllText(Path.Combine(folder, "Season 1.txt"), "SeasonID:    1\n");
        File.WriteAllText(Path.Combine(folder, "Season 01.txt"), "SeasonID:    1\n");
        using var store = new LibraryStore(Database);
        Assert.Contains("a second file for season 1", Assert.Single(LibraryImport.Run(store, [Library]).Errors).Reason);
        Assert.Equal(1, Number(store, "SELECT count(*) FROM movies"));
        Assert.Equal(0, Number(store, "SELECT count(*) FROM series"));
    }

    [Fact]
    public void A_file_that_another_program_holds_is_reported()
    {
        var path = Put("a");
        Put("b", "Ronin", "tt0122690");
        using var store = new LibraryStore(Database);
        LibraryImport.Run(store, [Library]);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var report = LibraryImport.Run(store, [Library]);
            Assert.Equal(path, Assert.Single(report.Errors).Path);
            Assert.Equal(0, report.RemovedLocations);
        }
        Assert.Equal(2, Number(store, "SELECT count(*) FROM movie_files"));
    }

    [Fact]
    public void Read_only_files_can_be_imported()
    {
        // Opening one for writing would fail.
        var path = Put("a");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var store = new LibraryStore(Database);
            Assert.Empty(LibraryImport.Run(store, [Library]).Errors);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Folders_in_other_letters_are_the_same_place_on_Windows()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Put("a");
        using var store = new LibraryStore(Database);
        LibraryImport.Run(store, [Library]);
        var report = LibraryImport.Run(store, [Library.ToUpperInvariant() + Path.DirectorySeparatorChar]);
        Assert.Equal(0, report.RemovedLocations);
        Assert.Equal(1, Number(store, "SELECT count(*) FROM movie_files"));
    }

    [Fact]
    public void Links_are_listed_and_not_followed()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Put("a");
        var link = Path.Combine(Library, "a", "loop");
        // A junction, because a symbolic link needs special rights on Windows.
        using (var make = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, Library]) { RedirectStandardOutput = true })!)
            make.WaitForExit();
        try
        {
            using var store = new LibraryStore(Database);
            var report = LibraryImport.Run(store, [Library]);
            Assert.Equal((1, link), (report.Files, Assert.Single(report.SkippedLinks)));
            Assert.Empty(report.Errors);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Theory]
    [InlineData("[]", ""), InlineData("['a', \"b's\", 'c\\'d']", "a|b's|c'd"), InlineData("['\\u010d\\xe9\\n\\q', 'x' 'y',]", "čé\n\\q|xy")]
    [InlineData("[None, 1, -2.50, True]", "None|1|-2.5|True"), InlineData(" [ 'a' ] ", "a")]
    [InlineData("['a'", null), InlineData("['a'] b", null), InlineData("[a]", null), InlineData("['a',,]", null), InlineData("[['a']]", null)]
    [InlineData("['a\nb']", null), InlineData("['\\N{DASH}']", null), InlineData("", null), InlineData("{'a': 1}", null)]
    public void Python_lists(string text, string? items) =>
        Assert.Equal(items, PythonLiteral.List(text) is { } list ? string.Join('|', list) : null);

    [Fact]
    public void Texts_sort_by_code_point()
    {
        string[] sorted = ["", "A", "a", "ab", "č", "\uff21", "🎬"];
        Assert.Equal(sorted, sorted.Reverse().Order(Comparer<string>.Create(CodePoints.Compare)));
    }
}
