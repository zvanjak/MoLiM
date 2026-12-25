using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Molim.Core.Lookup;

namespace Molim.ViewModels;

/// <summary>One of the two keys in the dialog.</summary>
public sealed partial class KeyRow(bool isOmdb, Action changed) : ObservableObject
{
    internal bool IsOmdb { get; } = isOmdb;

    public string Name => IsOmdb ? "OMDb" : "TMDb";

    public string Purpose => IsOmdb ? "For the IMDb id, the rating and the votes. The free key allows 1,000 lookups a day and comes by e-mail."
        : "For the cast, genres, plot and poster. Free with an account: take the short \"API Key\", not the long token.";

    public Uri Link { get; } = new(isOmdb ? "https://www.omdbapi.com/apikey.aspx" : "https://www.themoviedb.org/settings/api");

    /// <summary>What was typed or imported now. Never a key that is in use already.</summary>
    [ObservableProperty]
    public partial string Entered { get; set; } = "";

    partial void OnEnteredChanged(string value)
    {
        (Result, IsBad) = (null, false);
        changed();
    }

    /// <summary>"Saved, ends with 3f"</summary>
    [ObservableProperty]
    public partial string State { get; internal set; } = "";

    [ObservableProperty]
    public partial bool IsMissing { get; internal set; }

    /// <summary>How the test went.</summary>
    [ObservableProperty]
    public partial string? Result { get; internal set; }

    [ObservableProperty]
    public partial bool IsBad { get; internal set; }

    internal string InUse { get; set; } = "";

    internal string Clean => Entered.Trim().Trim('"', '\'');

    /// <summary>Why it cannot be a key, or null.</summary>
    internal string? Wrong => Clean.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c > '~') ? "A key has no spaces and only plain letters and digits."
        : !IsOmdb && Clean.Length > 60 ? "This is the long token. MoLiM needs the short \"API Key\" on the same page." : null;
}

/// <summary>The dialog for the API keys.</summary>
public sealed partial class KeysViewModel : ObservableObject
{
    private readonly ApiKeySource _keys;
    private readonly IDesktop _desktop;
    private readonly CancellationTokenSource _closed = new();

    public KeysViewModel(ApiKeySource keys, IDesktop desktop)
    {
        (_keys, _desktop) = (keys, desktop);
        void Changed()
        {
            Done = null;
            SaveCommand.NotifyCanExecuteChanged();
            TestCommand.NotifyCanExecuteChanged();
        }
        (Omdb, Tmdb) = (new(true, Changed), new(false, Changed));
        Read();
    }

    /// <summary>The dialog should close.</summary>
    public event EventHandler? Closed;

    public KeyRow Omdb { get; }
    public KeyRow Tmdb { get; }

