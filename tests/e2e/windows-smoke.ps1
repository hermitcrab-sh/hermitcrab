#!/usr/bin/env pwsh
# End-to-end smoke test: the real `hermitcrab` CLI against real chezmoi and real WinGet, on this Windows box.
#
# Everything happens in a throwaway home: USERPROFILE and HOME point at a temp folder, which chezmoi and
# HermitCrab both follow, so chezmoi's source, its state and the dotfiles it writes all live there. Your real
# profile and dotfiles are never read or written. The install script is harmless: it mentions
# `winget configure` only inside a Write-Output string, so the fixer finds it but nothing is installed.
# `winget configure test` and `winget export` do run for real; they only read.
#
# Needs: Windows with PowerShell 7, chezmoi, winget, Git.Git installed through winget, and the .NET 10 SDK (not with
# -Exe).
# The first run can take several minutes while winget downloads its configuration module.
# Usage: pwsh tests/e2e/windows-smoke.ps1 [-Exe <path to hermitcrab.exe>]
# With -Exe it runs that binary (a Native AOT publish, docs/windows.md) instead of building and running the Debug dll.
#Requires -Version 7
param([string] $Exe)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$tools = @('chezmoi', 'winget') + $(if ($Exe) { @() } else { @('dotnet') })
foreach ($tool in $tools) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { "SKIP: $tool isn't installed"; exit 0 }
}

$work = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-e2e-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$home_ = Join-Path $work 'home'
$src = Join-Path $home_ '.local\share\chezmoi'
New-Item -ItemType Directory -Force -Path (Join-Path $src '.hermitcrab\settings') | Out-Null

# A file with LF line endings and no BOM, as chezmoi writes it.
function Write-Text($path, $text) { [IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false)) }

$missing = 'jqlang.jq'
Write-Text (Join-Path $src 'dot_testrc') "export EDITOR=vim`n"
Write-Text (Join-Path $src '.hermitcrab\settings\apply.ps1') 'New-Item -ItemType File -Force -Path (Join-Path $env:USERPROFILE "caps-done") | Out-Null'
Write-Text (Join-Path $src '.hermitcrab\settings\check.ps1') 'if (Test-Path (Join-Path $env:USERPROFILE "caps-done")) { exit 0 } else { exit 1 }'
Write-Text (Join-Path $src 'hermitcrab.yaml') @'
groups:
  base:
    cli: [git, jq]
    dotfiles: [.testrc]
    settings:
      windows:
        caps-to-escape: {check: .hermitcrab/settings/check.ps1, apply: .hermitcrab/settings/apply.ps1}
    manual: {signin: Sign in}
profiles: {test: {includes: [base]}}
'@

$saved = @{ USERPROFILE = $env:USERPROFILE; HOME = $env:HOME }
$failures = 0
try {
    $env:USERPROFILE = $home_
    $env:HOME = $home_

    Copy-Item (Join-Path $src 'dot_testrc') (Join-Path $home_ '.testrc')
    New-Item -ItemType File (Join-Path $home_ 'caps-done') | Out-Null

    if ($Exe) {
        $hc = @((Resolve-Path $Exe).Path)
    }
    else {
        & dotnet build (Join-Path $repo 'src\HermitCrab.Cli') -c Debug -nologo -v q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'build failed' }
        $hc = @('dotnet', (Join-Path $repo 'src\HermitCrab.Cli\bin\Debug\net10.0\hermitcrab.dll'))
    }
    $hcArgs = @($hc | Select-Object -Skip 1)

    # Every run gets an empty, redirected stdin: like a script, never a terminal.
    function Run { $script:out = ($null | & $hc[0] @hcArgs @args --source $src 2>&1 | Out-String); $script:code = $LASTEXITCODE }
    function Check($description, [scriptblock] $condition) {
        if (& $condition) { "ok    $description" }
        else { "FAIL  $description"; ($script:out -split "`n" | ForEach-Object { "      | $_" }); $script:failures++ }
    }

    Run generate test --write
    if ($code -ne 0) { throw $out }
    Run assign test
    if ($code -ne 0 -or $out -notmatch 'Repeat with --save ([0-9a-f]+)') { throw $out }
    Run assign test --save $Matches[1]
    if ($code -ne 0) { throw $out }

    Run status
    Check 'status: exit 1 while a package is missing' { $code -eq 1 }
    Check "status: $missing is missing (WinGet)" { $out -match 'Missing \(1\)' -and $out -match [regex]::Escape($missing) }
    Check 'status: Git.Git, the setting and the dotfile are ok' { $out -match 'Ok \(3\)' }
    Check 'status: the manual step waits on a person' { $out -match 'Manual \(1\)' }

    Write-Text (Join-Path $home_ '.testrc') "export EDITOR=nano`n"
    Remove-Item (Join-Path $home_ 'caps-done')
    Run status
    Check 'drift: the edited dotfile and the undone setting are drifted' { $out -match 'Drifted \(2\)' }

    Run fix --all --dry-run
    Check 'dry run: shows the profile without running checks' { $code -eq 0 -and $out -match 'No check commands' }
    Check 'dry run: changes nothing' {
        (Get-Content -Raw (Join-Path $home_ '.testrc')) -eq "export EDITOR=nano`n" -and -not (Test-Path (Join-Path $home_ 'caps-done'))
    }

    Run fix --all
    Check 'no terminal, no --yes: refuses' { $code -eq 1 -and $out -match 'Nothing changed\.' }

    Run fix dotfiles..testrc caps-to-escape --yes
    Check 'fix: unattended drift is protected' { $code -eq 1 -and (Get-Content (Join-Path $home_ '.testrc')) -match 'nano' }
    Remove-Item (Join-Path $home_ '.testrc')
    Run fix dotfiles..testrc caps-to-escape --yes
    Check 'fix: exit 0 when everything fixed checks ok' { $code -eq 0 }
    Check 'fix: restored the missing dotfile' { (Get-Content -Raw (Join-Path $home_ '.testrc')) -eq "export EDITOR=vim`n" }
    Check 'fix: re-ran the unchanged PowerShell setting script' { Test-Path (Join-Path $home_ 'caps-done') }

    Run status
    Check 'after: only the missing package is left to fix' { $out -match 'Missing \(1\)' -and $out -notmatch 'Drifted' }
    Check 'after: the fleet file recorded the results' {
        Select-String -Quiet -Pattern 'testrc: ok' -Path (Join-Path $src 'fleet\*.yaml')
    }

    Remove-Item (Join-Path $src '.chezmoiignore')
    Run status --json
    Check 'missing selector refuses stale generation' { $code -eq 2 -and $out -match 'generate' }
}
finally {
    $env:USERPROFILE = $saved.USERPROFILE
    $env:HOME = $saved.HOME
    Remove-Item -Recurse -Force -Path $work -ErrorAction SilentlyContinue
}

''
if ($failures -eq 0) { 'e2e: all checks passed' } else { "e2e: $failures check(s) failed"; exit 1 }
