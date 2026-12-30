using System.Text;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>How a setup step went.</summary>
/// <param name="Problem">Why it stopped, in the tool's words; null when it worked.</param>
/// <param name="Summary">What was done, for a person.</param>
public sealed record SetupResult(string? Problem, string? Summary = null)
{
    public bool Ok => Problem is null;
}

/// <summary>Locate the spec repo and provide native files for profile generation.</summary>
public static class RepoSetup
{
    // WinGet lists these on a clean Windows, but nobody chose them: they come with Windows, or are installed as other apps'
    // dependencies. Status leaves them out of unlisted packages. In a repo they're checked like any other package.
    // An id ending in a dot is a family, whatever its version. Only these: Visual C++ redistributables (Microsoft.VCRedist),
    // .NET, PowerShell and Windows Terminal are installed on purpose.
    private static readonly (string Id, string Why)[] WindowsParts =
    [
        ("Microsoft.VCLibs.", "the C++ runtime Store apps are built on, installed with them"),
        ("Microsoft.WindowsAppRuntime.", "the Windows App SDK's runtime, installed with the apps that use it"),
        ("Microsoft.UI.Xaml.", "WinUI's framework, installed with the apps that use it"),
        ("Microsoft.AppInstaller", "App Installer, which is WinGet itself, comes with Windows"),
        ("Microsoft.Edge", "comes with Windows"),
        ("Microsoft.EdgeWebView2Runtime", "comes with Windows, and apps install it when it isn't there"),
    ];

    /// <summary>Where chezmoi keeps its source on this machine (<c>chezmoi source-path</c>), whether or not anything is
    /// there yet; null when chezmoi can't say.</summary>
    public static async Task<string?> SourceDirectoryAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        var found = await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
            exe => new CommandRequest(exe, ["--no-tty", "source-path"]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
        return found.Ok && found.Stdout.Trim() is { Length: > 0 } path ? path : null;
    }

