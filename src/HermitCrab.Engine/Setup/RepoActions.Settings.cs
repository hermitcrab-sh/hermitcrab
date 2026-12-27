using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    /// <summary>Read only the embedded Windows checks, once per library visit. A failed probe tells us
    /// nothing about the target. A successful one can still leave individual settings unmatched.</summary>
    public async Task<IReadOnlySet<string>?> CurrentWindowsChoicesAsync(CancellationToken ct)
    {
        if (TargetOs != TargetOs.Windows)
        {
            return null;
        }

        // Each generated check exits with 0 for a match. Compare that expression in one shell so the
        // first check doesn't exit the process, and return only ids, never registry contents.
        const string prefix = "exit ";
        var checks = TweakCatalog.LibraryFor(TargetOs.Windows)
            .Where(t => t.Check.StartsWith(prefix, StringComparison.Ordinal))
            .Select(t => $"if (0 -eq {t.Check[prefix.Length..]}) {{ '{t.Id.Replace("'", "''", StringComparison.Ordinal)}' }}")
            .Concat(MachineSetting.UnconfiguredChecks);
        var result = await ShellCommand.RunAsync(Context, string.Join("\n", checks), TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);

        return result.Ok
            ? result.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            : null;
    }
}
