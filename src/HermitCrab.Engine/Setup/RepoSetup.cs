using System.Text;
using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>How a setup step went.</summary>
/// <param name="Problem">Why it stopped, in the tool's words; null when it worked.</param>
/// <param name="Summary">What was done, for a person.</param>
public sealed record SetupResult(string? Problem, string? Summary = null)
{
    public bool Ok => Problem is null;
}

/// <summary>What a scan of this machine found. Nothing here has been written anywhere.</summary>
/// <param name="Brewfile">Every Homebrew package, as a Brewfile; null when Homebrew isn't here.</param>
/// <param name="WingetConfiguration">Every WinGet package, as a WinGet configuration; null when WinGet isn't here.</param>
/// <param name="Dotfiles">Well-known dotfiles that exist here, as paths under the home directory.</param>
/// <param name="Packages">How many packages the two files list.</param>
/// <param name="Problem">Why the package manager couldn't say what's installed; a draft from this would be wrong.</param>
public sealed record MachineScan(string? Brewfile, string? WingetConfiguration, IReadOnlyList<string> Dotfiles, int Packages, string? Problem = null);

/// <summary>
/// Gets a first-time user from nothing to a spec repo, through the tools HermitCrab already drives: clone one with
/// chezmoi, or start one and draft it from what's on this machine.
///
/// <para>None of it changes the machine: there's no <c>chezmoi apply</c> and no commit, and an existing file is
/// never overwritten. A dotfile's contents can hold secrets, so the draft only names the ones it found, for the user
/// to <c>chezmoi add</c>.</para>
/// </summary>
public static class RepoSetup
{
    private static readonly TimeSpan CloneTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(3);

    private static readonly Dictionary<string, string> QuietBrew = new()
    {
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1",   // a scan must not update Homebrew itself
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_COLOR"] = "1",
    };

    private static readonly string[] WellKnownDotfiles =
    [
        ".zshrc", ".zprofile", ".bashrc", ".bash_profile", ".gitconfig", ".vimrc", ".tmux.conf",
        ".config/ghostty/config", ".config/starship.toml", ".config/nvim/init.lua", ".config/wezterm/wezterm.lua",
        ".config/fish/config.fish", ".wezterm.lua",
    ];

    /// <summary>Clone <paramref name="repo"/> (a GitHub username, or any repo URL) as the spec repo.</summary>
    public static async Task<SetupResult> CloneAsync(ITransport transport, TargetInfo target, string sourceDirectory, string repo, CancellationToken ct = default)
    {
        repo = repo.Trim();
        if (repo.Length == 0)
        {
            return new SetupResult("Type a GitHub username or a repo URL first.");
        }

        var run = await ChezmoiInitAsync(transport, target, sourceDirectory, ["--", repo], ct).ConfigureAwait(false);
        return run.Ok
            ? new SetupResult(null, $"Cloned {repo}. Nothing has been applied yet.")
            : new SetupResult(Why(run, $"chezmoi couldn't clone {repo}."));
    }

    /// <summary>Start a spec repo and draft it from this machine. <paramref name="onStep"/> gets what it's doing.</summary>
    public static async Task<SetupResult> CreateFromMachineAsync(
        ITransport transport, TargetInfo target, string sourceDirectory, Action<string>? onStep = null, CancellationToken ct = default)
    {
        // The scan first: if it can't say what's installed, nothing has been created to clear up.
        var scan = await ScanAsync(transport, target, onStep, ct).ConfigureAwait(false);
        if (scan.Problem is { } problem)
        {
            return new SetupResult(problem);
        }

        onStep?.Invoke("Starting the repo with chezmoi…");
        var init = await ChezmoiInitAsync(transport, target, sourceDirectory, [], ct).ConfigureAwait(false);
        if (!init.Ok)
        {
            return new SetupResult(Why(init, "chezmoi couldn't start the repo."));
        }

        onStep?.Invoke("Writing the draft…");
        await WriteDraftAsync(transport, target, sourceDirectory, scan, ct).ConfigureAwait(false);
        var dotfiles = scan.Dotfiles.Count == 0 ? "" : $" Found {scan.Dotfiles.Count} dotfile(s) you can add.";
        return new SetupResult(null, $"Drafted from this machine: {scan.Packages} package(s).{dotfiles}");
    }

