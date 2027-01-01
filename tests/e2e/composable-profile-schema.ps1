#!/usr/bin/env pwsh
# Validate runtime-keyed declarations against the shipped draft-07 schema.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion -lt [version]'7.4') {
    'SKIP: draft-07 schema checks require PowerShell 7.4 or later'
    exit 0
}

$schema = Get-Content -Raw (Join-Path $PSScriptRoot '../../docs/examples/composable-profiles/hermitcrab.schema.json')

function Assert-Toolchain($id, $entry, $expected) {
    $json = @{
        groups = @{ dev = @{ toolchains = @{ $id = $entry } } }
        profiles = @{ demo = @{ includes = @('dev') } }
    } | ConvertTo-Json -Depth 8

    if ((Test-Json -Json $json -Schema $schema -ErrorAction SilentlyContinue) -ne $expected) {
        throw "Expected schema validation to return $expected for $json"
    }
    "ok    schema $id $($entry | ConvertTo-Json -Compress) valid=$expected"
}

foreach ($version in '1.27', '1.27.1') {
    Assert-Toolchain go @{ via = 'official'; versions = @($version) } $true
}
foreach ($version in '1', '1.27.1.2', 'latest') {
    Assert-Toolchain go @{ via = 'official'; versions = @($version) } $false
}
Assert-Toolchain go @{ via = 'official'; versions = @('1.27', 'latest') } $false
Assert-Toolchain go @{ via = 'mise'; versions = @('1.27', 'latest'); default = 'latest' } $true
Assert-Toolchain go-next @{ via = 'official'; versions = @('1.27') } $false
Assert-Toolchain node @{ via = 'fnm'; versions = @('22', '24'); default = '24' } $true
Assert-Toolchain python @{ via = 'mise'; versions = @('3.13', '3.14'); default = '3.14' } $true
Assert-Toolchain dotnet @{ via = 'official'; versions = @('9', '10') } $true
Assert-Toolchain rust @{ via = 'mise'; versions = @('stable', 'nightly') } $true
Assert-Toolchain dotnet @{ via = 'official'; versions = @('10'); default = '10' } $false
Assert-Toolchain python @{ via = 'fnm'; versions = @('3.14') } $false
Assert-Toolchain python @{ via = 'mise'; versions = @(3.14) } $false
Assert-Toolchain node @{ via = 'fnm'; version = '24' } $false
Assert-Toolchain node @{ via = 'fnm'; versions = @('24'); runtime = 'node' } $false
Assert-Toolchain node @{ via = 'fnm'; versions = @('24'); default = $true } $false
Assert-Toolchain node @{ via = 'fnm'; versions = @('24'); default = 24 } $false
Assert-Toolchain node @{ via = 'fnm'; versions = @() } $false
Assert-Toolchain node @{ via = 'fnm'; versions = @('24', '24') } $false
Assert-Toolchain node @{ via = 'fnm'; versions = '24' } $false
Assert-Toolchain node @{ via = 'fnm'; versions = @('22', 24) } $false
Assert-Toolchain node @{ via = 'fnm' } $false
Assert-Toolchain node @{ versions = @('24') } $false

function Assert-ProfilePackage($entry, $expected) {
    foreach ($kind in 'apps', 'cli') {
        $json = @{
            groups = @{ base = @{ $kind = @($entry) } }
            profiles = @{ demo = @{ includes = @('base') } }
        } | ConvertTo-Json -Depth 8
        if ((Test-Json -Json $json -Schema $schema -ErrorAction SilentlyContinue) -ne $expected) {
            throw "Expected schema validation to return $expected for $json"
        }
        "ok    schema $kind $($entry | ConvertTo-Json -Compress) valid=$expected"
    }
}

Assert-ProfilePackage 'git' $true
Assert-ProfilePackage @{ id = 'winget:Git.Git'; os = 'windows'; stage = 1 } $true
Assert-ProfilePackage @{ id = 'slack'; 'setup-check' = 'check'; 'setup-wait' = $true } $true
Assert-ProfilePackage @{ id = 'git'; 'setup-wait' = $false } $true
Assert-ProfilePackage @{ id = 'cask:tailscale-app'; recipe = 'tailscale@1' } $true
Assert-ProfilePackage @{ id = 'cask:tailscale-app'; recipe = 'tailscale@1'; 'setup-launch' = 'launch' } $true
Assert-ProfilePackage @{ id = 'cask:tailscale-app'; recipe = 'tailscale@1'; 'setup-wait' = $true } $true
Assert-ProfilePackage @{
    id = 'winget:Tailscale.Tailscale'; recipe = 'app-1.test@999999999'
    'setup-check' = 'check'; 'setup-launch' = 'launch'; 'setup-wait' = $true
} $true
foreach ($pin in 'tailscale', 'tailscale@', 'tailscale@0', 'tailscale@01', 'tailscale@1000000000',
    'tailscale@-1', 'tailscale@1.0', 'Tailscale@1', '-app@1', 'app_name@1', '@1', 'a@b@1', 1) {
    Assert-ProfilePackage @{ id = 'cask:tailscale-app'; recipe = $pin } $false
}
Assert-ProfilePackage @{ id = 'jq'; os = 'win' } $false
Assert-ProfilePackage @{ stage = 1 } $false
foreach ($stage in 0, -1, 1.5, '1', 2147483648) {
    Assert-ProfilePackage @{ id = 'jq'; stage = $stage } $false
}
Assert-ProfilePackage @{ id = 'slack'; 'setup-check' = 'check'; 'setup-wait' = 'false' } $false
Assert-ProfilePackage @{ id = 'slack'; 'setup-wait' = $true } $false
Assert-ProfilePackage @{ id = 'slack'; 'setup-launch' = 'launch' } $false
