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
/// The cache holds <see cref="CopyName"/>, the whole signed file; <see cref="StateName"/>, when it last checked, the
/// server's ETag with the SHA-256 of the copy it stands for, and the highest serial accepted with the key that signed
/// it; and <see cref="LockName"/>, held while a check runs, so two HermitCrabs never check at once.
/// </summary>
public sealed class LibraryUpdates
{
    /// <summary>The rolling GitHub release the library is published to (docs/releasing.md#library-updates).</summary>
    public static readonly Uri Address = new("https://github.com/hermitcrab-sh/hermitcrab/releases/download/library/hermitcrab-library.signed");

    public const string CopyName = "library.signed";

    public const string StateName = "library-updates.json";

    public const string LockName = "library-updates.lock";

    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>The longest a whole check may take, body included: the HTTP client's own timeout stops at the headers.</summary>
    public static readonly TimeSpan DefaultDeadline = TimeSpan.FromSeconds(60);

    /// <summary>How often <see cref="CheckForAsync"/> may check again for the same missing recipe.</summary>
    public static readonly TimeSpan AskInterval = TimeSpan.FromHours(1);

    /// <summary>The most missing recipes the state remembers asking about; the oldest go first.</summary>
    internal const int MaxAsked = 32;

    /// <summary>The largest state file read; a bigger one counts as no state.</summary>
    internal const int MaxStateSize = 8 * 1024;

