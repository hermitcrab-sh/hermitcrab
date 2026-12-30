<#
End-to-end test of `hermitcrab setup` on a CLEAN Windows VM: the OS, WinGet and PowerShell 7. It installs for real
(git, chezmoi, jq, mise, fnm, the .NET SDK, rustup, the Python install manager, Node and Python), so run it only on a
throwaway VM, never on a machine you use. The Windows counterpart of clean-vm-setup.sh.

What it does:
  1. Builds HermitCrab from HERMITCRAB_SOURCE, or from a tarball of HERMITCRAB_REF, with the .NET SDK on PATH or, when
     there's none, one dotnet-install.ps1 puts in a temp directory.
  2. Use a disposable local source with git, chezmoi and WinGet already installed.
  3. Generate the profile, review and assign it, then run setup against that local directory.
  4. Asserts: setup exited 0; `hermitcrab status --json` has nothing drifted, missing or failed; the setting that needs
     jq ran; the selected toolchains installed; each toolchain is ok; the manual step is still manual; and `hermitcrab validate`
     refuses Node through the official installer on Windows with a spec error that says so.

WinGet: Windows Server has none until App Installer is installed. Microsoft's way where there's no Store:
  Install-PSResource Microsoft.WinGet.Client -TrustRepository; Repair-WinGetPackageManager -AllUsers -Latest
HermitCrab itself only reports it missing.

Env:   HERMITCRAB_REF, HERMITCRAB_SOURCE, HERMITCRAB_E2E_REPO as for clean-vm-setup.sh
Usage: pwsh tests/e2e/clean-vm-setup.ps1
       pwsh tests/e2e/clean-vm-setup.ps1 -PrintFixture DIR
#>
param([string]$PrintFixture)
$ErrorActionPreference = 'Continue'
$here = $PSScriptRoot

# The test repo: a WinGet configuration with the tools the toolchains need, and one toolchain of each kind Windows has.
function Write-Fixture([string]$dir) {
    New-Item -ItemType Directory -Force "$dir\.hermitcrab\settings" | Out-Null
    Set-Content "$dir\.hermitcrab\settings\check.ps1" 'if (Test-Path "$HOME\.hermitcrab-e2e-setting") { exit 0 } else { exit 1 }'
    Set-Content "$dir\.hermitcrab\settings\apply.ps1" @'
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
jq -n --arg v set '$v' | Set-Content "$HOME\.hermitcrab-e2e-setting"
if ($LASTEXITCODE -ne 0) { exit 1 }
'@
    Set-Content "$dir\hermitcrab.yaml" @'
groups:
  base:
    cli: [jq]
    manual: {sign-in: Sign in}
    settings:
      windows:
        a-setting: {check: .hermitcrab/settings/check.ps1, apply: .hermitcrab/settings/apply.ps1}
    toolchains:
      dotnet: {via: official, versions: ["9"]}
      python: {via: official, versions: ["3.13"]}
      node: {via: fnm, versions: ["22", "24"], default: "24"}
      rust: {via: official, versions: [stable]}
      go: {via: mise, versions: ["1.24"]}
profiles: {e2e: {includes: [base]}}
'@
}

if ($PrintFixture) {
    Write-Fixture $PrintFixture
    "Wrote the fixture to $PrintFixture. Set HERMITCRAB_E2E_REPO to this directory."
    exit 0
}

if (-not $IsWindows) { "SKIP: this is the Windows test; clean-vm-setup.sh is macOS's and Linux's"; exit 0 }

$work = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-e2e-$PID"
New-Item -ItemType Directory -Force $work | Out-Null
$script:failures = 0
function Check([string]$description, [scriptblock]$condition) {
    if (& $condition) { "ok    $description" } else { "FAIL  $description"; $script:failures++ }
}
# A new process's PATH: installers write it to the registry, so read it back as a new shell would.
function Update-Path {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User') `
        + ";$env:LOCALAPPDATA\Microsoft\WindowsApps;$env:LOCALAPPDATA\Microsoft\WinGet\Links"
}

