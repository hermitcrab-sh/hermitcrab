using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

// formulae.brew.sh's formula.json and cask.json, and `brew info --json=v2`, which has the same entries. Only what a
// search shows is read; the rest of each entry (bottles, dependencies, artifacts) is skipped as it streams past.
internal sealed record BrewApiVersions(string? Stable);

internal sealed record BrewApiFormula(
    string? Name, string? FullName, IReadOnlyList<string>? Aliases, IReadOnlyList<string>? Oldnames, string? Desc,
    string? Homepage, BrewApiVersions? Versions, bool Deprecated, bool Disabled);

internal sealed record BrewApiCask(
    string? Token, string? FullToken, IReadOnlyList<string>? Name, IReadOnlyList<string>? OldTokens, string? Desc,
    string? Homepage, string? Version, bool Deprecated, bool Disabled);

internal sealed record BrewApiInfo(IReadOnlyList<BrewApiFormula>? Formulae, IReadOnlyList<BrewApiCask>? Casks);

/// <summary>One formula or cask, as HermitCrab's cache keeps it.</summary>
/// <param name="Name">The formula's name or the cask's token: what the Brewfile says.</param>
/// <param name="Title">A cask's own name ("Mozilla Firefox"); null for a formula.</param>
/// <param name="Description">What it is, in its index's words.</param>
/// <param name="Version">The newest version: a formula's stable one, a cask's.</param>
/// <param name="Homepage">Its homepage.</param>
/// <param name="Others">Other names a Brewfile may use: aliases, old names, the tap's full name.</param>
/// <param name="Deprecated">Homebrew has deprecated it.</param>
internal sealed record BrewIndexEntry(string Name, string? Title, string? Description, string? Version, string? Homepage, IReadOnlyList<string> Others, bool Deprecated);

/// <summary>The cache file: both indexes cut down to what a search needs (about 3 MB of the 50 the two weigh), with
/// when they were fetched and their ETags, so a refresh downloads only what changed.</summary>
internal sealed record BrewIndexFile(
    DateTimeOffset Fetched, string? FormulaETag, string? CaskETag, IReadOnlyList<BrewIndexEntry> Formulae, IReadOnlyList<BrewIndexEntry>? Casks);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(BrewApiFormula))]
[JsonSerializable(typeof(BrewApiCask))]
[JsonSerializable(typeof(BrewApiInfo))]
internal sealed partial class BrewApiJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BrewIndexFile))]
internal sealed partial class BrewIndexJsonContext : JsonSerializerContext;

/// <summary>
/// Searches Homebrew without running brew for each query: formulae.brew.sh's public JSON index of every formula and
/// cask (names, descriptions, versions, homepages), downloaded once and kept in <see cref="HermitCrabCache"/>. A cache
/// older than <see cref="MaxAge"/> is refreshed with its ETags, so an unchanged index costs a 304; when that fails
/// (offline) the old one is searched and the results say how old. With no cache at all, <c>brew search</c> and
/// <c>brew info --json=v2</c> answer instead, from Homebrew's own copy of the index. Casks only on a Mac.
/// </summary>
public sealed class BrewSearchSource(ITransport transport, TargetInfo target, IIndexDownloader downloader, TimeProvider clock) : IPackageSource
{
    public static readonly Uri FormulaUrl = new("https://formulae.brew.sh/api/formula.json");
    public static readonly Uri CaskUrl = new("https://formulae.brew.sh/api/cask.json");

    /// <summary>How old the cache may be before it's refreshed. Homebrew's own is refreshed every few minutes, but a
    /// day is fresh enough to find a package by: the version it shows may be a day behind.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    internal const string CacheName = "brew-index.json";

    /// <summary>Results per kind: enough to scroll through, few enough to read.</summary>
    internal const int Limit = 30;

    private static readonly TimeSpan BrewTimeout = TimeSpan.FromSeconds(30);

    private static readonly Dictionary<string, string> QuietEnvironment = new()
    {
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1", // a search must not update Homebrew itself
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_COLOR"] = "1",
    };

    private readonly Lock _gate = new();
    private Task<(BrewIndexFile? File, string? Message)>? _index;
    private Task<(IReadOnlySet<string>? Formulae, IReadOnlySet<string>? Casks)>? _installed;

    public string Name => "Homebrew";

    /// <summary>Long enough for the first download, which waits on two files of 5 and 3 MB.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(90);

