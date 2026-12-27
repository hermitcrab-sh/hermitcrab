using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Search;

/// <summary>What pairing reads of one WinGet package's manifest, for its newest version.</summary>
/// <param name="Id">Its identifier, as the index has it.</param>
/// <param name="Hash">The index's hash it was found by (<see cref="WingetIndexEntry.Hash"/>): a newer index means a newer
/// manifest.</param>
/// <param name="Version">The version the manifest is for.</param>
/// <param name="Name">Its name, for display.</param>
/// <param name="Publisher">Its publisher, for display: <c>Mozilla</c>.</param>
/// <param name="PublisherUrl">The publisher's site.</param>
/// <param name="Homepage">The package's own page (WinGet's <c>PackageUrl</c>).</param>
/// <param name="ReleaseNotesUrl">Where its release notes are.</param>
/// <param name="InstallerUrls">Where its installers download from.</param>
/// <param name="Msix">One of its installers is an MSIX (or APPX) package, which installs only while someone is signed in
/// at the desktop: it's never offered, even when it has another installer too. Which installer winget picks is up to
/// winget, not the manifest. Measured on 27 Dec 2026 (winget 1.30.320, Windows Server 2025, over SSH with nobody signed
/// in): of six packages with both kinds, winget picked the MSIX one for Bitwarden.Bitwarden (despite its nullsoft
/// installer), AgileBits.1Password and Unity.UnityHub. In <c>winget configure</c>, Bitwarden then failed with 0x80073D19
/// ("a user was logged off"). It picked the exe for SlackTechnologies.Slack, which installed, and the exe for
/// Notion.Notion and Anthropic.Claude. A failed unit doesn't stop the units after it, but the run exits 0x8A15C005.</param>
internal sealed record WingetManifest(
    string Id, string Hash, string Version, string? Name, string? Publisher, string? PublisherUrl, string? Homepage, string? ReleaseNotesUrl,
    IReadOnlyList<string> InstallerUrls, bool Msix);

/// <summary>The manifests cache file: the newest <see cref="WingetManifests.CacheLimit"/> fetched.</summary>
internal sealed record WingetManifestFile(int Format, IReadOnlyList<WingetManifest> Manifests);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WingetManifestFile))]
internal sealed partial class WingetManifestJsonContext : JsonSerializerContext;

/// <summary>
/// One WinGet package's manifest, from the same CDN the winget client reads (nothing but the package's id is in what's
/// asked for): first its <c>versionData.mszyml</c>, at a path named by the index's hash of it, which lists each version
/// and where its manifest is with that manifest's hash; then the newest version's merged manifest. Each file must hash
/// to what the one before it says, so a manifest is exactly the one the index (fetched over HTTPS) names. Fetched only
/// for a package pairing is about to offer or compare, at most <see cref="Concurrent"/> at once, and kept, by id and
/// hash, in memory and in <see cref="HermitCrabCache"/>. Anything unreadable is null: no pair, never an error.
/// </summary>
internal sealed partial class WingetManifests(ITransport transport, TargetInfo target, IIndexDownloader downloader)
{
    internal const string Cdn = "https://cdn.winget.microsoft.com/cache/";
    internal const string CacheName = "winget-manifests.json";
    internal const int CacheFormat = 1;
    internal const int CacheLimit = 1000;

    /// <summary>Downloads at once, across every package being paired.</summary>
    internal const int Concurrent = 4;

    // A versionData file is a few hundred bytes to 250 KB unpacked (Microsoft.SafetyScanner's, with every daily version);
    // a merged manifest with every locale, tens of KB.
    private const int MaxVersionData = 1024 * 1024;
    private const int MaxVersionDataUnpacked = 8 * 1024 * 1024;
    private const int MaxManifest = 2 * 1024 * 1024;

    private readonly SemaphoreSlim _downloads = new(Concurrent);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, WingetManifest?> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WingetManifest> _fetched = [];
    private readonly Dictionary<string, Task<WingetManifest?>> _fetching = new(StringComparer.OrdinalIgnoreCase);
    private Task<WingetManifestFile?>? _cache;
    private bool _unsaved;

    public string CachePath => BackendResults.Combine(HermitCrabCache.Directory(target), CacheName, target);