"== Building HermitCrab"
if ($env:HERMITCRAB_SOURCE) {
    $src = $env:HERMITCRAB_SOURCE
} else {
    $ref = if ($env:HERMITCRAB_REF) { $env:HERMITCRAB_REF } else { 'main' }
    Invoke-WebRequest "https://github.com/hermitcrab-sh/hermitcrab/archive/$ref.zip" -OutFile "$work\hermitcrab.zip"
    Expand-Archive "$work\hermitcrab.zip" "$work\src-zip"
    $src = (Get-ChildItem "$work\src-zip" -Directory | Select-Object -First 1).FullName
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
# HermitCrab targets net10.0, so an older SDK on PATH isn't enough. One this script installs is run by its full path
# and never put on PATH, or the .NET toolchain's overlap check would find it as a second install; DOTNET_ROOT is set
# so hermitcrab.exe finds its runtime there.
$script:dotnet = 'dotnet'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue) -or -not ((dotnet --list-sdks) -match '^10\.')) {
    Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile "$work\dotnet-install.ps1"
    & "$work\dotnet-install.ps1" -Channel 10.0 -InstallDir "$work\dotnet" *> "$work\dotnet-install.log"
    $script:dotnet = "$work\dotnet\dotnet.exe"
    $env:DOTNET_ROOT = "$work\dotnet"
}
# Framework-dependent, not the Native AOT binary the release ships: AOT links with the Visual C++ build tools, which a
# clean Windows box doesn't have.
& $script:dotnet publish "$src\src\HermitCrab.Cli" -c Release -p:PublishAot=false -o "$work\bin" *> "$work\build.log"
if ($LASTEXITCODE -ne 0) { Get-Content "$work\build.log" -Tail 40; "FAIL: build"; exit 1 }
$hc = "$work\bin\hermitcrab.exe"
# This script runs under PowerShell 7, which on a clean VM may be a portable copy that isn't on PATH. Then chezmoi runs
# HermitCrab's .ps1 scripts with Windows PowerShell 5.1, which would inherit PowerShell 7's module path through
# hermitcrab and chezmoi, load PowerShell 7's Microsoft.PowerShell.Utility and lose Get-FileHash. A user's own shell
# doesn't pass that on, so HermitCrab runs with the machine's module path.
function Invoke-Hc {
    $saved = $env:PSModulePath
    $env:PSModulePath = [Environment]::GetEnvironmentVariable('PSModulePath', 'Machine')
    try { & $hc @args } finally { $env:PSModulePath = $saved }
}
if (-not (Test-Path $hc)) { "FAIL: no hermitcrab.exe in $work\bin"; exit 1 }

$repo = $env:HERMITCRAB_E2E_REPO
if (-not $repo) {
    Invoke-Hc setup --yes --source "$work\not-a-repo" *>&1 | Tee-Object "$work\prereqs.log"
    $code = $LASTEXITCODE
    Check "a missing source is refused before setup" { $code -eq 2 }
    $repo = "$work\fixture"
    Write-Fixture $repo
}
$repo = (Resolve-Path $repo -ErrorAction Stop).Path
Invoke-Hc generate e2e --source $repo --write
if ($LASTEXITCODE -ne 0) { throw "generation failed" }
$review = Invoke-Hc assign e2e --source $repo | Out-String
if ($LASTEXITCODE -ne 0 -or $review -notmatch 'Repeat with --save ([0-9a-f]+)') { throw $review }
Invoke-Hc assign e2e --source $repo --save $Matches[1]
if ($LASTEXITCODE -ne 0) { throw "assignment failed" }
Invoke-Hc setup --source $repo --profile e2e --yes *>&1 | Tee-Object "$work\setup.log"
$code = $LASTEXITCODE
$setupCode = $code
Check "setup said what it installed or found" { Select-String -Quiet 'Profile e2e:' "$work\setup.log" }