    /// <summary>Whether <paramref name="sourceDirectory"/> is already a git repo.</summary>
    public static async Task<bool> IsRepoAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default) =>
        await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, ".git/HEAD", target), ct).ConfigureAwait(false) is not null;

    /// <summary>A repo as it's safe to show: a URL's user name and password (a token pasted into it) left out.</summary>
    internal static string Shown(string repo) =>
        Uri.TryCreate(repo, UriKind.Absolute, out var uri) && uri.UserInfo.Length > 0
            ? new UriBuilder(uri) { UserName = "", Password = "" }.Uri.ToString()
            : repo;

    /// <summary>Whether WinGet lists this package as part of Windows or another app's runtime.</summary>
    public static bool IsPartOfWindows(string id) => WindowsParts.Any(p => p.Id.EndsWith('.')
        ? id.StartsWith(p.Id, StringComparison.OrdinalIgnoreCase)
        : string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase));

    /// <summary><paramref name="text"/> with LF line endings, for a file HermitCrab writes into the spec repo from its
    /// own templates. They're raw string literals, which take the line endings of the source they were built from (CRLF
    /// on a Windows checkout), and a Mac or Linux can't run a <c>#!/bin/sh</c> script with a carriage return in it.</summary>
    internal static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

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

    /// <summary>Where the package scripts go: before_, so in a whole apply Homebrew or WinGet installs mise, fnm and the apps
    /// before chezmoi writes a file or runs any other script (<see cref="ScriptOrder"/>).</summary>
    public const string PackageScriptName = ".chezmoiscripts/run_onchange_before_install-packages";

    // run_onchange_: chezmoi re-runs it when the hash in its comment changes, which is what a package fix relies on.
    // brew may not be on the PATH chezmoi was started with (Homebrew's installer doesn't change the profile), so its
    // places go on it, as for mise.
    // The shared file, then this machine's profile's when there is one, each only when the repo has it (stat): a
    // profile's file needs no shared one beside it, and with neither the script does nothing and succeeds. Each file's
    // hash is in the script, so a change to either, or either appearing, runs it again. `and` stops at a machine with no
    // profile, before `.profile` would be an error. Both run even when the first fails, and either failing fails the
    // script: chezmoi records a script that exits 0 as done, and a run_onchange_ one wouldn't run again until a file
    // changed.
    internal const string BrewScript = """
        {{ if ne .chezmoi.os "windows" -}}
        #!/bin/sh
        command -v brew >/dev/null 2>&1 || PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        status=0
        {{ if stat (joinPath .chezmoi.sourceDir "Brewfile") -}}
        # Runs again whenever the Brewfile changes: {{ include "Brewfile" | sha256sum }}
        brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile" --no-upgrade || status=1
        {{ end -}}
        {{ if and (hasKey . "profile") (stat (joinPath .chezmoi.sourceDir (printf "Brewfile.%s" .profile))) -}}
        # And this machine's profile, {{ .profile }}: {{ include (printf "Brewfile.%s" .profile) | sha256sum }}
        brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile.{{ .profile }}" --no-upgrade || status=1
        {{ end -}}
        exit $status
        {{ end -}}

        """;

    internal const string WingetScript = """
        {{ if eq .chezmoi.os "windows" -}}
        $failed = $false
        {{ if stat (joinPath .chezmoi.sourceDir "configuration.dsc.yaml") -}}
        # Runs again whenever the configuration changes: {{ include "configuration.dsc.yaml" | sha256sum }}
        winget configure -f "{{ .chezmoi.sourceDir }}\configuration.dsc.yaml" --accept-configuration-agreements
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        {{ end -}}
        {{ if and (hasKey . "profile") (stat (joinPath .chezmoi.sourceDir (printf "configuration.%s.dsc.yaml" .profile))) -}}
        # And this machine's profile, {{ .profile }}: {{ include (printf "configuration.%s.dsc.yaml" .profile) | sha256sum }}
        winget configure -f "{{ .chezmoi.sourceDir }}\configuration.{{ .profile }}.dsc.yaml" --accept-configuration-agreements
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        {{ end -}}
        if ($failed) { exit 1 }
        {{ end -}}

        """;

    /// <summary>Where the mise install scripts go: after_, so in a whole apply mise reads the config chezmoi has just written.</summary>
    internal const string MiseScriptName = ".chezmoiscripts/run_onchange_after_install-mise-tools";

    // mise's config is a dotfile, so its name in the source carries chezmoi's attributes, and `include` needs that
    // name. These are the ones `chezmoi add` gives it (private_ when ~/.config or the file isn't readable by others,
    // .tmpl when added as a template). With none of them in the source, the script renders empty and chezmoi skips it.
    // A template's hash is of what it renders here, so a profile's change to it runs the script again too.
    private const string MiseConfigSource = """
        {{- $config := "" -}}
        {{- range $dir := list "dot_config" "private_dot_config" -}}
        {{- range $mise := list "mise" "private_mise" -}}
        {{- range $file := list "config.toml" "config.toml.tmpl" "private_config.toml" "private_config.toml.tmpl" -}}
        {{- $path := joinPath $dir $mise $file -}}
        {{- if and (not $config) (stat (joinPath $.chezmoi.sourceDir $path)) -}}{{- $config = $path -}}{{- end -}}
        {{- end -}}{{- end -}}{{- end -}}
        """;

    private const string MiseConfigHash =
        """{{ if hasSuffix ".tmpl" $config }}{{ includeTemplate $config $ | sha256sum }}{{ else }}{{ include $config | sha256sum }}{{ end }}""";

    // mise may not be on the PATH chezmoi was started with (an SSH login's lacks ~/.local/bin), so its usual places
    // go on it, as HermitCrab's own check looks there. The command stays `mise install`, which is what the fixer finds.
    internal const string MiseScript = $$$"""
        {{ if ne .chezmoi.os "windows" -}}
        {{{MiseConfigSource}}}
        {{ if $config -}}
        #!/bin/sh
        # Runs again whenever mise's config changes: {{{MiseConfigHash}}}
        command -v mise >/dev/null 2>&1 || PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        exec mise install
        {{ end -}}
        {{ end -}}

        """;

    // chezmoi starts a .ps1 with Windows PowerShell, so it hands itself to pwsh when that's installed, as a setting's
    // script does (RepoActions.SetScript). mise itself isn't in the WinGet configuration (InstallTool.WingetByScript), so
    // the script installs it with a plain winget install when it isn't here. It looks in ~\.local\bin, WinGet's Links
    // folder and the PATH in the registry (WindowsScriptPath) before installing and again after. winget's exit code
    // decides nothing while mise is then found: a second run's winget says it's installed already and fails. Only when
    // mise still isn't found does a real winget failure fail with its own code.
    internal const string MiseWindowsBootstrap = $$$"""
        $ErrorActionPreference = 'Stop'
        if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
            & pwsh -NoProfile -File $PSCommandPath
            exit $LASTEXITCODE
        }
        {{{WindowsScriptPath.Function}}}
        if (-not (Get-Command mise -ErrorAction SilentlyContinue)) { Add-RegistryPath "$HOME\.local\bin", "$env:LOCALAPPDATA\Microsoft\WinGet\Links" }
        if (-not (Get-Command mise -ErrorAction SilentlyContinue)) {
            winget install --id jdx.mise -e --source winget --accept-package-agreements --accept-source-agreements
            $winget = $LASTEXITCODE
            Add-RegistryPath
            if (-not (Get-Command mise -ErrorAction SilentlyContinue)) {
                # 0x8A150061 and 0x8A15002B: installed already, and nothing newer to install.
                if ($winget -notin 0, -1978335135, -1978335189) { exit $winget }
                [Console]::Error.WriteLine("WinGet says mise is installed, but mise.exe isn't in any folder on PATH, with the registry's Machine and User PATH read again. It looked in:")
                foreach ($dir in $env:PATH -split ';') { [Console]::Error.WriteLine("  $dir") }
                exit 1
            }
        }
        """;

    internal const string MiseWindowsScript = $$$"""
        {{ if eq .chezmoi.os "windows" -}}
        {{{MiseConfigSource}}}
        {{ if $config -}}
        # Runs again whenever mise's config changes: {{{MiseConfigHash}}}
        {{{MiseWindowsBootstrap}}}
        mise install
        exit $LASTEXITCODE
        {{ end -}}
        {{ end -}}

        """;
}