    private readonly string _folder;
    private readonly IIndexDownloader _downloader;
    private readonly TimeProvider _clock;
    private readonly IReadOnlyList<string> _trustedKeys;
    private readonly HashSet<string> _trustedKeyIds;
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
        _trustedKeyIds = [.. trustedKeys.Select(SignedLibrary.KeyId).OfType<string>()];
        _builtIn = builtIn;
        _address = address ?? Address;
        if (_address.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Library updates download over HTTPS only.", nameof(address));
        }
    }

    /// <summary>Whether this HermitCrab trusts any key, and so can take a library update at all.</summary>
    public bool CanUpdate => _trustedKeys.Count > 0;

    public string CopyPath => Path.Combine(_folder, CopyName);

    public string StatePath => Path.Combine(_folder, StateName);

    public string LockPath => Path.Combine(_folder, LockName);

    /// <summary>The longest a check may take, body included: <see cref="DefaultDeadline"/>, shorter in tests.</summary>
    internal TimeSpan Deadline { get; init; } = DefaultDeadline;

    /// <summary>The library to use instead of the built-in one, if any: the last good copy, verified again now, when
    /// updates are on and it's newer than the built-in library and no older than the highest accepted before. Reads
    /// only; never downloads.</summary>
    public LibraryLoad Load(bool enabled)
    {
        if (!enabled || _trustedKeys.Count == 0)
        {
            return new(null);
        }

        var (file, problem) = ReadCopy();
        if (problem is not null)
        {
            return new(null, SetAside(problem));
        }

        if (file is null)
        {
            return new(null);
        }

        var check = SignedLibrary.Accept(file, _trustedKeys, _builtIn, lastAccepted: null);
        if (check.Library is { } library && TrustedHighest(ReadState()) is { } highest && library.Serial < highest)
        {
            return new(null, SetAside($"it's library {library.Serial}, older than library {highest}, which HermitCrab accepted before"));
        }

        return check switch
        {
            { Library: { } accepted } => new(accepted),
            { Refusal: LibraryRefusal.NotNewer } => new(null),   // a release caught up with it
            _ => new(null, SetAside(check.Reason!)),
        };
    }

    private static string SetAside(string reason) =>
        $"The library update downloaded earlier was set aside, and HermitCrab uses the library it was built with: {reason}.";

    /// <summary><see cref="CheckAsync"/> on the thread pool, so the caller never waits for it. It never throws, and its
    /// task never faults: anything unforeseen comes back as <see cref="LibraryUpdateOutcome.Failed"/>.</summary>
    public Task<LibraryUpdate> CheckInBackground(bool enabled) => Task.Run(async () =>
    {
        try
        {
            return await CheckAsync(enabled).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            return new LibraryUpdate(LibraryUpdateOutcome.Failed, $"Couldn't check for a library update: {e.GetType().Name}: {e.Message}");
        }
    });

    /// <summary>Download the published library if a day has passed since the last check (or the copy here is
    /// damaged), and keep it if <see cref="SignedLibrary.Accept"/> passes it. A new copy is used from the next
    /// <see cref="Load"/>. It sends nothing the package-index downloads don't: a GET, HermitCrab's version in the
    /// User-Agent, and the ETag of the copy it has. It gives up after <see cref="Deadline"/>; only
    /// <paramref name="ct"/> being cancelled throws.</summary>
    public Task<LibraryUpdate> CheckAsync(bool enabled, CancellationToken ct = default) => CheckWithAsync(enabled, asking: null, Deadline, ct);

    /// <summary><see cref="CheckAsync"/> now, a day since the last check or not, because the spec names recipes the
    /// library in use hasn't got (<paramref name="missing"/>): but no sooner than <see cref="AskInterval"/> after the last
    /// time any of them was asked about, so a recipe no library has doesn't make every run download. It gives up after
    /// <paramref name="deadline"/>.</summary>
    public Task<LibraryUpdate> CheckForAsync(bool enabled, IReadOnlyCollection<LibraryRef> missing, TimeSpan deadline, CancellationToken ct = default) =>
        CheckWithAsync(enabled, [.. missing.Select(m => m.ToString())], deadline, ct);

    private async Task<LibraryUpdate> CheckWithAsync(bool enabled, IReadOnlyCollection<string>? asking, TimeSpan limit, CancellationToken ct)
    {
        if (!enabled || _trustedKeys.Count == 0)
        {
            return new(LibraryUpdateOutcome.Off);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(limit);
        try
        {
            return await CheckLockedAsync(asking, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failed($"it didn't finish within {limit.TotalSeconds:0.#} seconds");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException)
        {
            return Failed(e.Message);
        }
    }

    private static LibraryUpdate Failed(string why) => new(LibraryUpdateOutcome.Failed, $"Couldn't check for a library update: {why}");

    // One check at a time on the machine: another HermitCrab holding the lock is checking already.
    private async Task<LibraryUpdate> CheckLockedAsync(IReadOnlyCollection<string>? asking, CancellationToken ct)
    {
        Directory.CreateDirectory(_folder);
        FileStream held;
        try
        {
            held = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return new(LibraryUpdateOutcome.NotDue);
        }

        await using (held.ConfigureAwait(false))
        {
            return await CheckCoreAsync(asking, ct).ConfigureAwait(false);
        }
    }

    private async Task<LibraryUpdate> CheckCoreAsync(IReadOnlyCollection<string>? asking, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var state = ReadState();
        var (had, problem) = ReadCopy();
        var copy = had is null ? null : SignedLibrary.Open(had, _trustedKeys).Library;
        var damaged = problem is not null || (had is not null && copy is null);
        var due = asking is null
            ? !(state.Checked is { } last && last <= now && now - last < Interval)
            : asking.Any(recipe => !(state.Asked?.GetValueOrDefault(recipe) is { } at && at <= now && now - at < AskInterval));
        if (!damaged && !due)
        {
            return new(LibraryUpdateOutcome.NotDue);
        }

        // Written before the download, so one that hangs till the deadline isn't tried again within the hour.
        if (asking is not null)
        {
            state = state with { Asked = Asked(state.Asked, asking, now) };
            WriteState(state);
        }

        // A copy that doesn't verify is never used, so it goes: kept, it would make every start check again, even when
        // the download is refused too (a key taken out of the list, say).
        if (damaged)
        {
            try
            {
                File.Delete(CopyPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Still never used; the next check tries again.
            }

            had = null;
        }

        // The ETag stands only for the copy it was saved with; with any other copy, or none, a 304 would mislead.
        var sentETag = copy is not null && state.ETag is not null && state.ETagFor == Sha256(had!) ? state.ETag : null;
        byte[]? body = null;
        var tooLarge = false;
        var fetch = await _downloader.GetAsync(_address, sentETag, async (stream, token) =>
        {
            body = (await WingetIndex.ReadAtMostAsync(stream, SignedLibrary.MaxSize, token).ConfigureAwait(false))?.ToArray();
            tooLarge = body is null;
        }, ct).ConfigureAwait(false);

        var (result, next) = Judge(fetch, sentETag, body, tooLarge, had, copy, state with { Checked = now });
        WriteState(next);
        return result;
    }

    private (LibraryUpdate Result, LibraryUpdateState Next) Judge(IndexFetch fetch, string? sentETag, byte[]? body, bool tooLarge, byte[]? had,
        VerifiedLibrary? copy, LibraryUpdateState state)
    {
        switch (fetch.Status)
        {
            case IndexFetchStatus.NotModified when sentETag is null:
                return (Failed($"{_address.Host} said nothing had changed, though HermitCrab didn't say what it had"), state);
            case IndexFetchStatus.NotModified:
                return (new(LibraryUpdateOutcome.Unchanged), state);
            case not IndexFetchStatus.Downloaded:
                return (Failed(fetch.Problem ?? "the download failed"), state);
        }

        if (fetch.From is not { } from || from.Scheme != Uri.UriSchemeHttps)
        {
            return (Refused($"it was served from {fetch.From?.ToString() ?? "an address the download didn't report"}, not over HTTPS"), state);
        }

        if (tooLarge)
        {
            return (Refused(SignedLibrary.TooLargeReason), state);
        }

        if (body is null)
        {
            return (Refused("the download was empty"), state);
        }

        if (had is not null && copy is not null && body.AsSpan().SequenceEqual(had))
        {
            return (new(LibraryUpdateOutcome.Unchanged), state with { ETag = fetch.ETag, ETagFor = Sha256(had) });
        }

        // The very file accepted before, with the copy lost since, comes back; anything else must be higher than it.
        var opened = SignedLibrary.Open(body, _trustedKeys);
        var restoring = opened.Library is { } served && served.Serial == TrustedHighest(state) && state.HighestSha == Sha256(body);
        var floor = restoring ? copy?.Serial : new[] { copy?.Serial, TrustedHighest(state) }.Max();
        var check = SignedLibrary.Admit(opened, _builtIn, floor);
        if (check.Library is not { } library)
        {
            // No newer than the built-in library: a release has it already, which is how it should end. The ETag is
            // kept only beside a copy it can stand with.
            return check.Refusal == LibraryRefusal.NotNewer && opened.Library!.Serial <= _builtIn.Serial
                ? (new(LibraryUpdateOutcome.Unchanged), had is null ? state with { ETag = null, ETagFor = null } : state with { ETag = fetch.ETag, ETagFor = Sha256(had) })
                : (Refused(check.Reason!), state);
        }

        WriteAtomically(CopyPath, body);
        return (new(LibraryUpdateOutcome.Saved, $"Downloaded library {library.Serial}, signed by key {library.KeyId}; HermitCrab uses it from the next time it starts."),
            state with { ETag = fetch.ETag, ETagFor = Sha256(body), Highest = library.Serial, HighestKey = library.KeyId, HighestSha = Sha256(body) });
    }

    // Only asks still within the hour count, and only the latest MaxAsked of them are kept, so the state stays small.
    private static Dictionary<string, DateTimeOffset> Asked(Dictionary<string, DateTimeOffset>? before, IReadOnlyCollection<string> asking, DateTimeOffset now) =>
        (before ?? [])
            .Where(a => a.Value <= now && now - a.Value < AskInterval && !asking.Contains(a.Key))
            .Concat(asking.Distinct().Select(recipe => KeyValuePair.Create(recipe, now)))
            .OrderByDescending(a => a.Value)
            .Take(MaxAsked)
            .ToDictionary(StringComparer.Ordinal);

    private static LibraryUpdate Refused(string reason) =>
        new(LibraryUpdateOutcome.Refused, $"A library update was refused, and nothing changed: {reason}.");

    /// <summary>The highest serial accepted here, while the key that signed it is still trusted. A key taken out of the
    /// list (after a leak) takes its serial with it, so an enormous one it signed can't hold good libraries off.</summary>
    private long? TrustedHighest(LibraryUpdateState state) =>
        state is { Highest: { } highest, HighestKey: { } key } && _trustedKeyIds.Contains(key) ? highest : null;

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    private LibraryUpdateState ReadState()
    {
        try
        {
            using var stream = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxStateSize)
            {
                return new();
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return JsonSerializer.Deserialize(bytes, LibraryUpdateStateJson.Default.LibraryUpdateState) ?? new();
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

    /// <summary>The copy's bytes; neither when there's none; or why there are none to check though there's a file:
    /// unreadable, or larger than <see cref="SignedLibrary.MaxSize"/>.</summary>
    private (byte[]? Bytes, string? Problem) ReadCopy()
    {
        try
        {
            using var stream = new FileStream(CopyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var kept = WingetIndex.ReadAtMostAsync(stream, SignedLibrary.MaxSize, CancellationToken.None).GetAwaiter().GetResult();
            return kept is null ? (null, SignedLibrary.TooLargeReason) : (kept.ToArray(), null);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"it couldn't be read ({e.Message})");
        }
    }
}

/// <param name="Checked">When the last check ran.</param>
/// <param name="ETag">The server's ETag for <see cref="ETagFor"/>.</param>
/// <param name="ETagFor">The SHA-256 of the copy the ETag was saved with; sent only beside that copy.</param>
/// <param name="Highest">The highest serial accepted here, and <see cref="HighestKey"/> the id of the key that signed it.</param>
/// <param name="HighestKey">See <see cref="Highest"/>.</param>
/// <param name="HighestSha">The SHA-256 of the file that brought <see cref="Highest"/>, so that same file, and only it,
/// can come back after the copy is lost.</param>
/// <param name="Asked">When <see cref="LibraryUpdates.CheckForAsync"/> last checked for each missing recipe (<c>id@version</c>).</param>
internal sealed record LibraryUpdateState(DateTimeOffset? Checked = null, string? ETag = null, string? ETagFor = null, long? Highest = null,
    string? HighestKey = null, string? HighestSha = null, Dictionary<string, DateTimeOffset>? Asked = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LibraryUpdateState))]
internal sealed partial class LibraryUpdateStateJson : JsonSerializerContext;
