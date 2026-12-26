using System.Net;
using System.Security.Cryptography;
using System.Text;
using Molim.Core.Lookup;
using Molim.ViewModels;
using Xunit;

namespace Molim.Core.Tests;

/// <summary>Where the API keys come from, how they are saved, and the dialog for them. All keys are made up.</summary>
public sealed class KeysTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("molim-tests-").FullName;
    private readonly Dictionary<string, string> _environment = [];
    private Protector _protector = new(1);
    private FakeHttp _http = new(_ => FakeHttp.Json("{}"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Turns the bytes round, and refuses those of another "user".</summary>
    private sealed class Protector(byte user) : IProtector
    {
        public byte[] Protect(byte[] data) => [user, .. data.Select(b => (byte)~b)];
        public byte[] Unprotect(byte[] data) => data.Length > 0 && data[0] == user ? [.. data.Skip(1).Select(b => (byte)~b)] : throw new CryptographicException("another user");
    }

    private string EnvFile => Path.Combine(_root, ".env");
    private string KeyFile => Path.Combine(_root, "data", "keys.json");
    private ApiKeySource Keys => new(Path.Combine(_root, "data"), _protector, EnvFile) { Environment = _environment.GetValueOrDefault, Handler = _http };

    private (string, KeyOrigin, string, KeyOrigin) Now()
    {
        var keys = Keys.LoadWithOrigins(out var omdb, out var tmdb, out _);
        return (keys.Omdb, omdb, keys.Tmdb, tmdb);
    }

    [Fact]
    public void A_saved_key_wins_then_the_environment_then_the_file()
    {
        Assert.Equal(("", KeyOrigin.None, "", KeyOrigin.None), Now());
        File.WriteAllText(EnvFile, "OMDB_API_KEY=file-omdb\nTMDB_API_KEY=file-tmdb\n");
        Assert.Equal(("file-omdb", KeyOrigin.EnvFile, "file-tmdb", KeyOrigin.EnvFile), Now());
        _environment["OMDB_API_KEY"] = "env-omdb";
        Assert.Equal(("env-omdb", KeyOrigin.Environment, "file-tmdb", KeyOrigin.EnvFile), Now());
        Assert.Null(Keys.Save("saved-omdb", ""));
        Assert.Equal(("saved-omdb", KeyOrigin.Saved, "file-tmdb", KeyOrigin.EnvFile), Now());
        // An empty text keeps what is saved.
        Assert.Null(Keys.Save("", "saved-tmdb"));
        Assert.Equal(("saved-omdb", KeyOrigin.Saved, "saved-tmdb", KeyOrigin.Saved), Now());
        Assert.Null(Keys.Remove());
        Assert.Equal(("env-omdb", KeyOrigin.Environment, "file-tmdb", KeyOrigin.EnvFile), Now());
    }

    [Fact]
    public void The_file_holds_no_readable_key_and_is_only_for_its_user()
    {
        Keys.Save("saved-omdb", "saved-tmdb");
        var text = File.ReadAllText(KeyFile);
        Assert.DoesNotContain("saved-", text);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes("saved-omdb")), text);
        _protector = new(2);
        Assert.Equal("", Keys.LoadWithOrigins(out _, out _, out var problem).Omdb);
        Assert.Contains("Enter them again", problem);
        Assert.Null(Keys.Save("new-omdb", "new-tmdb"));
        Assert.Equal("new-omdb", Now().Item1);
    }

    [Theory, InlineData(""), InlineData("{"), InlineData("null"), InlineData("""{"Omdb":"no base64"}""")]
    public void A_damaged_file_is_no_key(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
        File.WriteAllText(KeyFile, content);
        Assert.Equal(("", KeyOrigin.None, "", KeyOrigin.None), Now());
    }

    // ----------------------------------------------------------------------- //

    private sealed class Desktop : IDesktop
    {
        public string? File { get; init; }
        public Uri? Opened { get; private set; }
        public Action<KeysViewModel> Keys { get; init; } = _ => Assert.Fail("no keys were expected");

        public string? PickFile(string title, string filter) => File;
        public void OpenLink(Uri link) => Opened = link;
        public void ShowKeys(KeysViewModel keys) => Keys(keys);
        public string? PickNewFile(string title, string name) => null;
        public string? PickFolder(string title) => null;
        public void OpenFolder(string path) { }
        public void UseTheme(bool dark) { }
        public void ShowAnalyze(AnalyzeViewModel analyze) { }
        public void ShowCovers(CoversViewModel covers) => Assert.Fail("no covers were expected");
        public void ShowUndo(UndoViewModel undo) { }
        public void ShowUpdate(UpdateViewModel update) { }
    }

    private static string AllText(KeysViewModel keys) => string.Join("\n", keys.Problem, keys.Done, keys.Omdb.State, keys.Omdb.Result, keys.Tmdb.State, keys.Tmdb.Result);

    [Fact]
    public void Keys_are_entered_saved_and_never_shown()
    {
        var keys = new KeysViewModel(Keys, new Desktop());
        Assert.Equal("Not set yet", keys.Omdb.State);
        Assert.False(keys.SaveCommand.CanExecute(null) || keys.TestCommand.CanExecute(null) || keys.RemoveCommand.CanExecute(null));
        keys.Omdb.Entered = " made0up1 ";
        keys.SaveCommand.Execute(null);
        Assert.Equal("Saved. The TMDb key is still missing.", keys.Done);
        keys.Tmdb.Entered = "0123456789abcdef";
        keys.SaveCommand.Execute(null);
        Assert.Equal(("made0up1", "0123456789abcdef"), (Now().Item1, Now().Item3));
        Assert.Equal(("", ""), (keys.Omdb.Entered, keys.Tmdb.Entered));
        Assert.Equal("Saved in MoLiM, ends with p1", keys.Omdb.State);
        Assert.DoesNotContain("made0", AllText(keys));
        keys.RemoveCommand.Execute(null);
        Assert.Equal("Not set yet", keys.Tmdb.State);
    }

    [Fact]
    public void What_cannot_be_a_key_is_not_saved()
    {
        var keys = new KeysViewModel(Keys, new Desktop());
        keys.Omdb.Entered = "two words";
        keys.Tmdb.Entered = new string('x', 200);
        keys.SaveCommand.Execute(null);
        Assert.True(keys.Omdb.IsBad && keys.Tmdb.IsBad);
        Assert.Contains("long token", keys.Tmdb.Result);
        Assert.False(File.Exists(KeyFile));
    }

    [Theory]
    [InlineData(200, """{"Response":"True","Title":"X","imdbID":"tt0133093"}""", "The key works.", false)]
    [InlineData(401, """{"Response":"False","Error":"Request limit reached!"}""", "no lookups left", false)]
    [InlineData(401, """{"Response":"False","Error":"Invalid API key!"}""", "does not accept", true)]
    [InlineData(500, "", "did not answer", true)]
    public async Task The_test_says_what_is_wrong(int status, string body, string result, bool bad)
    {
        _http = new(r => FakeHttp.PathOf(r.RequestUri!) == "omdb" ? FakeHttp.Json(body, (HttpStatusCode)status) : FakeHttp.Json("""{"movie_results":[{"id":603}]}"""));
        Keys.Save("", "saved-tmdb");
        var keys = new KeysViewModel(Keys, new Desktop());
        keys.Omdb.Entered = "made-up-key";
        await keys.TestCommand.ExecuteAsync(null);
        Assert.Contains(result, keys.Omdb.Result);
        Assert.Equal(bad, keys.Omdb.IsBad);
        Assert.Equal("The key works.", keys.Tmdb.Result);
        Assert.Equal(2, _http.Requests.Count);
        Assert.DoesNotContain("made-up-key", AllText(keys));
        // Nothing is saved by a test.
        Assert.Equal("", Now().Item1);
    }

    [Fact]
    public void Keys_are_imported_from_a_file_that_the_user_picks()
    {
        var file = Path.Combine(_root, "other.env");
        File.WriteAllText(file, "# keys\nexport OMDB_API_KEY=\"import01\"\nSOMETHING=else\n");
        var keys = new KeysViewModel(Keys, new Desktop { File = file });
        keys.ImportCommand.Execute(null);
        Assert.Equal("import01", keys.Omdb.Entered);
        Assert.Contains("Only the OMDb key", keys.Done);
        Assert.False(File.Exists(KeyFile));
        File.WriteAllText(file, "nothing");
        keys.ImportCommand.Execute(null);
        Assert.Contains("has no line", keys.Problem);
        var desktop = new Desktop();
        keys = new KeysViewModel(Keys, desktop);
        keys.ImportCommand.Execute(null);
        Assert.Null(keys.Problem);
        keys.GetCommand.Execute(keys.Omdb);
        Assert.Equal("https://www.omdbapi.com/apikey.aspx", desktop.Opened!.AbsoluteUri);
    }

    [Fact]
    public async Task The_window_asks_for_missing_keys()
    {
        using var lookups = new LookupSource(Path.Combine(_root, "data"), Keys);
        var main = new MainViewModel(Path.Combine(_root, "data"), new Desktop
        {
            Keys = keys =>
            {
                keys.Omdb.Entered = "made0up1";
                keys.Tmdb.Entered = "made0up2";
                keys.SaveCommand.Execute(null);
            },
        }, lookups);
        await main.PendingChanges;
        Assert.Contains("two free keys", main.KeysHint);
        Assert.Throws<MissingKeysException>(() => lookups.Create(_ => { }));
        main.SetKeysCommand.Execute(null);
        Assert.Null(main.KeysHint);
        lookups.Create(_ => { });
        Assert.Equal("a *** b", lookups.Redact("a made0up1 b"));
    }
}
