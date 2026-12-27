using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Search;

namespace HermitCrab.Engine.Library.Updates;

/// <summary>How a check for a library update went.</summary>
public enum LibraryUpdateOutcome
{
    /// <summary>Updates are turned off, or this HermitCrab trusts no key: nothing was fetched.</summary>
    Off,

    /// <summary>The last check was less than a day ago.</summary>
    NotDue,

    /// <summary>The download didn't happen: offline, a server error, or the cache couldn't be written.</summary>
    Failed,

    /// <summary>The published file is the one already here, or one no newer than the library HermitCrab was built with.</summary>
    Unchanged,

    /// <summary>The published file was refused; nothing changed.</summary>
    Refused,

    /// <summary>A newer library was verified and saved as the last good copy.</summary>
    Saved,
}

/// <param name="Outcome">How it went.</param>
/// <param name="Note">One plain sentence for the Log; null when there's nothing worth saying.</param>
public sealed record LibraryUpdate(LibraryUpdateOutcome Outcome, string? Note = null);

/// <param name="Newer">The last good copy, verified again just now, when it's newer than the built-in library; null
/// means use the built-in one.</param>
/// <param name="Note">One plain sentence for the Log when a copy was there but set aside.</param>
public sealed record LibraryLoad(VerifiedLibrary? Newer, string? Note = null);

/// <summary>
/// Library updates on this machine (docs/how-it-works.md#library-updates): at most once a day, in the background,
/// download the published signed library, and keep it as the last good copy in HermitCrab's cache once
/// <see cref="SignedLibrary.Accept"/> passes it. Loading the library takes the copy only after verifying it again,
/// because any program can write to the cache. Nothing here throws for a network or file problem: a failure leaves
/// the built-in library, and a sentence for the Log.
///
/// The cache holds <see cref="CopyName"/>, the whole signed file, and <see cref="StateName"/>, when it last checked
/// and the server's ETag. The state is a convenience only: nothing in it decides what's trusted.
/// </summary>
public sealed class LibraryUpdates
{
    /// <summary>The rolling GitHub release the library is published to (docs/releasing.md#library-updates).</summary>
    public static readonly Uri Address = new("https://github.com/hermitcrab-sh/hermitcrab/releases/download/library/hermitcrab-library.signed");

    public const string CopyName = "library.signed";

    public const string StateName = "library-updates.json";

    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly string _folder;
    private readonly IIndexDownloader _downloader;
    private readonly TimeProvider _clock;
    private readonly IReadOnlyList<string> _trustedKeys;
    private readonly LibraryBaseline _builtIn;
    private readonly Uri _address;

    /// <param name="cacheFolder">HermitCrab's cache folder on this machine (<see cref="HermitCrabCache"/>).</param>
    /// <param name="downloader">Over HTTPS: <see cref="HttpIndexDownloader.Shared"/>, except in tests.</param>
    /// <param name="clock">For "once a day".</param>
    /// <param name="trustedKeys">The keys a file must be signed with: <see cref="LibraryKeys.Trusted"/>, except in tests.</param>
    /// <param name="builtIn">The library HermitCrab was built with.</param>
    /// <param name="address">Where it's published: <see cref="Address"/>, except in tests. HTTPS only.</param>
    public LibraryUpdates(string cacheFolder, IIndexDownloader downloader, TimeProvider clock, IReadOnlyList<string> trustedKeys, LibraryBaseline builtIn,
        Uri? address = null)
    {
        _folder = cacheFolder;
        _downloader = downloader;
        _clock = clock;
        _trustedKeys = trustedKeys;
        _builtIn = builtIn;
        _address = address ?? Address;
        if (_address.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Library updates download over HTTPS only.", nameof(address));
        }
    }

    public string CopyPath => Path.Combine(_folder, CopyName);

    public string StatePath => Path.Combine(_folder, StateName);

