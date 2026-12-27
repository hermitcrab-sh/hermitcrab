using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    /// <summary>Read only the embedded checks, once per library visit: on Windows every library check, on macOS the
    /// checks of the settings with named choices, plus the slot of each of those whose key isn't set at all (macOS's
    /// default). A failed probe tells us nothing about the target. A successful one can still leave individual settings
    /// unmatched.</summary>
    public async Task<IReadOnlySet<string>?> CurrentChoicesAsync(CancellationToken ct)
    {
        var script = TargetOs switch
        {
            TargetOs.Windows => WindowsChoicesScript(),
            TargetOs.MacOS => MacChoicesScript(),
            _ => null,
        };
        if (script is null)
        {
            return null;
        }

        if (script.Length == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var result = await ShellCommand.RunAsync(Context, script, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        return result.Ok
            ? result.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            : null;
    }

    private static string WindowsChoicesScript()
    {
        // Each generated check exits with 0 for a match. Compare that expression in one shell so the
        // first check doesn't exit the process, and return only ids, never registry contents.
        const string prefix = "exit ";
        var checks = TweakCatalog.LibraryFor(TargetOs.Windows)
            .Where(t => t.Check.StartsWith(prefix, StringComparison.Ordinal))
            .Select(t => $"if (0 -eq {t.Check[prefix.Length..]}) {{ '{t.Id.Replace("'", "''", StringComparison.Ordinal)}' }}")
            .Concat(MachineSetting.UnconfiguredChecks);
        return string.Join("\n", checks);
    }

    // A macOS check is one `defaults read … | grep -qxF`, which only exits, so each runs as an if. Only ids and slots
    // are printed, never the values read.
    private static string MacChoicesScript()
    {
        var choices = TweakCatalog.For(TargetOs.MacOS).Where(t => t.DefaultChoice is not null && t.Undo is { Domain: not null, Key: not null }).ToList();
        var checks = choices.Select(t => $"if {t.Check}; then echo '{t.Id}'; fi");
        var unset = choices.Select(t => t.Undo!).DistinctBy(u => u.Slot).Select(u =>
            $"defaults{(u.CurrentHost ? " -currentHost" : "")} read-type {u.Domain} \"{u.Key}\" >/dev/null 2>&1 || echo '{u.Slot}'");
        return string.Join("\n", checks.Concat(unset));
    }
}