    private bool WithCasks => target.Os == TargetOs.MacOS;

    public string CachePath => BackendResults.Combine(HermitCrabCache.Directory(target), CacheName, target);

    public Task WarmAsync(CancellationToken ct = default) => Task.WhenAll(Index(), Installed()).WaitAsync(ct);

    public async Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
    {
        // Shared work isn't tied to one query: a newer query cancels only its own wait.
        var (file, message) = await Index().WaitAsync(ct).ConfigureAwait(false);
        var (formulae, casks) = await Installed().WaitAsync(ct).ConfigureAwait(false);

        IReadOnlyList<PackageHit> hits;
        if (file is not null)
        {
            hits = Find(file, query);
        }
        else
        {
            var (found, problem) = await SearchWithBrewAsync(query, ct).ConfigureAwait(false);
            if (found is null)
            {
                return problem!.Value.Missing
                    ? SourceResult.Unavailable(Name, problem.Value.Message)
                    : SourceResult.Failed(Name, $"{message} {problem.Value.Message}");
            }

            hits = found;
        }

        return new SourceResult(Name, SearchOutcome.Answered, [.. hits.Select(hit => hit with
        {
            Installed = (hit.Ref.Kind == PackageSourceKind.BrewCask ? casks : formulae) is { } installed
                ? new[] { hit.Id }.Concat(hit.OtherIds).Any(installed.Contains)
                : null,
        })], message);
    }

