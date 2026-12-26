using Molim.Core.Lookup;

namespace Molim.ViewModels;

/// <summary>What the view models need from the window.</summary>
public interface IDesktop
{
    /// <returns>Null when the user cancelled.</returns>
    string? PickFolder(string title);

    /// <summary>Asks where to save a file, and whether an existing one may be replaced.</summary>
    /// <returns>Null when the user cancelled.</returns>
    string? PickNewFile(string title, string name);

    /// <summary>Asks for a file to read.</summary>
    /// <returns>Null when the user cancelled.</returns>
    string? PickFile(string title, string filter);

    void OpenFolder(string path);

    /// <summary>Opens a page in the browser.</summary>
    void OpenLink(Uri link);

    void UseTheme(bool dark);

    /// <summary>What a thumbnail shows for a picture file, or null when it is none. Called in the background.</summary>
    object? MakeThumbnail(byte[] image) => image;

    /// <summary>Shows the dialog and returns when it is closed.</summary>
    void ShowAnalyze(AnalyzeViewModel analyze);

    /// <summary>The same for undo.</summary>
    void ShowUndo(UndoViewModel undo);

    /// <summary>The same for changing many titles.</summary>
    void ShowUpdate(UpdateViewModel update);

    /// <summary>The same for getting covers.</summary>
    void ShowCovers(CoversViewModel covers);

    /// <summary>The same for the API keys.</summary>
    void ShowKeys(KeysViewModel keys);
}

/// <summary>Makes the lookups for the window.</summary>
public interface ILookupSource
{
    /// <param name="failed">Receives each failure, also when a title was still found.</param>
    /// <exception cref="MissingKeysException">An API key is not set.</exception>
    ITitleLookup Create(Action<LookupException> failed);

    /// <summary>Where the keys come from, or null when there is nothing to set.</summary>
    ApiKeySource? Keys => null;

    /// <summary>The text without API keys.</summary>
    string Redact(string text);

    /// <summary>The poster as an image file, or null when there is none or it cannot be loaded.</summary>
    Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel);

    /// <summary>Gets the cover of a title by its IMDb id, without using up lookups of OMDb.</summary>
    Task<FoundCover> FindCoverAsync(string imdbId, bool isSeries, CancellationToken cancel) => Task.FromResult(new FoundCover(CoverAnswer.Failed));
}

/// <summary>The real services.</summary>
public sealed class LookupSource(string dataFolder, ApiKeySource keys, HttpMessageHandler? handler = null) : ILookupSource, IDisposable
{
    private readonly Lookups _lookups = new(keys.Load, Path.Combine(dataFolder, "cache"), handler);
    private readonly CoverSource _covers = new(keys.Load, Path.Combine(dataFolder, "cache"), handler);

    public ApiKeySource? Keys => keys;

    public ITitleLookup Create(Action<LookupException> failed) => _lookups.Create(_ => { }, failed);

    public string Redact(string text) => _lookups.Redact(text);

    public Task<byte[]?> LoadPosterAsync(string address, CancellationToken cancel) => _covers.LoadAsync(address, cancel);

    public Task<FoundCover> FindCoverAsync(string imdbId, bool isSeries, CancellationToken cancel) => _covers.FindAsync(imdbId, isSeries, cancel);

    public void Dispose()
    {
        _lookups.Dispose();
        _covers.Dispose();
    }
}
