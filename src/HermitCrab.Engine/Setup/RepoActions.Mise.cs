using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>What installing mise adds to one file of the spec repo.</summary>
/// <param name="File">The file, as the repo names it: <c>Brewfile</c>, <c>.chezmoiscripts/…</c>.</param>
/// <param name="Line">The line it gets (<c>brew "mise"</c>), or what the new file is.</param>
public sealed record MiseAddition(string File, string Line);

/// <summary>What Install mise would do, worked out before anything is written.</summary>
/// <param name="Additions">What goes into the spec repo; none when mise is in it already.</param>
/// <param name="Commands">What then runs in the terminal, as a person would type it.</param>
/// <param name="Problem">Why it can't, in a sentence; null when it can.</param>
public sealed record MiseOffer(IReadOnlyList<MiseAddition> Additions, IReadOnlyList<string> Commands, string? Problem)
{
    /// <summary>The spec has mise already, so only the install is left.</summary>
    public bool InSpec => Additions.Count == 0;
}

public sealed partial class RepoActions
{
    /// <summary>What adding mise to the spec and installing it would do, without doing any of it.</summary>
    public async Task<MiseOffer> OfferMiseAsync(CancellationToken ct = default)
    {
        var (writes, problem) = await MiseWritesAsync(ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return new MiseOffer([], [], problem);
        }

        var additions = new List<MiseAddition>();
        foreach (var (path, text) in writes)
        {
            var before = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            var added = (before is not null && text.StartsWith(before, StringComparison.Ordinal) ? text[before.Length..] : text).Trim();
            var file = Relative(path);
            additions.Add(new MiseAddition(file, !added.Contains('\n') ? added
                : file.StartsWith(".chezmoiscripts/", StringComparison.Ordinal) ? "a new chezmoi script that installs it" : "a new file"));
        }

        var commands = await MiseCommandsAsync(writes, ct).ConfigureAwait(false);
        return commands.Count == 0
            ? new MiseOffer([], [], "No chezmoi script in the spec repo would install mise here, so there's nothing to run.")
            : new MiseOffer(additions, commands, null);
    }

    /// <summary>Put mise in the spec, as adding a toolchain through it does (<see cref="AddToolPackageAsync"/>): in this
    /// OS's package file, and on Windows the script that installs it, with a mise config for that script to render
    /// from. Nothing already there is changed; with mise in the spec already, nothing is written.</summary>
    public async Task<SetupResult> AddMiseAsync(CancellationToken ct = default)
    {
        var (writes, problem) = await MiseWritesAsync(ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return new SetupResult(problem);
        }

        foreach (var (path, text) in writes)
        {
            await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
        }

        return new SetupResult(null, writes.Count == 0
            ? "mise is in the spec already."
            : $"Added mise to the spec: {string.Join(", ", writes.Select(w => Relative(w.Path)))}.");
    }

    private async Task<(List<(string Path, string Text)> Writes, string? Problem)> MiseWritesAsync(CancellationToken ct)
    {
        var writes = new List<(string, string)>();
        var also = new List<string>();
        var problem = await AddToolPackageAsync(RuntimeCatalog.Tools["mise"], writes, also, ct).ConfigureAwait(false);

        // A Brewfile with no script that runs brew bundle would list mise and install nothing: it gets the script a new
        // Brewfile gets, and its ignore line.
        if (problem is null && Context.Target.Os != TargetOs.Windows
            && (await MiseInstall.PlanAsync(Context, ct).ConfigureAwait(false)).Refused.Any(r => r.Summary.Contains("`brew bundle`", StringComparison.Ordinal)))
        {
            await AddNewAsync(RepoSetup.PackageScriptName + ".sh.tmpl", RepoSetup.BrewScript, writes, ct).ConfigureAwait(false);
            await IgnoreAsync(Workspace.BrewfileName, writes, ct).ConfigureAwait(false);
        }

        // On Windows mise isn't in the WinGet configuration (InstallTool.WingetByScript): mise's own script installs it,
        // and that script renders only beside a mise config.
        if (problem is null && Context.Target.Os == TargetOs.Windows)
        {
            problem = await AddMiseScriptAsync(writes, also, ct).ConfigureAwait(false);
        }

        return (writes, problem);
    }

    private async Task<string?> AddMiseScriptAsync(List<(string, string)> writes, List<string> also, CancellationToken ct)
    {
        var source = await MiseConfigSourceAsync(ct).ConfigureAwait(false);
        foreach (var candidate in MiseConfigSources.Where(_ => source is null))
        {
            if (await Context.Transport.ReadFileAsync(BackendResults.Combine(Context.SourceDirectory, candidate, Context.Target), ct).ConfigureAwait(false) is not null)
            {
                source = candidate;
            }
        }

        // mise's script renders beside a plain or template config only (RepoSetup.MiseConfigSource): beside an encrypted one
        // it would render empty, and chezmoi would run nothing.
        if (source?.Contains("encrypted_", StringComparison.Ordinal) == true)
        {
            return "mise's config is encrypted in the spec repo, and mise's install script can't render beside an encrypted config, so it would never run. Install mise with winget install jdx.mise instead.";
        }

        if (source is null)
        {
            if (await Context.Transport.ReadFileAsync(BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target), ct).ConfigureAwait(false) is not null)
            {
                return $"~/{MiseConfigParser.TargetPath} is on this machine but not in the spec repo. Add it first (chezmoi add ~/{MiseConfigParser.TargetPath}), then install mise.";
            }

            writes.Add((BackendResults.Combine(Context.SourceDirectory, "dot_config/mise/config.toml", Context.Target), "[tools]\n"));
            also.Add(MiseConfigName);
        }

        return await AddScriptsAsync(
            [(RepoSetup.MiseScriptName + ".sh.tmpl", RepoSetup.MiseScript), (RepoSetup.MiseScriptName + ".ps1.tmpl", RepoSetup.MiseWindowsScript)],
            writes, also, ct).ConfigureAwait(false);
    }

    // The fix of mise's one item, as the terminal will run it. A script this adds isn't chezmoi's yet, so the fixer can't
    // find it: it's new, so it has never run, and applying its target is the whole of it.
    private async Task<IReadOnlyList<string>> MiseCommandsAsync(List<(string Path, string Text)> writes, CancellationToken ct)
    {
        var plan = await MiseInstall.PlanAsync(Context, ct).ConfigureAwait(false);
        if (!plan.IsEmpty)
        {
            return [.. plan.Actions.SelectMany(a => Fixer.Commands(a, Context))];
        }

        var windows = Context.Target.Os == TargetOs.Windows;
        var targets = writes
            .Select(w => ChezmoiScript.FromSourcePath(Relative(w.Path)))
            .OfType<ChezmoiScript>()
            .Where(s => s.TargetName.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) == windows)
            .Select(s => BackendResults.Combine(Context.Target.HomeDirectory, s.TargetName, Context.Target))
            .ToList();
        if (windows && targets.Count > 0)
        {
            targets.Insert(0, BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target));
        }

        return [.. targets.SelectMany(t => Fixer.Commands(new FixAction("", t, [], []), Context))];
    }

    private string Relative(string path) =>
        path.StartsWith(Context.SourceDirectory, StringComparison.Ordinal) ? path[Context.SourceDirectory.Length..].TrimStart('/', '\\').Replace('\\', '/') : path;
}