    /// <summary>What's on this machine. A package manager that isn't here leaves its file out; one that's here and
    /// fails is a <see cref="MachineScan.Problem"/>, not an empty list.</summary>
    public static async Task<MachineScan> ScanAsync(ITransport transport, TargetInfo target, Action<string>? onStep = null, CancellationToken ct = default)
    {
        string? brewfile = null;
        string? winget = null;
        var packages = 0;
        string? problem = null;

        if (target.Os == TargetOs.Windows)
        {
            onStep?.Invoke("Asking WinGet what's installed…");
            var ids = await ExportWingetAsync(transport, target, ct).ConfigureAwait(false);
            if (ids is { Count: > 0 })
            {
                winget = WingetConfiguration(ids);
                packages = ids.Count;
            }
        }
        else
        {
            onStep?.Invoke("Asking Homebrew what's installed…");

            // Named, because a plain dump also asks cargo, go, npm and more, and any one of them failing fails it all.
            var dump = await ToolLocator.RunAsync(transport, ToolLocator.Brew,
                exe => new CommandRequest(exe, ["bundle", "dump", "--file=-", "--formula", "--cask", "--tap", "--mas"]) { Environment = QuietBrew, Timeout = ScanTimeout }, ct).ConfigureAwait(false);
            if (dump.Ok && BrewfileParser.Parse(dump.Stdout).Entries.Count is > 0 and var count)
            {
                brewfile = dump.Stdout;
                packages = count;
            }
            else if (!dump.Ok && dump.Failure != CliFailure.NotStarted)
            {
                problem = $"Homebrew couldn't list what's installed: {ErrorLine(dump)}";
            }
        }

        onStep?.Invoke("Looking for dotfiles…");
        return new MachineScan(brewfile, winget, await FindDotfilesAsync(transport, target, ct).ConfigureAwait(false), packages, problem);
    }

    /// <summary>The well-known dotfiles that exist here, as paths under the home directory.</summary>
    public static async Task<IReadOnlyList<string>> FindDotfilesAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        var dotfiles = new List<string>();
        foreach (var file in WellKnownDotfiles)
        {
            if (await transport.ReadFileAsync(BackendResults.Combine(target.HomeDirectory, file, target), ct).ConfigureAwait(false) is not null)
            {
                dotfiles.Add(file);
            }
        }