    /// <summary>The library to use instead of the built-in one, if any: the last good copy, verified again now, when
    /// updates are on and it's newer than the built-in library. Reads only; never downloads.</summary>
    public LibraryLoad Load(bool enabled)
    {
        if (!enabled || _trustedKeys.Count == 0)
        {
            return new(null);
        }

        byte[]? file;
        try
        {
            file = ReadCapped(CopyPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(null, $"The library update downloaded earlier couldn't be read, so HermitCrab uses the library it was built with: {e.Message}");
        }

        if (file is null)
        {
            return new(null);
        }

        var check = SignedLibrary.Accept(file, _trustedKeys, _builtIn, lastAccepted: null);
        return check switch
        {
            { Library: { } library } => new(library),
            { Refusal: LibraryRefusal.NotNewer } => new(null),   // a release caught up with it
            _ => new(null, $"The library update downloaded earlier was set aside, and HermitCrab uses the library it was built with: {check.Reason}."),
        };
    }

    /// <summary><see cref="CheckAsync"/> on the thread pool, so the caller never waits for it. It never throws.</summary>
    public Task<LibraryUpdate> CheckInBackground(bool enabled) => Task.Run(() => CheckAsync(enabled));

    /// <summary>Download the published library if a day has passed since the last check (or the copy here is
    /// damaged), and keep it if <see cref="SignedLibrary.Accept"/> passes it. A new copy is used from the next
    /// <see cref="Load"/>. It sends nothing the package-index downloads don't: a GET, HermitCrab's version in the
    /// User-Agent, and the ETag of the copy it has.</summary>
    public async Task<LibraryUpdate> CheckAsync(bool enabled, CancellationToken ct = default)
    {
        if (!enabled || _trustedKeys.Count == 0)
        {
            return new(LibraryUpdateOutcome.Off);
        }

        try
        {
            return await CheckCoreAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(LibraryUpdateOutcome.Failed, $"Couldn't check for a library update: {e.Message}");
        }
    }

    private async Task<LibraryUpdate> CheckCoreAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var state = ReadState();
        byte[]? had = null;
        try
        {
            had = ReadCapped(CopyPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Unreadable counts as damaged: download it again.
        }

        var copy = had is null ? null : SignedLibrary.Open(had, _trustedKeys).Library;
        var damaged = had is not null && copy is null;
        if (!damaged && state.Checked is { } last && last <= now && now - last < Interval)
        {
            return new(LibraryUpdateOutcome.NotDue);
        }

        // A copy that doesn't verify is never used, so it goes: kept, it would make every start check again, even when
        // the download is refused too (a key taken out of the list, say).
        if (damaged)
        {
            File.Delete(CopyPath);
            had = null;
        }

        // The ETag only stands for a copy that's here and whole; otherwise a 304 would leave nothing.
        byte[]? body = null;
        var fetch = await _downloader.GetAsync(_address, copy is null ? null : state.ETag, async (stream, token) =>
        {
            body = await ReadCappedAsync(stream, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        var (result, etag) = Judge(fetch, body, had, copy, state.ETag);
        WriteState(new LibraryUpdateState(now, etag));
        return result;
    }

    private (LibraryUpdate Result, string? ETag) Judge(IndexFetch fetch, byte[]? body, byte[]? had, VerifiedLibrary? copy, string? etag)
    {
        switch (fetch.Status)
        {
            case IndexFetchStatus.NotModified:
                return (new(LibraryUpdateOutcome.Unchanged), etag);
            case not IndexFetchStatus.Downloaded:
                return (new(LibraryUpdateOutcome.Failed, $"Couldn't check for a library update: {fetch.Problem}"), etag);
        }

        if (fetch.From is not { } from || from.Scheme != Uri.UriSchemeHttps)
        {
            return (Refused($"it was served from {fetch.From?.ToString() ?? "an address the download didn't report"}, not over HTTPS"), etag);
        }

        if (body is null)
        {
            return (Refused("the download was empty"), etag);
        }

        if (had is not null && copy is not null && body.AsSpan().SequenceEqual(had))
        {
            return (new(LibraryUpdateOutcome.Unchanged), fetch.ETag);
        }

        var opened = SignedLibrary.Open(body, _trustedKeys);
        var check = SignedLibrary.Admit(opened, _builtIn, copy?.Serial);
        if (check.Library is not { } library)
        {
            // No newer than the built-in library: a release has it already, which is how it should end.
            return check.Refusal == LibraryRefusal.NotNewer && opened.Library!.Serial <= _builtIn.Serial
                ? (new(LibraryUpdateOutcome.Unchanged), fetch.ETag)
                : (Refused(check.Reason!), etag);
        }

        WriteAtomically(CopyPath, body);
        return (new(LibraryUpdateOutcome.Saved, $"Downloaded library {library.Serial}, signed by key {library.KeyId}; HermitCrab uses it from the next time it starts."), fetch.ETag);
    }

    private static LibraryUpdate Refused(string reason) =>
        new(LibraryUpdateOutcome.Refused, $"A library update was refused, and nothing changed: {reason}.");

    private LibraryUpdateState ReadState()
    {
        try
        {
            return File.Exists(StatePath)
                ? JsonSerializer.Deserialize(File.ReadAllBytes(StatePath), LibraryUpdateStateJson.Default.LibraryUpdateState) ?? new()
                : new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    // A convenience only: unwritten, the next start checks again.
    private void WriteState(LibraryUpdateState state)
    {
        try
        {
            WriteAtomically(StatePath, JsonSerializer.SerializeToUtf8Bytes(state, LibraryUpdateStateJson.Default.LibraryUpdateState));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Replace <paramref name="path"/> with <paramref name="bytes"/> in one rename, so a reader sees the old
    /// file or the new one, never part of either.</summary>
    internal static void WriteAtomically(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    // At most one byte past the cap, which is enough for SignedLibrary to refuse it as too large.
    private static byte[]? ReadCapped(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ReadCappedAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static async Task<byte[]> ReadCappedAsync(Stream stream, CancellationToken ct)
    {
        using var kept = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while (kept.Length <= SignedLibrary.MaxSize && (read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, SignedLibrary.MaxSize + 1 - kept.Length)), ct).ConfigureAwait(false)) > 0)
        {
            kept.Write(chunk, 0, read);
        }

        return kept.ToArray();
    }
}

internal sealed record LibraryUpdateState(DateTimeOffset? Checked = null, string? ETag = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LibraryUpdateState))]
internal sealed partial class LibraryUpdateStateJson : JsonSerializerContext;