    /// <summary>The manifest for <paramref name="entry"/>'s newest version; null when it can't be had or read.</summary>
    public async Task<WingetManifest?> GetAsync(WingetIndexEntry entry, CancellationToken ct)
    {
        if (entry.Hash is not { } hash)
        {
            return null;
        }

        var key = $"{entry.Id}/{hash}";
        await LoadCacheAsync(ct).ConfigureAwait(false);
        while (true)
        {
            Task<WingetManifest?> fetching;
            lock (_gate)
            {
                if (_known.TryGetValue(key, out var known))
                {
                    return known;
                }

                // Two packages in one list often share a candidate: it's downloaded once.
                if (!_fetching.TryGetValue(key, out fetching!))
                {
                    // Its own finally removes it when it ends, which may be before it returns.
                    fetching = FetchOnceAsync(entry, hash, key, ct);
                    if (!fetching.IsCompleted)
                    {
                        _fetching[key] = fetching;
                    }
                }
            }

            try
            {
                return await fetching.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Whoever started it stopped waiting, so it stopped too; this one is still wanted.
            }
        }
    }

    private async Task<WingetManifest?> FetchOnceAsync(WingetIndexEntry entry, string hash, string key, CancellationToken ct)
    {
        try
        {
            await _downloads.WaitAsync(ct).ConfigureAwait(false);
            (WingetManifest? Manifest, bool Settled) fetched;
            try
            {
                fetched = await FetchAsync(entry, hash, ct).ConfigureAwait(false);
            }
            finally
            {
                _downloads.Release();
            }

            // What didn't download is asked for again next time; what downloaded and didn't read isn't.
            if (fetched.Settled)
            {
                lock (_gate)
                {
                    _known[key] = fetched.Manifest;
                    if (fetched.Manifest is { } manifest)
                    {
                        _fetched.Add(manifest);
                        _unsaved = true;
                    }
                }
            }

            return fetched.Manifest;
        }
        finally
        {
            lock (_gate)
            {
                _fetching.Remove(key);
            }
        }
    }