Update-Path
Check "WinGet is here" { Get-Command winget -ErrorAction SilentlyContinue }
Check "chezmoi is installed" { Get-Command chezmoi -ErrorAction SilentlyContinue }
Check "git is installed" { Get-Command git -ErrorAction SilentlyContinue }
Check "the setting that needs jq ran, so packages installed first" { Test-Path "$HOME\.hermitcrab-e2e-setting" }
Check "mise installed Go" { & mise which go *> $null; $LASTEXITCODE -eq 0 }
Check "mise came from its own script's winget install, not the configuration" {
    (Select-String -Quiet 'jdx.mise' "$work\setup.log") -and -not (Select-String -Quiet 'WinGetPackage \[jdx.mise\]' "$work\setup.log")
}

Invoke-Hc status --source $repo *>&1 | Tee-Object "$work\status.txt"
$json = (Invoke-Hc status --source $repo --json 2> "$work\status.err") -join "`n"
Set-Content "$work\status.json" $json
$items = @(($json | ConvertFrom-Json).items)
if (-not $items) { $items = @($json | ConvertFrom-Json) }
function StateOf([string]$id) { ($items | Where-Object id -eq $id | Select-Object -First 1).state }
# The install manager's MSI needs an administrator once. The script installs it when this session is elevated, or asks
# through UAC at a console; anywhere else it prints an administrator's commands and leaves Python missing, waiting on
# an administrator, which setup doesn't count against its exit code. The same test the script makes:
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$console = ($identity.Groups.Value -contains 'S-1-5-4') -and -not ($env:SSH_CONNECTION -or $env:SSH_CLIENT -or $env:SSH_TTY) `
    -and (Get-Process -Id $PID).SessionId -ne 0 -and [Environment]::UserInteractive
$pythonHere = $elevated -or $console
Check "setup exits 0: everything but the manual step$(if (-not $pythonHere) { ' and Python, waiting on an administrator,' }) is set up (was $setupCode)" { $setupCode -eq 0 }
if (-not $pythonHere) {
    Check "setup's summary names Python as needing an administrator, with the commands" {
        (Select-String -Quiet 'administrator' "$work\setup.log") -and (Select-String -Quiet 'msiexec' "$work\setup.log")
    }
}
Check "status --json has nothing drifted, missing or failed$(if (-not $pythonHere) { ' but Python' })" {
    -not ($items | Where-Object { $_.state -in 'drifted', 'missing', 'check-failed' -and ($pythonHere -or $_.id -ne 'toolchains.python.3.13') })
}
Check "the manual step is still manual" { (StateOf 'manual.sign-in') -eq 'manual' }
foreach ($id in 'toolchains.dotnet.9', 'toolchains.node.22', 'toolchains.node.24', 'toolchains.rust.stable', 'toolchains.go.1.24') {
    $state = StateOf $id
    Check "toolchain $id is ok (is $state)" { $state -eq 'ok' }
}
$python = $items | Where-Object id -eq 'toolchains.python.3.13' | Select-Object -First 1
if ($pythonHere) {
    Check "toolchain python is ok (is $($python.state))" { $python.state -eq 'ok' }
    Check "py runs Python 3.13" { (& 'C:\Program Files\PyManager\py.exe' -V:3.13 -V 2>&1) -match '^Python 3\.13' }
} else {
    Check "unelevated, python is missing and says an administrator installs the MSI (is $($python.state))" {
        $python.state -eq 'missing' -and $python.summary -match 'administrator'
    }
}

"== Node through the official installer isn't offered on Windows"
New-Item -ItemType Directory -Force "$work\node-official" | Out-Null
Set-Content "$work\node-official\hermitcrab.yaml" @'
groups: {tools: {toolchains: {node: {via: official, versions: ["24"]}}}}
profiles: {e2e: {includes: [tools]}}
'@
Invoke-Hc validate "$work\node-official\hermitcrab.yaml" *>&1 | Tee-Object "$work\validate.log"
$code = $LASTEXITCODE
Check "validate refuses it (exit $code)" { $code -ne 0 }
Check "the error says it isn't offered on Windows" { Select-String -Quiet "unavailable on Windows" "$work\validate.log" }

""
"Logs and the status are in $work."
if ($script:failures -eq 0) { "PASS" } else { "$($script:failures) check(s) failed."; exit 1 }