    private KeyRow[] Rows => [Omdb, Tmdb];

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial string? Done { get; private set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(SaveCommand))]
    public partial bool IsTesting { get; private set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    public partial bool HasSaved { get; private set; }

    private void Read()
    {
        var keys = _keys.LoadWithOrigins(out var omdb, out var tmdb, out var problem);
        Problem = problem;
        HasSaved = _keys.HasSaved;
        foreach (var (row, key, origin) in new[] { (Omdb, keys.Omdb, omdb), (Tmdb, keys.Tmdb, tmdb) })
        {
            (row.InUse, row.IsMissing) = (key, origin == KeyOrigin.None);
            // The end is enough to tell two keys apart, and too little to use one.
            var end = key.Length >= 8 ? $", ends with {key[^2..]}" : "";
            row.State = origin switch
            {
                KeyOrigin.Saved => $"Saved in MoLiM{end}",
                KeyOrigin.Environment => $"From the environment variable {(row.IsOmdb ? ApiKeys.OmdbVariable : ApiKeys.TmdbVariable)}{end}",
                KeyOrigin.EnvFile => $"From the .env file{end}",
                _ => "Not set yet",
            };
        }
        TestCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Get(KeyRow row) => _desktop.OpenLink(row.Link);

    private bool CanTest => !IsTesting && Rows.Any(r => r.Clean.Length > 0 || r.InUse.Length > 0);

    /// <summary>Tests what was entered or, where nothing was, the key in use.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        IsTesting = true;
        try
        {
            await Task.WhenAll(Rows.Select(TestAsync));
        }
        catch (OperationCanceledException)
        {
            // The dialog was closed.
        }
        finally
        {
            IsTesting = false;
        }
    }

    private async Task TestAsync(KeyRow row)
    {
        (row.Result, row.IsBad) = (null, false);
        var entered = row.Clean;
        if ((entered.Length > 0 ? entered : row.InUse) is not { Length: > 0 } key)
            return;
        if (entered.Length > 0 && row.Wrong is { } wrong)
        {
            (row.Result, row.IsBad) = (wrong, true);
            return;
        }
        row.Result = "Testing…";
        var result = await _keys.TestAsync(row.IsOmdb, key, _closed.Token);
        if (row.Clean != entered)
            return; // Another key was typed meanwhile.
        (row.Result, row.IsBad) = result switch
        {
            KeyTest.Works => ("The key works.", false),
            KeyTest.LimitReached => ("The key is right, but it has no lookups left today.", false),
            KeyTest.Refused => ($"{row.Name} does not accept this key.{(row.IsOmdb ? " A new key works only after a click on the link in the e-mail." : "")}", true),
            _ => ($"{row.Name} did not answer, so the key was not tested. Is there an internet connection?", true),
        };
    }

    /// <summary>Takes the keys from a file into the fields, where they can be tested before they are saved.</summary>
    [RelayCommand]
    private void Import()
    {
        if (_desktop.PickFile("Choose the .env file with the keys", "Settings with keys (*.env)|*.env|All files (*.*)|*.*") is not { } path)
            return;
        (Problem, Done) = (null, null);
        try
        {
            if (new FileInfo(path).Length > 1_000_000)
            {
                Problem = "This is too large for a file with keys.";
                return;
            }
            var found = ApiKeys.Load(path, _ => null);
            if (found.Omdb.Length > 0)
                Omdb.Entered = found.Omdb;
            if (found.Tmdb.Length > 0)
                Tmdb.Entered = found.Tmdb;
            Done = (found.Omdb.Length > 0, found.Tmdb.Length > 0) switch
            {
                (true, true) => "Both keys were found in the file. Save keeps them; the file stays as it is.",
                (true, false) => "Only the OMDb key was found in the file. Save keeps it.",
                (false, true) => "Only the TMDb key was found in the file. Save keeps it.",
                _ => null,
            };
            if (Done is null)
                Problem = $"The file has no line {ApiKeys.OmdbVariable}=… or {ApiKeys.TmdbVariable}=…";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The file cannot be read: {e.Message}";
        }
    }

    private bool CanSave => !IsTesting && Rows.Any(r => r.Clean.Length > 0);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        var wrong = Rows.Where(r => r.Clean.Length > 0 && r.Wrong is not null).ToList();
        foreach (var row in wrong)
            (row.Result, row.IsBad) = (row.Wrong, true);
        if (wrong.Count > 0)
            return;
        var problem = _keys.Save(Omdb.Clean, Tmdb.Clean);
        if (problem is null)
        {
            foreach (var row in Rows)
            {
                var (result, bad) = (row.Result, row.IsBad);
                row.Entered = "";
                (row.Result, row.IsBad) = (result, bad);
            }
        }
        Read();
        Problem = problem ?? Problem;
        Done = problem is not null ? null : Rows.FirstOrDefault(r => r.IsMissing) is { } missing ? $"Saved. The {missing.Name} key is still missing." : "Saved. MoLiM can look titles up.";
    }

    [RelayCommand(CanExecute = nameof(HasSaved))]
    private void Remove()
    {
        var problem = _keys.Remove();
        Read();
        Problem = problem ?? Problem;
        Done = problem is null ? "The saved keys were removed." : null;
    }

    [RelayCommand]
    private void Close()
    {
        _closed.Cancel();
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