    /// <summary>Writes what was fetched since the last save into the cache, keeping the newest
    /// <see cref="CacheLimit"/>.</summary>
    public async Task SaveAsync(CancellationToken ct)
    {
        WingetManifestFile file;
        lock (_gate)
        {
            if (!_unsaved)
            {
                return;
            }

            file = new WingetManifestFile(CacheFormat, [.. _fetched.TakeLast(CacheLimit)]);
            _unsaved = false;
        }

        try
        {
            await transport.WriteFileAsync(CachePath, JsonSerializer.Serialize(file, WingetManifestJsonContext.Default.WingetManifestFile), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Fetched again next time.
        }
    }

    private async Task LoadCacheAsync(CancellationToken ct)
    {
        Task<WingetManifestFile?> loading;
        lock (_gate)
        {
            loading = _cache ??= ReadCacheAsync();
        }

        if (await loading.WaitAsync(ct).ConfigureAwait(false) is not { } file)
        {
            return;
        }

        lock (_gate)
        {
            if (_fetched.Count == 0 && _known.Count == 0)
            {
                foreach (var manifest in file.Manifests)
                {
                    _known[$"{manifest.Id}/{manifest.Hash}"] = manifest;
                    _fetched.Add(manifest);
                }
            }
        }
    }

    private async Task<WingetManifestFile?> ReadCacheAsync()
    {
        try
        {
            return await transport.ReadFileAsync(CachePath, CancellationToken.None).ConfigureAwait(false) is { } json
                && JsonSerializer.Deserialize(json, WingetManifestJsonContext.Default.WingetManifestFile) is { Format: CacheFormat, Manifests: not null } file
                ? file with { Manifests = [.. file.Manifests.Select(Checked).OfType<WingetManifest>()] }
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A cached manifest held to what a downloaded one is, since the file could have been edited since.</summary>
    private static WingetManifest? Checked(WingetManifest? manifest) =>
        manifest is { Id: { } id, Hash: { } hash, Version: { } version } && new PackageRef(PackageSourceKind.Winget, id).IsWritable
            && Hex64().IsMatch(hash) && SearchText.Clean(version) is { } cleanVersion
            ? manifest with
            {
                Version = cleanVersion,
                Name = SearchText.Clean(manifest.Name),
                Publisher = SearchText.Clean(manifest.Publisher),
                PublisherUrl = WebUrl(manifest.PublisherUrl),
                Homepage = WebUrl(manifest.Homepage),
                ReleaseNotesUrl = WebUrl(manifest.ReleaseNotesUrl),
                InstallerUrls = [.. (manifest.InstallerUrls ?? []).Select(WebUrl).OfType<string>()],
            }
            : null;

    internal static Uri VersionDataUrl(string id, string hash) => new($"{Cdn}packages/{id}/{hash[..8]}/versionData.mszyml");

    // Settled: the CDN answered, so asking again wouldn't change the answer until the index does.
    private async Task<(WingetManifest?, bool Settled)> FetchAsync(WingetIndexEntry entry, string hash, CancellationToken ct)
    {
        var versionData = await DownloadAsync(VersionDataUrl(entry.Id, hash), MaxVersionData, ct).ConfigureAwait(false);
        if (versionData is null)
        {
            return (null, false);
        }

        if (!Sha256(versionData).Equals(hash, StringComparison.Ordinal)
            || Mszip.Decode(versionData, MaxVersionDataUnpacked) is not { } versions
            || ManifestPath(Encoding.UTF8.GetString(versions), entry.Version) is not { } where)
        {
            return (null, true);
        }

        var manifest = await DownloadAsync(new Uri(Cdn + where.Path), MaxManifest, ct).ConfigureAwait(false);
        if (manifest is null)
        {
            return (null, false);
        }

        return (Sha256(manifest).Equals(where.Hash, StringComparison.Ordinal) ? ReadManifest(Encoding.UTF8.GetString(manifest), entry.Id, hash) : null, true);
    }

    private async Task<byte[]?> DownloadAsync(Uri url, int max, CancellationToken ct)
    {
        MemoryStream? body = null;
        var fetch = await downloader.GetAsync(url, null, async (stream, token) => body = await WingetIndex.ReadAtMostAsync(stream, max, token).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        return fetch.Status == IndexFetchStatus.Downloaded ? body?.ToArray() : null;
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Where <paramref name="version"/>'s manifest is, and its hash, from a <c>versionData</c> file (<c>vD</c>:
    /// a list of <c>v</c>, <c>rP</c>, <c>s256H</c>); the first version listed when that one isn't. Null when it doesn't
    /// read, or names a path that isn't a plain manifest path.</summary>
    internal static (string Path, string Hash)? ManifestPath(string yaml, string version)
    {
        if (Root(yaml) is not { } root || Child(root, "vD") is not YamlSequenceNode versions)
        {
            return null;
        }

        var listed = versions.Children.OfType<YamlMappingNode>().ToList();
        var chosen = listed.FirstOrDefault(v => Scalar(Child(v, "v")) == version) ?? listed.FirstOrDefault();
        return chosen is not null && Scalar(Child(chosen, "rP")) is { } path && Scalar(Child(chosen, "s256H"))?.ToLowerInvariant() is { } sha
            && RelativePath().IsMatch(path) && !path.Split('/').Any(s => s is "." or "..") && Hex64().IsMatch(sha)
            ? (path, sha)
            : null;
    }

    /// <summary>What pairing reads of a merged manifest; null when it doesn't read or is for another package.</summary>
    internal static WingetManifest? ReadManifest(string yaml, string id, string hash)
    {
        if (Root(yaml) is not { } root
            || !string.Equals(Scalar(Child(root, "PackageIdentifier")), id, StringComparison.OrdinalIgnoreCase)
            || SearchText.Clean(Scalar(Child(root, "PackageVersion"))) is not { } version)
        {
            return null;
        }

        var installers = Child(root, "Installers") is YamlSequenceNode list ? list.Children.OfType<YamlMappingNode>().ToList() : [];
        var defaultType = Scalar(Child(root, "InstallerType"));
        var msix = installers.Select(i => Scalar(Child(i, "InstallerType")) ?? defaultType).Append(defaultType)
            .Any(t => t is not null && (t.Equals("msix", StringComparison.OrdinalIgnoreCase) || t.Equals("appx", StringComparison.OrdinalIgnoreCase)));
        return new WingetManifest(
            id, hash, version, SearchText.Clean(Scalar(Child(root, "PackageName"))), SearchText.Clean(Scalar(Child(root, "Publisher"))),
            WebUrl(Scalar(Child(root, "PublisherUrl"))), WebUrl(Scalar(Child(root, "PackageUrl"))), WebUrl(Scalar(Child(root, "ReleaseNotesUrl"))),
            [.. installers.Select(i => WebUrl(Scalar(Child(i, "InstallerUrl")))).OfType<string>().Distinct(StringComparer.Ordinal)], msix);
    }

    /// <summary>An http or https address, cleaned; null for anything else.</summary>
    internal static string? WebUrl(string? text) =>
        SearchText.Clean(text) is { } url && !url.Contains(' ') && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? url : null;

    private static YamlMappingNode? Root(string yaml)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            return stream.Documents.Count > 0 ? stream.Documents[0].RootNode as YamlMappingNode : null;
        }
        catch (Exception e) when (e is YamlException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static YamlNode? Child(YamlMappingNode map, string key) => map.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;

    private static string? Scalar(YamlNode? node) => node is YamlScalarNode { Value: { Length: > 0 } v } ? v.Trim() : null;

    // manifests/m/Mozilla/Firefox/162.0.2/852d: nothing that leaves the CDN's cache folder or needs escaping.
    [GeneratedRegex(@"^manifests/[a-z0-9]/[A-Za-z0-9._+-]+(/[A-Za-z0-9._+-]+)+$")]
    private static partial Regex RelativePath();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Hex64();
}
