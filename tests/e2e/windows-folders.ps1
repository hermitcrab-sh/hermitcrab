#!/usr/bin/env pwsh
# End-to-end: `folder` items on a real Windows account, through the real `hermitcrab` CLI and real chezmoi.
#
# THIS MOVES THE ACCOUNT'S REAL DOCUMENTS AND DOWNLOADS FOLDERS (to C:\HermitCrabE2E\…) and puts them back at the end.
# Known folders live in the account's own registry hive, so no throwaway home can stand in for them: run it only on a
# throwaway VM. It refuses to run without HERMITCRAB_E2E_MOVES_FOLDERS=1.
#
# Verify status, separate approval for moves, generated scripts, shell junctions and the manual Dropbox path.
# Needs: Windows with PowerShell 7, chezmoi and the .NET 10 SDK.
# Usage: $env:HERMITCRAB_E2E_MOVES_FOLDERS = '1'; pwsh tests/e2e/windows-folders.ps1
#Requires -Version 7
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if ($env:HERMITCRAB_E2E_MOVES_FOLDERS -ne '1') { "SKIP: this moves the account's real folders; set HERMITCRAB_E2E_MOVES_FOLDERS=1 on a throwaway VM"; exit 0 }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
foreach ($tool in 'chezmoi', 'dotnet') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { "SKIP: $tool isn't installed"; exit 0 }
}

$root = 'C:\HermitCrabE2E'
$work = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-folders-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$src = Join-Path $work 'source'
$homeDocuments = Join-Path $env:USERPROFILE 'Documents'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders'
$downloadsValue = '{374DE290-123F-4565-9164-39C4925E467B}'
# Dropbox's info.json is the account's own if Dropbox is set up here: it's kept aside and put back, never deleted.
$dropboxDir = Join-Path $env:LOCALAPPDATA 'Dropbox'
$dropboxInfo = Join-Path $dropboxDir 'info.json'
$dropboxSaved = "$dropboxInfo.hermitcrab-e2e"
$hadDropboxDir = Test-Path -LiteralPath $dropboxDir
if (Test-Path -LiteralPath $dropboxInfo) { Move-Item -LiteralPath $dropboxInfo -Destination $dropboxSaved -Force }
New-Item -ItemType Directory -Force -Path $src | Out-Null

function Write-Text($path, $text) {
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    [IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false))
}
function Recorded($value) { [Environment]::ExpandEnvironmentVariables([string](Get-ItemProperty -LiteralPath $key).$value) }

Add-Type -Namespace E2E -Name Folders -MemberDefinition @'
[DllImport("shell32.dll")]
public static extern int SHSetKnownFolderPath(ref Guid id, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] string path);
'@
$before = @{ Personal = (Recorded 'Personal'); $downloadsValue = (Recorded $downloadsValue) }
$ids = @{ Personal = [Guid]'FDD39AD0-238F-46AF-ADB4-6C85480369C7'; $downloadsValue = [Guid]'374DE290-123F-4565-9164-39C4925E467B' }
"Before: Documents is $($before.Personal), Downloads is $($before[$downloadsValue])"

Write-Text (Join-Path $src '.chezmoiignore') "hermitcrab.yaml`nfleet/**`n"
Write-Text (Join-Path $src 'Documents\PowerShell\Microsoft.PowerShell_profile.ps1') "`$env:HERMITCRAB_E2E_PROFILE = 'loaded from chezmoi''s copy'`n"
Write-Text (Join-Path $src 'hermitcrab.yaml') @"
groups:
  base:
    dotfiles: [Documents/PowerShell/Microsoft.PowerShell_profile.ps1]
    folders:
      documents: $root\Documents
      downloads: $root\Downloads
      dropbox: $root\Dropbox
profiles: {test: {includes: [base]}}
"@