    /// <summary>The cache's best matches, formulae and casks ranked together, so the cask a query names comes before a
    /// formula that only mentions it: up to <see cref="Limit"/> of each.</summary>
    internal static IReadOnlyList<PackageHit> Find(BrewIndexFile file, string query) =>
        [.. SearchText.Ranked(file.Formulae, query, e => (e.Name, e.Others, e.Description)).Take(Limit)
            .Select(x => (Hit: Hit(x.Entry, PackageSourceKind.BrewFormula), x.Name, x.Rank))
            .Concat(SearchText.Ranked(file.Casks ?? [], query, e => (e.Name, e.Title is null ? e.Others : e.Others.Append(e.Title), e.Description)).Take(Limit)
                .Select(x => (Hit: Hit(x.Entry, PackageSourceKind.BrewCask), x.Name, x.Rank)))
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Hit)];

    private static PackageHit Hit(BrewIndexEntry entry, PackageSourceKind kind) => new(new PackageRef(kind, entry.Name), entry.Title ?? entry.Name)
    {
        Description = entry.Description,
        Version = entry.Version,
        Homepage = entry.Homepage,
        Deprecated = entry.Deprecated,
        OtherIds = entry.Others,
    };

    private Task<(BrewIndexFile?, string?)> Index()
    {
        lock (_gate)
        {
            return _index ??= LoadIndexAsync(CancellationToken.None);
        }
    }

    private Task<(IReadOnlySet<string>?, IReadOnlySet<string>?)> Installed()
    {
        lock (_gate)
        {
            return _installed ??= ListInstalledAsync(CancellationToken.None);
        }
    }

    /// <summary>The cache, refreshed when it's older than <see cref="MaxAge"/>; the old one when the refresh fails,
    /// with a message saying how old; null with why when there's neither.</summary>
    internal async Task<(BrewIndexFile? File, string? Message)> LoadIndexAsync(CancellationToken ct)
    {
        var cached = await ReadCacheAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (cached is not null && now - cached.Fetched < MaxAge && (cached.Casks is not null || !WithCasks))
        {
            return (cached, null);
        }

        var (formulae, formulaETag, formulaProblem) = await FetchAsync(FormulaUrl, cached?.FormulaETag, cached?.Formulae, ReadFormulaeAsync, ct).ConfigureAwait(false);
        var (casks, caskETag, caskProblem) = WithCasks
            ? await FetchAsync(CaskUrl, cached?.CaskETag, cached?.Casks, ReadCasksAsync, ct).ConfigureAwait(false)
            : ([], null, null);
        var problem = formulaProblem ?? caskProblem;

        if (problem is null)
        {
            var fresh = new BrewIndexFile(now, formulaETag, caskETag, formulae!, WithCasks ? casks : null);
            try
            {
                await transport.WriteFileAsync(CachePath, JsonSerializer.Serialize(fresh, BrewIndexJsonContext.Default.BrewIndexFile), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (fresh, $"Couldn't save Homebrew's index in {HermitCrabCache.Directory(target)}, so it's downloaded again next time.");
            }

            return (fresh, null);
        }

        // Not saved, so the next search box tries again. What there is gets searched meanwhile: an old cache, or one half.
        if (formulae is not null)
        {
            var partial = new BrewIndexFile(cached?.Fetched ?? now, null, null, formulae, WithCasks ? casks ?? [] : null);
            return (partial, cached is not null
                ? $"Homebrew's index from {cached.Fetched.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}: couldn't refresh it ({problem})."
                : $"Only Homebrew's formulae downloaded; its casks didn't ({problem}).");
        }

        return (null, $"Couldn't download Homebrew's index ({problem}).");
    }

    // The entries downloaded, or the cached ones when the server says they're current; null with why when neither.
    private async Task<(IReadOnlyList<BrewIndexEntry>? Entries, string? ETag, string? Problem)> FetchAsync(
        Uri url, string? etag, IReadOnlyList<BrewIndexEntry>? cached, Func<Stream, CancellationToken, Task<List<BrewIndexEntry>>> read, CancellationToken ct)
    {
        List<BrewIndexEntry>? entries = null;
        IndexFetch fetch;
        try
        {
            fetch = await downloader.GetAsync(url, cached is null ? null : etag, async (body, token) => entries = await read(body, token).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
        catch (JsonException e)
        {
            return (cached, null, $"{url.Host} sent something other than its JSON index: {SearchText.Clean(e.Message)}");
        }

        return fetch.Status switch
        {
            IndexFetchStatus.Downloaded when entries is not null => (entries, fetch.ETag, null),
            IndexFetchStatus.NotModified when cached is not null => (cached, fetch.ETag ?? etag, null),
            _ => (cached, null, fetch.Problem ?? $"{url.Host} sent nothing"),
        };
    }

    internal static async Task<List<BrewIndexEntry>> ReadFormulaeAsync(Stream body, CancellationToken ct)
    {
        var entries = new List<BrewIndexEntry>();
        await foreach (var formula in JsonSerializer.DeserializeAsyncEnumerable(body, BrewApiJsonContext.Default.BrewApiFormula, ct).ConfigureAwait(false))
        {
            if (formula is not null && Entry(formula) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    internal static async Task<List<BrewIndexEntry>> ReadCasksAsync(Stream body, CancellationToken ct)
    {
        var entries = new List<BrewIndexEntry>();
        await foreach (var cask in JsonSerializer.DeserializeAsyncEnumerable(body, BrewApiJsonContext.Default.BrewApiCask, ct).ConfigureAwait(false))
        {
            if (cask is not null && Entry(cask) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    // A disabled package can't be installed any more, so it isn't offered. Everything shown is scrubbed: the index is
    // the internet's text, headed for a terminal.
    internal static BrewIndexEntry? Entry(BrewApiFormula formula)
    {
        if (formula.Disabled || SearchText.Clean(formula.Name) is not { } name)
        {
            return null;
        }

        return new BrewIndexEntry(name, null, SearchText.Clean(formula.Desc), SearchText.Clean(formula.Versions?.Stable), SearchText.Clean(formula.Homepage),
            Others(name, [formula.FullName, .. formula.Aliases ?? [], .. formula.Oldnames ?? []]), formula.Deprecated);
    }

    internal static BrewIndexEntry? Entry(BrewApiCask cask)
    {
        if (cask.Disabled || SearchText.Clean(cask.Token) is not { } token)
        {
            return null;
        }

        var title = cask.Name?.Select(SearchText.Clean).FirstOrDefault(n => n is not null);
        return new BrewIndexEntry(token, title, SearchText.Clean(cask.Desc) ?? title, SearchText.Clean(cask.Version), SearchText.Clean(cask.Homepage),
            Others(token, [cask.FullToken, .. cask.OldTokens ?? []]), cask.Deprecated);
    }

    private static IReadOnlyList<string> Others(string name, IEnumerable<string?> names) =>
        [.. names.Select(SearchText.Clean).OfType<string>().Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];

    private async Task<BrewIndexFile?> ReadCacheAsync(CancellationToken ct)
    {
        try
        {
            return await transport.ReadFileAsync(CachePath, ct).ConfigureAwait(false) is { } json
                ? JsonSerializer.Deserialize(json, BrewIndexJsonContext.Default.BrewIndexFile)
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;   // downloaded again, and the cache rewritten
        }
    }

    /// <summary>No cache to search: <c>brew search</c> for the names, then <c>brew info --json=v2</c> for what they
    /// are. Both read Homebrew's own copy of the index, so this works offline once brew has fetched it.</summary>
    private async Task<(IReadOnlyList<PackageHit>? Hits, (bool Missing, string Message)? Problem)> SearchWithBrewAsync(string query, CancellationToken ct)
    {
        if (CommandQuery(query) is not { } text)
        {
            return ([], null);
        }

        PackageSourceKind[] kinds = WithCasks ? [PackageSourceKind.BrewFormula, PackageSourceKind.BrewCask] : [PackageSourceKind.BrewFormula];
        var hits = new List<PackageHit>();
        foreach (var kind in kinds)
        {
            var flag = kind == PackageSourceKind.BrewCask ? "--cask" : "--formula";
            var search = await BrewAsync(["search", flag, text], ct).ConfigureAwait(false);
            if (search.Failure == CliFailure.NotStarted)
            {
                return (null, (true, "Homebrew isn't installed here, and its index couldn't be downloaded."));
            }

            if (!search.Ok && !NothingFound(search))
            {
                return (null, (false, $"brew search didn't answer either: {BackendResults.Why(search, "brew")}"));
            }

            var names = BrewSearchOutput.Parse(search.Stdout);
            var best = SearchText.Best(names, query, n => (n, [], null), Limit);
            if (best.Count == 0)
            {
                continue;
            }

            var info = await BrewAsync(["info", "--json=v2", flag, .. best], ct).ConfigureAwait(false);
            var entries = info.Ok ? BrewSearchOutput.ParseInfo(info.Stdout, kind) : null;
            hits.AddRange(best.Select(name => entries?.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } entry
                ? Hit(entry, kind)
                : new PackageHit(new PackageRef(kind, name), name)));
        }

        return (hits, null);
    }

    // "Error: No formulae or casks found for "x"." and exit 1 is an answer: none.
    private static bool NothingFound(CliResult search) =>
        search.Failure == CliFailure.ExitCode && search.Stderr.Contains("No formulae or casks found", StringComparison.Ordinal);

    /// <summary>The query as an argument: one starting with <c>-</c> would read as an option.</summary>
    internal static string? CommandQuery(string query) => query.Trim().TrimStart('-').Trim() is { Length: >= PackageSearch.MinimumQuery } text ? text : null;

    private async Task<(IReadOnlySet<string>?, IReadOnlySet<string>?)> ListInstalledAsync(CancellationToken ct)
    {
        var formulae = BrewAsync(["list", "--formula", "--versions"], ct);
        var casks = WithCasks ? BrewAsync(["list", "--cask", "--versions"], ct) : null;
        return (Names(await formulae.ConfigureAwait(false)), casks is null ? null : Names(await casks.ConfigureAwait(false)));

        static IReadOnlySet<string>? Names(CliResult run) =>
            run.Ok ? BrewList.Parse(run.Stdout).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
    }

    private Task<CliResult> BrewAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(transport, ToolLocator.Brew, brew => new CommandRequest(brew, arguments)
        {
            Environment = QuietEnvironment,
            Timeout = BrewTimeout,
        }, ct);
}

/// <summary>What <c>brew search</c> and <c>brew info --json=v2</c> print. Recorded in tests/…/Fixtures/brew.</summary>
public static class BrewSearchOutput
{
    /// <summary>One name per line. Redirected, brew prints no headings; on a terminal it heads each kind with
    /// <c>==&gt; Formulae</c>. A name never has a space and a heading or a message always does, so those are skipped,
    /// as is the blank line between kinds.</summary>
    public static IReadOnlyList<string> Parse(string output) =>
        [.. output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.Contains(' '))
            .Select(ToolText.Printable)];

    internal static IReadOnlyList<BrewIndexEntry>? ParseInfo(string json, PackageSourceKind kind)
    {
        try
        {
            var info = JsonSerializer.Deserialize(json, BrewApiJsonContext.Default.BrewApiInfo);
            return kind == PackageSourceKind.BrewCask
                ? [.. (info?.Casks ?? []).Select(BrewSearchSource.Entry).OfType<BrewIndexEntry>()]
                : [.. (info?.Formulae ?? []).Select(BrewSearchSource.Entry).OfType<BrewIndexEntry>()];
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
