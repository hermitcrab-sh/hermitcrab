using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks Homebrew packages with one <c>brew bundle check --verbose --no-upgrade</c> over the Brewfile. Output
/// recorded on a real Mac is in tests/…/Fixtures/brew.
///
/// <para><b>Outdated is not drift.</b> <c>--no-upgrade</c> asks only "is it installed". Without it, brew reports
/// an outdated package with the same line as a missing one, and a Brewfile doesn't pin versions, so being
/// behind the latest release isn't a departure from the spec.</para>
/// </summary>
public sealed class BrewBackend(string brewfileName = "Brewfile") : IBackend
{
    /// <summary><c>brew bundle check</c> walks every installed keg; a large machine takes several seconds.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(120);

    // An SSH login's PATH often lacks Homebrew's prefix, so `brew` alone isn't enough.
    private static readonly string[] BrewLocations =
        ["brew", "/opt/homebrew/bin/brew", "/usr/local/bin/brew", "/home/linuxbrew/.linuxbrew/bin/brew"];

    private static readonly Dictionary<string, string> QuietEnvironment = new()
    {
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1", // a check must not update Homebrew itself
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_COLOR"] = "1",
    };

    public string Name => "brew";

    public bool Handles(CatalogItem item) => item is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Brew };

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var listed = items.Where(i => i.Native is not null).ToList();
        var results = items
            .Where(i => i.Native is null)
            .Select(i => new ItemResult(i, ItemState.CheckFailed,
                $"Not in the {brewfileName}, so brew bundle doesn't check it. Add it to the {brewfileName}."))
            .ToList();

        if (listed.Count == 0)
        {
            return results;
        }

        var brewfile = BackendResults.Combine(context.SourceDirectory, brewfileName, context.Target);
        CliResult run = default;
        foreach (var brew in BrewLocations)
        {
            run = await context.Transport.RunAsync(new CommandRequest(brew, ["bundle", "check", "--verbose", "--no-upgrade", $"--file={brewfile}"])
            {
                WorkingDirectory = context.SourceDirectory,
                Environment = QuietEnvironment,
                Timeout = CheckTimeout,
            }, ct).ConfigureAwait(false);

            if (run.Failure != CliFailure.NotStarted)
            {
                break;
            }
        }

        var verdict = BrewBundleCheck.Parse(run);
        if (verdict.Failure is { } failure)
        {
            results.AddRange(BackendResults.AllFailed(listed, failure, run.Stderr.Trim() is { Length: > 0 } e ? e : null));
            return results;
        }

        foreach (var item in listed)
        {
            results.Add(verdict.IsMissing(item.Native!)
                ? new ItemResult(item, ItemState.Missing, $"Not installed ({Describe(item.Native!)} in the {brewfileName}).")
                : new ItemResult(item, ItemState.Ok, "Installed."));
        }

        return results;
    }

    private static string Describe(NativeEntry entry) => entry.Subtype is { } kind ? $"{kind} \"{entry.Id}\"" : $"\"{entry.Id}\"";
}

/// <summary>What one <c>brew bundle check --verbose</c> said.</summary>
/// <param name="Unsatisfied">The subject of each <c>→ … needs to be installed</c> line, e.g. "Formula cowsay".</param>
/// <param name="Failure">Why there's no verdict at all, or null when there is one.</param>
public sealed record BrewBundleCheck(IReadOnlyList<string> Unsatisfied, string? Failure)
{
    private const string Arrow = "→ ";
    private const string Needs = " needs to be ";

    /// <summary>
    /// Exit 0 is "all satisfied". Exit 1 WITH <c>→</c> lines lists what's missing. Any other outcome, including
    /// exit 1 with no <c>→</c> lines (an invalid or missing Brewfile), means nothing was checked. Lines other than
    /// the arrows are ignored, because brew mixes in warnings about the machine's own kegs.
    /// </summary>
    public static BrewBundleCheck Parse(CliResult result)
    {
        if (result.Failure is not (CliFailure.None or CliFailure.ExitCode))
        {
            return new([], BackendResults.Why(result, "brew"));
        }

        var unsatisfied = (result.Stderr + "\n" + result.Stdout)
            .Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(Arrow, StringComparison.Ordinal) && line.Contains(Needs, StringComparison.Ordinal))
            .Select(line => line[Arrow.Length..line.IndexOf(Needs, StringComparison.Ordinal)])
            .ToList();

        if (result.Ok || unsatisfied.Count > 0)
        {
            return new(unsatisfied, null);
        }

        var error = (result.Stderr + "\n" + result.Stdout)
            .Split('\n', StringSplitOptions.TrimEntries)
            .FirstOrDefault(line => line.StartsWith("Error:", StringComparison.Ordinal));
        return new([], error ?? BackendResults.Why(result, "brew bundle check"));
    }

    /// <summary>Whether brew listed <paramref name="entry"/> as missing. Brew prefixes the name with its type
    /// ("Formula", "Cask", "App") and may print a tap-qualified name in full or short, so match on the end.</summary>
    public bool IsMissing(NativeEntry entry)
    {
        var shortName = entry.Id[(entry.Id.LastIndexOf('/') + 1)..];
        return Unsatisfied.Any(subject =>
            subject.EndsWith(" " + entry.Id, StringComparison.OrdinalIgnoreCase)
            || subject.EndsWith(" " + shortName, StringComparison.OrdinalIgnoreCase));
    }
}