$failures = 0
try {
    & dotnet build (Join-Path $repo 'src\HermitCrab.Cli') -c Debug -nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
    $hc = Join-Path $repo 'src\HermitCrab.Cli\bin\Debug\net10.0\hermitcrab.dll'

    # Every run gets an empty, redirected stdin: like a script, never a terminal.
    function Run { $script:out = ($null | & dotnet $hc @args --source $src 2>&1 | Out-String); $script:code = $LASTEXITCODE }
    function Check($description, [scriptblock] $condition) {
        if (& $condition) { "ok    $description" }
        else { "FAIL  $description"; ($script:out -split "`n" | ForEach-Object { "      | $_" }); $script:failures++ }
    }
    function State($id) { (($script:out | ConvertFrom-Json).items | Where-Object id -eq $id).state }

    Run generate test --write
    if ($code -ne 0) { throw $out }
    Run assign test
    if ($code -ne 0 -or $out -notmatch 'Repeat with --save ([0-9a-f]+)') { throw $out }
    Run assign test --save $Matches[1]
    if ($code -ne 0) { throw $out }

    Run status --json
    Check 'status: Documents and Downloads are drifted, Dropbox is missing' {
        (State 'folders.documents') -eq 'drifted' -and (State 'folders.downloads') -eq 'drifted' -and (State 'folders.dropbox') -eq 'missing'
    }

    Run fix folders.documents folders.downloads --dry-run
    Check 'dry run: previews the moves and changes nothing' {
        $code -eq 0 -and $out -match 'folders.documents' -and (Recorded 'Personal') -eq $before.Personal
    }

    Run setup --yes
    Check 'unattended setup refuses to move folders' {
        $code -eq 1 -and (Recorded 'Personal') -eq $before.Personal -and (Recorded $downloadsValue) -eq $before[$downloadsValue]
    }

    # Exercise the selected native outputs directly in the disposable VM after checking the CLI guard.
    $out = (& chezmoi --source $src --no-tty apply --force 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0) { throw $out }
    Check 'fix: Windows records Documents and Downloads on C:\HermitCrabE2E' {
        (Recorded 'Personal') -eq "$root\Documents" -and (Recorded $downloadsValue) -eq "$root\Downloads"
    }
    Check 'fix: the shell API agrees about Documents' { [Environment]::GetFolderPath('MyDocuments') -eq "$root\Documents" }
    Check 'fix: the script said to sign out' { $out -match 'Sign out and back in' }
    $link = Get-Item -LiteralPath "$root\Documents\PowerShell" -Force -ErrorAction SilentlyContinue
    Check 'fix: Documents\PowerShell is a junction to ~\Documents\PowerShell' {
        $link.LinkType -eq 'Junction' -and "$($link.Target)" -eq (Join-Path $homeDocuments 'PowerShell')
    }
    Check 'fix: Documents\WindowsPowerShell is one too' { (Get-Item -LiteralPath "$root\Documents\WindowsPowerShell" -Force).LinkType -eq 'Junction' }

    # A new PowerShell looks for its profile under the moved Documents, and finds chezmoi's copy through the junction.
    $profileSays = & pwsh -NoLogo -Command '"$PROFILE|$env:HERMITCRAB_E2E_PROFILE"'
    Check "pwsh: `$PROFILE is under the new Documents and loads chezmoi's file ($profileSays)" {
        $profileSays -eq "$root\Documents\PowerShell\Microsoft.PowerShell_profile.ps1|loaded from chezmoi's copy"
    }

    # The same query ShellSetup runs (src/HermitCrab.Engine/Setup/ShellSetup.cs) sees the junction.
    $query = & pwsh -NoProfile -NonInteractive -Command "`$d = [Environment]::GetFolderPath('MyDocuments'); `$d; `$l = Get-Item -LiteralPath (Join-Path `$d 'PowerShell') -Force -ErrorAction SilentlyContinue; if (`$l -and `$l.LinkType) { `"`$(`$l.Target)`".Replace('\??\', '') } elseif (`$l) { '<folder>' } else { '' }"
    Check "ShellSetup's query: Documents, then where its PowerShell folder leads ($($query -join ' | '))" {
        $query[0] -eq "$root\Documents" -and $query[1] -eq (Join-Path $homeDocuments 'PowerShell')
    }

    Run status --json
    Check 'after: Documents and Downloads are ok' { (State 'folders.documents') -eq 'ok' -and (State 'folders.downloads') -eq 'ok' }

    Run fix folders.documents folders.downloads --yes
    Check 'again: nothing to fix' { $code -eq 0 -and (Recorded 'Personal') -eq "$root\Documents" }

    Run fix folders.dropbox --yes
    Check 'dropbox: an unattended fix cannot move it' { $code -eq 1 -and $out -match 'Use setup' }

    Write-Text $dropboxInfo ('{"personal": {"path": "' + "$root\Dropbox".Replace('\', '\\') + '", "host": 1}}')
    Run status --json
    Check "dropbox: ok once info.json names the spec's folder" { (State 'folders.dropbox') -eq 'ok' }
}
finally {
    foreach ($value in $before.Keys) {
        $id = $ids[$value]
        [void][E2E.Folders]::SHSetKnownFolderPath([ref]$id, 0, [IntPtr]::Zero, $before[$value])
    }
    "Restored: Documents is $(Recorded 'Personal'), Downloads is $(Recorded $downloadsValue)"
    & chezmoi --source $src state reset --force 2>$null | Out-Null
    Remove-Item -Force -LiteralPath $dropboxInfo -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $dropboxSaved) { Move-Item -LiteralPath $dropboxSaved -Destination $dropboxInfo -Force }
    elseif (-not $hadDropboxDir) { Remove-Item -Force -LiteralPath $dropboxDir -ErrorAction SilentlyContinue }
    Remove-Item -Recurse -Force -Path $root, $work -ErrorAction SilentlyContinue
}

''
if ($failures -eq 0) { 'e2e: all checks passed' } else { "e2e: $failures check(s) failed"; exit 1 }
