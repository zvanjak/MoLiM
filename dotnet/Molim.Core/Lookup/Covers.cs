using System.Buffers.Binary;
using System.Net;
using System.Text.RegularExpressions;

namespace Molim.Core.Lookup;

public enum CoverAnswer
{
    Found,

    /// <summary>TMDb has no cover for the title.</summary>
    None,

    /// <summary>This time it could not be had: no network, for example.</summary>
    Failed,

    /// <summary>The TMDb key is missing or wrong, so asking for others is of no use either.</summary>
    NoKey,
}

/// <param name="Image">The file of the picture, only when found.</param>
/// <param name="Address">Where it is from.</param>
public sealed record FoundCover(CoverAnswer Answer, byte[]? Image = null, string? Address = null);

/// <summary>What is taken for a cover: a JPEG or PNG of a sensible size, from TMDb's own picture server.</summary>
public static partial class Cover
{
    public const int LargestFile = 2_000_000;

    /// <summary>Somebody's own cover.jpg can be a large one.</summary>
    public const int LargestOwnFile = 15_000_000;

    // Sharp in the window on a screen at 200%, and about 50 KB.
    private const string Size = "w342";

    [GeneratedRegex(@"^/t/p/(?:w\d{2,4}|original)/(?<file>[A-Za-z0-9_-]+\.(?:jpg|jpeg|png))\z", RegexOptions.CultureInvariant)]
    private static partial Regex PosterPath();

    /// <summary>The address of the same picture in the size that MoLiM keeps, or null when it is not one of TMDb.</summary>
    public static Uri? AddressOf(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "image.tmdb.org" && uri.IsDefaultPort
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 && PosterPath().Match(uri.AbsolutePath) is { Success: true } path
            ? new($"https://image.tmdb.org/t/p/{Size}/{path.Groups["file"].Value}") : null;

    public static bool IsJpeg(ReadOnlySpan<byte> file) => file is [0xff, 0xd8, 0xff, ..];

    /// <summary>Whether a file in a title's folder can be shown.</summary>
    public static bool IsShowable(ReadOnlySpan<byte> file) => file.Length is >= 100 and <= LargestOwnFile && Measure(file) is (>= 20 and <= 10_000, >= 20 and <= 10_000);

    /// <summary>The width and height of a picture that can be a cover, or null for any other file.</summary>
    public static (int Width, int Height)? SizeOf(ReadOnlySpan<byte> file)
    {
        if (file.Length is < 100 or > LargestFile)
            return null;
        var size = Measure(file);
        return size is (>= 90 and <= 2000, >= 90 and <= 3000) ? size : null;
    }

    private static (int Width, int Height)? Measure(ReadOnlySpan<byte> file)
    {
        ReadOnlySpan<byte> png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];
        return file.StartsWith(png) && file.Slice(12, 4).SequenceEqual("IHDR"u8)
            ? (BinaryPrimitives.ReadInt32BigEndian(file[16..]), BinaryPrimitives.ReadInt32BigEndian(file[20..]))
            : JpegSize(file);
    }

    private static (int Width, int Height)? JpegSize(ReadOnlySpan<byte> file)
    {
        if (file[0] != 0xff || file[1] != 0xd8)
            return null;
        // From part to part until the one with the size.
        for (var at = 2; at + 9 < file.Length;)
        {
            if (file[at] != 0xff)
                return null;
            var part = file[at + 1];
            if (part == 0xff)
            {
                at++;
                continue;
            }
            if (part is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
                return (BinaryPrimitives.ReadUInt16BigEndian(file[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(file[(at + 5)..]));
            if (part is 0xda or 0xd9)
                return null;
            var length = BinaryPrimitives.ReadUInt16BigEndian(file[(at + 2)..]);
            if (length < 2)
                return null;
            at += 2 + length;
        }
        return null;
    }
}

/// <summary>
/// Gets covers from TMDb by IMDb id. OMDb is never asked, because a free key has few lookups a day. Nothing here
/// throws when a cover cannot be had; it is never worth more than a gap in the window.
/// </summary>
/// <param name="cacheFolder">The folder of the kept lookups, where an address may be known already. It is only read.</param>
public sealed class CoverSource(Func<ApiKeys> loadKeys, string cacheFolder, HttpMessageHandler? handler = null, ApiOptions? options = null) : IDisposable
{
    // Never to another server: an answer that points elsewhere is no cover.
    private readonly HttpClient _pictures = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: handler is null)
    {
        Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = Cover.LargestFile,
    };

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly Lock _lock = new();
    private (string Key, TmdbClient Client)? _tmdb;

    public async Task<FoundCover> FindAsync(string imdbId, bool isSeries, CancellationToken cancel = default)
    {
        if (!ImdbId.IsValid(imdbId))
            return new(CoverAnswer.None);
        var cache = new LookupCache(cacheFolder, LookupService.DefaultCacheLifetime, options?.Time ?? TimeProvider.System, null);
        var known = isSeries ? cache.LoadSeries(imdbId, "")?.CoverUrl : cache.LoadMovie(imdbId, "")?.CoverUrl;
        if (await LoadAsync(known, cancel).ConfigureAwait(false) is { } kept)
            return new(CoverAnswer.Found, kept, Cover.AddressOf(known)!.AbsoluteUri);
        try
        {
            if (Client() is not { } tmdb)
                return new(CoverAnswer.NoKey);
            if (await tmdb.FindPosterAsync(imdbId, isSeries, cancel).ConfigureAwait(false) is not { } address)
                return new(CoverAnswer.None);
            return await LoadAsync(address, cancel).ConfigureAwait(false) is { } image
                ? new(CoverAnswer.Found, image, Cover.AddressOf(address)!.AbsoluteUri) : new(CoverAnswer.Failed);
        }
        catch (LookupAuthException)
        {
            return new(CoverAnswer.NoKey);
        }
        catch (LookupNotFoundException)
        {
            return new(CoverAnswer.None);
        }
        catch (LookupException)
        {
            return new(CoverAnswer.Failed);
        }
    }

    /// <summary>The picture at an address of TMDb, in the size that MoLiM keeps, or null.</summary>
    public async Task<byte[]?> LoadAsync(string? address, CancellationToken cancel = default)
    {
        if (Cover.AddressOf(address) is not { } uri)
            return null;
        try
        {
            using var response = await _pictures.GetAsync(uri, cancel).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                return null;
            var file = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
            return Cover.SizeOf(file) is null ? null : file;
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            return null;
        }
    }

    // The same client for all, because it keeps the pause between two calls.
    private TmdbClient? Client()
    {
        var key = loadKeys().Tmdb;
        if (key.Length == 0)
            return null;
        lock (_lock)
        {
            if (_tmdb?.Key != key)
                _tmdb = (key, new TmdbClient(_http, key, options ?? new ApiOptions { Retries = 1 }));
            return _tmdb!.Value.Client;
        }
    }

    public void Dispose()
    {
        _pictures.Dispose();
        _http.Dispose();
    }
}
