using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public static class OnePassword
{
    public static bool Supported(TargetInfo target) =>
        target.HasDesktopSession && target.Os is TargetOs.MacOS or TargetOs.Windows;

    // Check source text without rendering it. A package entry or a note mentioning 1Password isn't a dependency.
    public static async Task<bool> UsedAsync(ITransport transport, string source, CancellationToken ct = default)
    {
        const string Pattern = @"op://[^[:space:]]+"
            + @"|[{][{]([^}]*[[:space:](])?onepassword(Read|Document|DetailsFields|ItemFields)?[[:space:](]"
            + @"|(^|[[:space:];(|])op(\.exe)?[[:space:]]+(read|inject|run|item|document|vault)[[:space:]]";
        var result = await transport.RunAsync(new CommandRequest("git",
            ["-C", source, "grep", "--no-index", "--exclude-standard", "-q", "-I", "-E", "-e", Pattern, "--",
                "*.tmpl", ".chezmoitemplates/*", "*/.chezmoitemplates/*", ".chezmoiscripts/*", "*/.chezmoiscripts/*",
                "run_*", "*/run_*", "*.sh", "*.ps1"])
            { Timeout = TimeSpan.FromSeconds(10) }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result.Ok;
    }

    // A desktop integration can authorize access even when there's no manual shell session.
    // No terminal or progress callback. Vault names and diagnostics stay out of the log.
    internal static async Task<bool> HasAccessAsync(ITransport transport, CancellationToken ct = default)
    {
        var result = await transport.RunAsync(new CommandRequest("op", ["vault", "list"])
            { Timeout = TimeSpan.FromMinutes(2) }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result.Ok;
    }
}

public static partial class Prerequisites
{
    internal const string OnePasswordCli = "1Password CLI";

    private const string WindowsApp = """
        $app = @("$env:LOCALAPPDATA\1Password\app\8\1Password.exe", "$env:ProgramFiles\1Password\app\8\1Password.exe") |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (!$app) {
            $package = Get-AppxPackage -Name 'Agilebits.1Password' -ErrorAction SilentlyContinue |
                Where-Object { $_.PackageFamilyName -eq 'Agilebits.1Password_amwd9z03whsfe' -and $_.Status -eq 'Ok' } |
                Select-Object -First 1
            if (!$package) { exit 1 }
        }
        """;

    // WinGet's MSIX registers several apps, including browser and SSH helpers. Activate only the desktop entry.
    private const string WindowsLaunch = """
        if ($app) {
            Start-Process -FilePath $app -ErrorAction Stop
        } else {
            $manifest = Get-AppxPackageManifest -Package $package.PackageFullName -ErrorAction Stop
            $entry = $manifest.Package.Applications.Application |
                Where-Object { $_.Executable -eq '1Password.exe' } | Select-Object -First 1
            if (!$entry.Id) { exit 1 }
            $target = 'shell:AppsFolder\' + $package.PackageFamilyName + '!' + $entry.Id
            Start-Process -FilePath explorer.exe -ArgumentList $target -ErrorAction Stop
        }
        """;

    internal static CommandRequest OnePasswordApp(TargetInfo target, bool launch) =>
        (target.Os == TargetOs.Windows
            ? new CommandRequest("powershell", ["-NoProfile", "-NonInteractive", "-Command",
                launch ? WindowsApp + "\n" + WindowsLaunch : WindowsApp])
            : launch ? CommandRequest.Of("/usr/bin/open", "-a", "1Password")
            : CommandRequest.Of("/bin/sh", "-c", "test -d /Applications/1Password.app || test -d \"$HOME/Applications/1Password.app\""))
        with { Timeout = ProbeTimeout };

    internal static async Task<PrerequisitePlan> DetectOnePasswordAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        const string App = "1Password";
        var desktop = await transport.RunAsync(OnePasswordApp(target, launch: false), ct).ConfigureAwait(false);
        // Probe the same PATH chezmoi will inherit, including after the installers have run.
        var op = await transport.RunAsync(new CommandRequest("op", ["--version"]) { Timeout = ProbeTimeout }, ct).ConfigureAwait(false);
        var mac = target.Os == TargetOs.MacOS;
        var manager = mac ? Homebrew : WinGet;
        var needsInstall = !desktop.Ok || op.Failure == CliFailure.NotStarted;
        var canInstall = needsInstall && await VersionAsync(transport, mac ? ToolLocator.Brew : ["winget"], ct).ConfigureAwait(false) is not null;

        Prerequisite Missing(string name, string cask, string id)
        {
            if (!canInstall)
            {
                return new Prerequisite(name, PrerequisiteState.CantInstall, $"Needs {manager} first.", []);
            }

            var install = mac
                ? new InstallCommand($"brew install --cask {cask}", ToolLocator.Brew, ["install", "--cask", cask]) { UsesTerminal = true }
                : new InstallCommand($"winget install --id {id} {string.Join(' ', WingetFlags)}", ["winget"], ["install", "--id", id, .. WingetFlags]);
            return new Prerequisite(name, PrerequisiteState.Missing, $"Through {manager}.", [install]);
        }

        return new PrerequisitePlan([
            desktop.Ok ? Present(App, "installed") : Missing(App, "1password", "AgileBits.1Password"),
            op.Failure == CliFailure.NotStarted ? Missing(OnePasswordCli, "1password-cli", "AgileBits.1Password.CLI")
                : op.Ok && op.Stdout.TrimStart().StartsWith("2.", StringComparison.Ordinal) ? Present(OnePasswordCli, "version 2")
                : new Prerequisite(OnePasswordCli, PrerequisiteState.CantInstall, "Check that op on PATH is 1Password CLI 2.", []),
        ]);
    }
}

public sealed partial class SetupRun
{
    private bool CanGuide(TargetInfo target, SetupOptions options) =>
        !options.OnePassword && !options.Yes && host.HasTerminal && OnePassword.Supported(target);

    /// <summary>Resume a clone that stopped while rendering its config. Never clone or apply here.</summary>
    public async Task<bool> ResumeAfterOnePasswordAsync(string source, string? profile, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (!await RepoSetup.IsRepoAsync(transport, target, source, ct).ConfigureAwait(false)
            || !await SetUpOnePasswordAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        var result = profile is null
            ? await RepoSetup.ResumeInitAsync(transport, target, source, ct).ConfigureAwait(false)
            : await RepoSetup.ChooseProfileAsync(transport, target, source, profile, ct).ConfigureAwait(false);
        if (result.ProfileChoices is { } choices)
        {
            profile ??= host.Choose("The repo has profiles. Which kind of machine is this?", choices);
            if (profile is null)
            {
                host.Say("No profile selected. Initialization paused.");
                return false;
            }

            result = await RepoSetup.ChooseProfileAsync(transport, target, source, profile, ct).ConfigureAwait(false);
        }

        host.Say(result.Problem ?? "Finished initializing the repo.");
        return result.Ok;
    }

    /// <summary>Check the active CLI account before asking the user to install or sign in.</summary>
    public async Task<bool> SetUpOnePasswordAsync(CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (!host.HasTerminal || !OnePassword.Supported(target))
        {
            host.Say("Set up 1Password in a local terminal on a Mac or Windows desktop.");
            return false;
        }

        Task<PrerequisitePlan> Detect(CancellationToken token) => Prerequisites.DetectOnePasswordAsync(transport, target, token);
        var plan = await DetectAsync(target, Detect, ct).ConfigureAwait(false);
        var hasCli = plan.Items.Any(i => i.Name == Prerequisites.OnePasswordCli && i.State == PrerequisiteState.Present);
        if (hasCli && await OnePassword.HasAccessAsync(transport, ct).ConfigureAwait(false))
        {
            host.Say("1Password CLI is ready.");
            return true;
        }

        if (!plan.IsComplete)
        {
            plan = await OfferAsync(plan, "== Set up 1Password", false, Detect, ct).ConfigureAwait(false);
            if (!plan.IsComplete)
            {
                host.Say("1Password setup stopped. Check the desktop app and op on PATH, then try again.");
                return false;
            }
        }

        if (!hasCli && await OnePassword.HasAccessAsync(transport, ct).ConfigureAwait(false))
        {
            host.Say("1Password CLI is ready.");
            return true;
        }

        host.Say("Couldn't verify access. Sign in or unlock in the 1Password app. In Settings > Developer, turn on “Integrate with 1Password CLI”.");
        if (host.Confirm("Open 1Password now?"))
        {
            var opened = await transport.RunAsync(Prerequisites.OnePasswordApp(target, launch: true), ct).ConfigureAwait(false);
            if (!opened.Ok)
            {
                host.Say("Couldn't open 1Password. Open it yourself to continue.");
            }
        }

        host.Say("Approve the request in 1Password. HermitCrab checks access with op vault list and discards the output.");
        var question = "Ready to check access?";
        while (host.Confirm(question))
        {
            if (await OnePassword.HasAccessAsync(transport, ct).ConfigureAwait(false))
            {
                host.Say("1Password CLI is ready.");
                return true;
            }

            host.Say("Couldn't verify 1Password access.");
            question = "Check the account, unlock the app and confirm CLI integration. Try again?";
        }

        host.Say("1Password access wasn't verified.");
        return false;
    }
}
