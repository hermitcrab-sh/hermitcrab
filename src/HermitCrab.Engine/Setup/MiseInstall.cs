using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>How installing mise went, and where mise is now.</summary>
/// <param name="Ok">chezmoi apply finished and mise is found.</param>
/// <param name="Summary">What happened, in a line or two, for the status screen to say first.</param>
/// <param name="Mise">mise, probed again after the apply.</param>
public sealed record MiseInstallOutcome(bool Ok, string Summary, BackendStatus Mise);

/// <summary>
/// Install mise, once it's in the spec (<see cref="RepoActions.AddMiseAsync"/>), through the fix of its one item: on
/// macOS and Linux its line in the Brewfile, so the Brewfile's script runs again; on Windows mise's own script, which
/// installs it with a plain <c>winget install</c>. HermitCrab still installs nothing itself: chezmoi runs the script.
/// The fix runs in the plain terminal, so an installer's prompt reaches the person (<see cref="Fixer.ApplyInTerminalAsync"/>).
/// </summary>
public static class MiseInstall
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(20);

    /// <summary>mise as the item the fixer installs it through, missing.</summary>
    public static ItemResult Missing(TargetOs os)
    {
        var windows = os == TargetOs.Windows;
        var item = new SpecItem("mise", ItemKind.Package) { Backend = windows ? PackageBackend.Mise : PackageBackend.Brew };
        return new ItemResult(new CatalogItem(item, new NativeEntry("mise") { Subtype = windows ? null : "brew" }), ItemState.Missing, "mise isn't installed here.");
    }

    /// <summary>The fix that installs mise: what runs, and what it can't run and why.</summary>
    public static Task<FixPlan> PlanAsync(CheckContext context, CancellationToken ct = default) =>
        new Fixer { WithTerminal = true }.PlanAsync([Missing(context.Target.Os)], context, ct);

    /// <summary>Run the fix in the terminal, then find mise again. <paramref name="say"/> gets each command before it runs.</summary>
    public static async Task<MiseInstallOutcome> InstallAsync(CheckContext context, Action<string>? say = null, CancellationToken ct = default)
    {
        var fixer = new Fixer { WithTerminal = true };
        var plan = await fixer.PlanAsync([Missing(context.Target.Os)], context, ct).ConfigureAwait(false);
        if (plan.IsEmpty)
        {
            var why = plan.Refused.FirstOrDefault()?.Summary ?? "There's nothing to run.";
            return new MiseInstallOutcome(false, $"mise wasn't installed. {why}", await ProbeAsync(context, ct).ConfigureAwait(false));
        }

        foreach (var command in plan.Actions.SelectMany(a => Fixer.Commands(a, context)))
        {
            say?.Invoke(command);
        }

        var applied = await fixer.ApplyInTerminalAsync(plan, context, ct).ConfigureAwait(false);
        var mise = await ProbeAsync(context, ct).ConfigureAwait(false);
        if (!mise.Found && context.Target.Os == TargetOs.Windows
            && await Prerequisites.PathAsync(context.Transport, context.Target, null, ct).ConfigureAwait(false) is { } fresh)
        {
            // winget wrote its Links folder to the PATH in the registry; this process started before that. Look where a
            // new shell would, as the prerequisites do for chezmoi.
            var folders = fresh.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            mise = await ProbeAsync(context, ct, [.. folders.Select(f => $"{f.TrimEnd('\\')}\\mise.exe")]).ConfigureAwait(false);
        }

        if (!applied.Ok)
        {
            return new MiseInstallOutcome(false, $"mise wasn't installed: {applied.Summary} It's in the spec, so Settings › mise › i tries again.", mise);
        }

        if (!mise.Found)
        {
            return new MiseInstallOutcome(false, "chezmoi apply finished, but mise still isn't found. The Log of the next fix, or chezmoi apply in a terminal, says why.", mise);
        }

        var onPath = await NewShellFindsAsync(context, mise.Path, ct).ConfigureAwait(false);
        var (profile, lines, known) = await ShellSetup.MiseLinesAsync(context.Transport, context.Target, mise.Path, onPath, ct).ConfigureAwait(false);
        var installed = $"mise {mise.Version} is installed at {mise.Path}";
        var folder = mise.Path[..Math.Max(0, mise.Path.LastIndexOfAny(['/', '\\']))];
        var summary = (onPath, known, lines.Count) switch
        {
            (true, true, 0) => $"{installed}, and its row in Settings is on.",
            (true, true, _) => $"{installed}, and its row in Settings is on. For the tools it installs to be on PATH, add to {profile}: {Join(lines)}.",
            (true, false, _) => $"{installed}, and its row in Settings is on. If {profile} doesn't activate mise yet, activate it as https://mise.jdx.dev/getting-started.html says for your shell.",
            (false, true, _) => $"{installed}, but a new shell won't find it yet. Add to {profile}: {Join(lines)}. Then open a new shell.",
            _ => $"{installed}, but a new shell won't find it yet. Put {folder} on PATH and activate mise in {profile}, as https://mise.jdx.dev/getting-started.html says for your shell.",
        };
        return new MiseInstallOutcome(true, summary, mise);

        static string Join(IEnumerable<ShellLine> lines) => string.Join("  then  ", lines.Select(l => l.Line));
    }

    private static Task<BackendStatus> ProbeAsync(CheckContext context, CancellationToken ct, IEnumerable<string>? also = null) =>
        BackendProbe.ProbeMiseAsync(context.Transport, context.Target, also, ct);

    // A new shell's PATH, not this process's: HermitCrab may have put Homebrew's prefix on its own. Windows reads PATH from
    // the registry, as a new PowerShell does; elsewhere the login shell is asked, as an interactive login.
    private static async Task<bool> NewShellFindsAsync(CheckContext context, string misePath, CancellationToken ct)
    {
        var folder = misePath[..Math.Max(0, misePath.LastIndexOfAny(['/', '\\']))];
        if (context.Target.Os == TargetOs.Windows)
        {
            var path = await context.Transport.RunAsync(new CommandRequest("powershell.exe",
                ["-NoProfile", "-Command", "[Environment]::GetEnvironmentVariable('PATH','User') + ';' + [Environment]::GetEnvironmentVariable('PATH','Machine')"])
            { Timeout = QueryTimeout }, ct).ConfigureAwait(false);
            return path.Ok && path.Stdout.Split(';').Any(p => string.Equals(Environment.ExpandEnvironmentVariables(p.Trim()).TrimEnd('\\'), folder, StringComparison.OrdinalIgnoreCase));
        }

        var found = await context.Transport.RunAsync(new CommandRequest("/bin/sh", ["-c", "exec \"${SHELL:-/bin/sh}\" -l -i -c 'command -v mise'"])
        { Timeout = QueryTimeout }, ct).ConfigureAwait(false);
        return found.Ok && found.Stdout.Split('\n', StringSplitOptions.TrimEntries).Any(l => l.StartsWith('/') && l.EndsWith("/mise", StringComparison.Ordinal));
    }
}
