using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>The native file that lists a package.</summary>
/// <param name="File">Its name in the repo (<c>Brewfile</c>, <c>Brewfile.work</c>), or "mise's config".</param>
/// <param name="Profile">The profile it's for; null when it's every machine's.</param>
/// <param name="ThisMachine">It applies to this machine: the shared file, or this machine's profile's. Another profile's
/// installs nothing here, and its packages show as "can't check here".</param>
public sealed record PackageDestination(string File, string? Profile, bool ThisMachine = true);

/// <summary>Shared repository queries and native script helpers.</summary>
public sealed partial class RepoActions(Workspace workspace)
{
    private CheckContext Context => workspace.Context;

    public TargetOs TargetOs => Context.Target.Os;

    // The source file chezmoi writes ~/.config/mise/config.toml from: dot_config/mise/config.toml, a .tmpl, private_….
    internal async Task<string?> MiseConfigSourceAsync(CancellationToken ct)
    {
        var target = BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target);
        var run = await ToolLocator.RunAsync(Context.Transport, ToolLocator.Chezmoi(Context.Target),
            exe => new CommandRequest(exe, ["--source", Context.SourceDirectory, "--no-tty", "source-path", target]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
        return run.Ok && run.Stdout.Trim() is { Length: > 0 } path ? path : null;
    }

    // A porcelain line is "XY path", with the path in quotes if it has spaces.
    internal static bool IsFleetFile(string line) =>
        line.Contains($" {FleetFile.DirectoryName}/", StringComparison.Ordinal) || line.Contains($" \"{FleetFile.DirectoryName}/", StringComparison.Ordinal);

    public PackageSearch NewPackageSearch() => PackageSearch.For(workspace);

    /// <summary>What finds a package's counterpart on the other OS, sharing <paramref name="search"/>'s Homebrew index
    /// when it has one (<see cref="PackagePairing.For"/>).</summary>
    public IPackagePairs NewPackagePairing(PackageSearch? search = null) => PackagePairing.For(workspace, search);

    /// <summary>The OS <paramref name="package"/> is for when it isn't this machine's: <c>Windows</c> for a WinGet
    /// package off Windows, <c>macOS</c> for a cask or an App Store app off a Mac, <c>macOS and Linux</c> for a formula
    /// on Windows; null when it installs here.</summary>
    public string? OtherOs(PackageRef package) => OtherOs(package, TargetOs);

    private static string? OtherOs(PackageRef package, TargetOs os) => package.Kind switch
    {
        PackageSourceKind.Winget when os != TargetOs.Windows => "Windows",
        PackageSourceKind.BrewCask or PackageSourceKind.MasApp when os != TargetOs.MacOS => "macOS",
        PackageSourceKind.BrewFormula when os == TargetOs.Windows => "macOS and Linux",
        _ => null,
    };

    /// <summary>Why <paramref name="package"/> can't go in <paramref name="destination"/> because the repo lists it
    /// already, or null when it can: the shared file is every machine's, so a package there is refused everywhere, and
    /// one in profiles' files is refused for those profiles and the shared file, but can go in another profile's too
    /// (the catalog makes it one item for each profile that lists it).</summary>
    public string? AlreadyListed(PackageHit package, PackageDestination destination)
    {
        if (PackageSearch.Listing(workspace.AllItems, package) is not { } listed)
        {
            return null;
        }

        // No profiles means the shared file lists it (with or without a profile's file too): it's every machine's already.
        if (destination.Profile is { } profile && listed.Item.Profiles.Count > 0)
        {
            return listed.Item.Profiles.Contains(profile, StringComparer.Ordinal) ? $"{package.Id} is already in {destination.File}." : null;
        }

        return $"{package.Id} is already in {PackageSearch.ListedIn(listed)}.";
    }

    // The Python install manager's ids in WinGet: the Store's, and winget's own. Both are its MSIX package.
    private static readonly string[] PythonInstallManagerMsix = ["9NQ7512CXL7T", "Python.PythonInstallManager"];

    /// <summary>Why a WinGet package a search found can't be a unit of the WinGet configuration, or null when it can.
    /// One failing unit fails the whole <c>winget configure</c>, on every machine: the units after it still apply (seen
    /// with winget 1.30, December 2026), but the run exits with an error, so its chezmoi script fails and runs again on
    /// every apply. What's known to fail there is refused, saying how to add it instead:
    /// <list type="bullet">
    /// <item>a tool whose own script installs it (<see cref="InstallTool.WingetByScript"/>: mise, whose VC++ dependency
    /// fails inside <c>winget configure</c>);</item>
    /// <item>Python's install manager as WinGet has it, an MSIX package, which installs only while someone is signed in
    /// at the desktop (the Python toolchain installs it from python.org's MSI instead);</item>
    /// <item>anything from the Microsoft Store, whose apps are mostly MSIX too;</item>
    /// <item>anything from another source, since the configuration installs from <c>winget</c>'s.</item>
    /// </list></summary>
    public static string? WingetRefusal(PackageRef package)
    {
        if (package.Kind != PackageSourceKind.Winget)
        {
            return null;
        }

        var id = package.Id;
        if (RuntimeCatalog.Tools.Values.FirstOrDefault(t => t.WingetByScript && string.Equals(t.Winget, id, StringComparison.OrdinalIgnoreCase)) is { } tool)
        {
            return $"{id} isn't put in the WinGet configuration: inside winget configure its dependencies fail to install. Add a tool from {tool.Name}'s own results instead, and its script installs {tool.Name} with a plain winget install.";
        }

        if (PythonInstallManagerMsix.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            return $"{id} is the Python install manager, an MSIX package: it installs only while someone is signed in at the desktop, and failing would stop the whole WinGet configuration. Add Python as a toolchain installed by the official installer instead, which installs the install manager from python.org's MSI.";
        }

        if (string.Equals(package.Channel, "msstore", StringComparison.OrdinalIgnoreCase))
        {
            return $"{id} comes from the Microsoft Store, whose apps are mostly MSIX packages: those install only while someone is signed in at the desktop, and failing would stop the whole WinGet configuration. Install it from the Store, or add it as a manual step.";
        }

        // The configuration installs from the winget source; an id only another source has wouldn't be found there.
        return !package.FromOtherWingetSource
            ? null
            : $"{id} comes from the {package.Channel} source, but the WinGet configuration installs from winget's, where {id} wouldn't be found, and failing would stop the whole configuration. Install it with winget install --source {package.Channel}, or add it as a manual step.";
    }

    /// <summary>What adding <paramref name="package"/> writes, as its file has it: <c>brew "ripgrep"</c>,
    /// <c>cask "firefox"</c>, <c>mas "Xcode", id: 497799835</c>, <c>ripgrep = "latest"</c>, or a WinGet package's id and
    /// the source it's written with.</summary>
    public static string PackageEntry(PackageRef package, string? version = null) => package.Kind switch
    {
        PackageSourceKind.BrewFormula or PackageSourceKind.BrewCask or PackageSourceKind.MasApp =>
            $"{package.BrewfileWord} \"{package.Id}\"{package.BrewfileOptions}",
        PackageSourceKind.Winget => $"{package.Id} (from winget)",
        _ => $"{package.Id} = \"{(string.IsNullOrWhiteSpace(version) ? "latest" : version.Trim())}\"",
    };

    private const string MiseConfigName = "mise's config";

    // Windows cleanup's saved choices must stay out of the home directory on apply.
    private async Task IgnoreAsync(string name, List<(string, string)> writes, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, ".chezmoiignore", Context.Target);
        var text = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) ?? "";
        if (!text.Split('\n').Any(l => l.Trim() == name))
        {
            writes.Add((path, (text.Length == 0 || text.EndsWith('\n') ? text : text + "\n") + name + "\n"));
        }
    }

    /// <summary>A chezmoi script that runs <paramref name="command"/> on <paramref name="os"/> and renders empty, which
    /// chezmoi skips, everywhere else. chezmoi starts a <c>.ps1</c> with Windows PowerShell, so it hands itself to
    /// <c>pwsh</c> when that's installed, the same preference the setting's check has.</summary>
    internal static string SetScript(string command, TargetOs os)
    {
        // The script is a template, and a command may hold braces of its own.
        command = command.Replace("{{", "{{ \"{{\" }}", StringComparison.Ordinal);
        return RepoSetup.Lf(os == TargetOs.Windows
            ? $$$"""
                {{ if eq .chezmoi.os "windows" -}}
                $ErrorActionPreference = 'Stop'
                if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
                    & pwsh -NoProfile -File $PSCommandPath
                    exit $LASTEXITCODE
                }
                {{{command}}}
                exit $LASTEXITCODE
                {{ end -}}

                """
            : $$$"""
                {{ if eq .chezmoi.os "{{{(os == TargetOs.MacOS ? "darwin" : "linux")}}}" -}}
                #!/bin/sh
                set -e
                {{{command}}}
                {{ end -}}

                """);
    }
}