        return dotfiles;
    }

    /// <summary>Write the spec repo's files for <paramref name="scan"/>, leaving any file that's already there.</summary>
    public static async Task WriteDraftAsync(ITransport transport, TargetInfo target, string sourceDirectory, MachineScan scan, CancellationToken ct = default)
    {
        await WriteNewAsync(SpecLoader.FileName, Spec(scan)).ConfigureAwait(false);
        await WriteNewAsync(".chezmoiignore", $"{SpecLoader.FileName}\n{Workspace.BrewfileName}\n{Workspace.WingetConfigurationName}\n{FleetFile.DirectoryName}/**\n").ConfigureAwait(false);
        if (scan.Brewfile is { } brewfile)
        {
            await WriteNewAsync(Workspace.BrewfileName, brewfile).ConfigureAwait(false);
            await WriteNewAsync(".chezmoiscripts/run_onchange_install-packages.sh.tmpl", BrewScript).ConfigureAwait(false);
        }

        if (scan.WingetConfiguration is { } winget)
        {
            await WriteNewAsync(Workspace.WingetConfigurationName, winget).ConfigureAwait(false);
            await WriteNewAsync(".chezmoiscripts/run_onchange_install-packages.ps1.tmpl", WingetScript).ConfigureAwait(false);
        }

        async Task WriteNewAsync(string relative, string contents)
        {
            var path = BackendResults.Combine(sourceDirectory, relative, target);
            if (await transport.ReadFileAsync(path, ct).ConfigureAwait(false) is null)
            {
                await transport.WriteFileAsync(path, contents, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The draft <c>hermitcrab.yaml</c>. Packages come from the native files, so it has no items of its
    /// own yet; it says what's there to add.</summary>
    public static string Spec(MachineScan scan)
    {
        var text = new StringBuilder();
        text.Append("# What this machine should have, beyond the packages in the Brewfile and WinGet configuration.\n");
        text.Append("# Drafted by HermitCrab. Add notes, OS settings and manual steps as items below.\n");
        if (scan.Dotfiles.Count > 0)
        {
            text.Append("#\n# Dotfiles found here that chezmoi doesn't manage yet. Add the ones you want:\n");
            foreach (var file in scan.Dotfiles)
            {
                text.Append($"#   chezmoi add ~/{file}\n");
            }
        }

        text.Append("items: []\n");
        return text.ToString();
    }

    /// <summary>A WinGet configuration installing <paramref name="packages"/>, in the form the catalog reads.</summary>
    public static string WingetConfiguration(IReadOnlyList<(string Id, string Source)> packages)
    {
        var text = new StringBuilder("properties:\n  configurationVersion: 0.2.0\n  resources:\n");
        foreach (var (id, source) in packages)
        {
            text.Append($"    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: {id}\n      settings:\n        id: {id}\n        source: {source}\n");
        }

        return text.ToString();
    }

    /// <summary>The packages in the JSON <c>winget export</c> writes.</summary>
    public static IReadOnlyList<(string Id, string Source)> ParseWingetExport(string json)
    {
        using var document = JsonDocument.Parse(json);
        var packages = new List<(string, string)>();
        if (!document.RootElement.TryGetProperty("Sources", out var sources))
        {
            return packages;
        }

        foreach (var source in sources.EnumerateArray())
        {
            var name = source.GetProperty("SourceDetails").GetProperty("Name").GetString() ?? "winget";
            foreach (var package in source.GetProperty("Packages").EnumerateArray())
            {
                if (package.GetProperty("PackageIdentifier").GetString() is { Length: > 0 } id)
                {
                    packages.Add((id, name));
                }
            }
        }

        return packages;
    }

    private static async Task<IReadOnlyList<(string Id, string Source)>?> ExportWingetAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        var file = BackendResults.Combine(target.TempDirectory, $"hermitcrab-export-{Guid.NewGuid():N}.json", target);
        var export = await transport.RunAsync(new CommandRequest("winget",
            ["export", "-o", file, "--accept-source-agreements", "--disable-interactivity"]) { Timeout = ScanTimeout }, ct).ConfigureAwait(false);
        var json = await transport.ReadFileAsync(file, ct).ConfigureAwait(false);
        await transport.DeleteFileAsync(file, ct).ConfigureAwait(false);

        // winget exits non-zero when some packages have no source, and still writes the rest.
        if (export.Failure == CliFailure.NotStarted || json is null)
        {
            return null;
        }

        try
        {
            return ParseWingetExport(json);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Task<CliResult> ChezmoiInitAsync(ITransport transport, TargetInfo target, string sourceDirectory, IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
            exe => new CommandRequest(exe, ["--source", sourceDirectory, "--no-tty", "init", .. arguments]) { Timeout = CloneTimeout }, ct);

    // Homebrew prints progress and warnings before the line that matters.
    private static string ErrorLine(CliResult run) =>
        run.Stderr.Split('\n').LastOrDefault(l => l.StartsWith("Error:", StringComparison.Ordinal))?["Error:".Length..].Trim()
        ?? BackendResults.FirstLine(run.Message("it failed."));

    private static string Why(CliResult run, string fallback) =>
        run.Failure == CliFailure.TimedOut ? $"{fallback} It didn't finish in time." : BackendResults.FirstLine(run.Message(fallback));

    // run_onchange_: chezmoi re-runs it when the hash in its comment changes, which is what a package fix relies on.
    private const string BrewScript = """
        {{ if ne .chezmoi.os "windows" -}}
        #!/bin/sh
        # Runs again whenever the Brewfile changes: {{ include "Brewfile" | sha256sum }}
        brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile" --no-upgrade
        {{ end -}}

        """;

    private const string WingetScript = """
        {{ if eq .chezmoi.os "windows" -}}
        # Runs again whenever the configuration changes: {{ include "configuration.dsc.yaml" | sha256sum }}
        winget configure -f "{{ .chezmoi.sourceDir }}\configuration.dsc.yaml" --accept-configuration-agreements
        {{ end -}}

        """;
}
