using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>What a check runs against.</summary>
/// <param name="Transport">The target, and the only way to touch it.</param>
/// <param name="Target">The target's description, already probed.</param>
/// <param name="SourceDirectory">The spec repo (chezmoi source) on the target: where <c>hermitcrab.yaml</c>,
/// the native files and the setting scripts live, and the working directory for check commands.</param>
/// <param name="Fleet">This machine's fleet state, for manual ticks.</param>
public sealed record CheckContext(ITransport Transport, TargetInfo Target, string SourceDirectory, FleetState Fleet)
{
    /// <summary>The tools turned off in Settings › Backends, by name (<c>chezmoi</c>, <c>brew</c>, <c>winget</c>).</summary>
    public IReadOnlySet<string> DisabledBackends { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>This machine's profile, from chezmoi's data; null when it has none (or the repo has no profiles).</summary>
    public string? Profile { get; init; }
}

/// <summary>
/// One tool that knows how to check a kind of item. A backend is handed only items it <see cref="Handles"/> and
/// that apply to this target (the orchestrator has already turned the rest into "can't check here"), and it
/// returns exactly one result per item, in any order.
///
/// A backend never throws for a tool that's missing, failing or hung. Each of those is
/// <see cref="ItemState.CheckFailed"/> for the items it couldn't check, with the tool's own words as the
/// summary, because the user has to see why.
/// </summary>
public interface IBackend
{
    /// <summary>How the backend is named in messages: "brew", "winget".</summary>
    string Name { get; }

    bool Handles(CatalogItem item);

    Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default);
}

internal static class BackendResults
{
    public static IReadOnlyList<ItemResult> AllFailed(IEnumerable<CatalogItem> items, string summary, string? detail = null) =>
        [.. items.Select(i => new ItemResult(i, ItemState.CheckFailed, summary) { Detail = detail })];

    /// <summary>A one-line explanation of why a command didn't produce an answer.</summary>
    public static string Why(CliResult result, string tool) => result.Failure switch
    {
        CliFailure.NotStarted => $"{tool} isn't installed here (couldn't start it).",
        CliFailure.TimedOut => $"{tool} didn't answer in time and was stopped.",
        CliFailure.Canceled => "The check was cancelled.",
        _ => FirstLine(result.Message($"{tool} failed with exit code {result.ExitCode}.")),
    };

    public static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";

    /// <summary>Join a target directory and a relative name in the target's own flavor. Names from chezmoi and
    /// the catalog use forward slashes (<c>.config/ghostty/config</c>); on Windows they're turned round.</summary>
    public static string Combine(string directory, string name, TargetInfo target)
    {
        var separator = target.Os == TargetOs.Windows ? '\\' : '/';
        var relative = target.Os == TargetOs.Windows ? name.Replace('/', '\\') : name;
        return $"{directory.TrimEnd('/', '\\')}{separator}{relative}";
    }
}
