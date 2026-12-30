#!/usr/bin/env pwsh
# Create a disposable profile preview. Use --source under the printed USERPROFILE.
#Requires -Version 7
$ErrorActionPreference = 'Stop'

$home_ = Join-Path ([IO.Path]::GetTempPath()) "hermitcrab-tui-$([guid]::NewGuid().ToString('N').Substring(0, 8))\home"
$src = Join-Path $home_ '.local\share\chezmoi'
New-Item -ItemType Directory -Force -Path (Join-Path $src 'dot_config\wezterm') | Out-Null

# LF line endings and no BOM, as chezmoi writes files.
function Write-Text($path, $text) { [IO.File]::WriteAllText($path, $text.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false)) }

Write-Text (Join-Path $src 'dot_gitconfig') "[user]`n  name = Fixture`n"
Write-Text (Join-Path $src 'dot_testrc') "export EDITOR=nvim`nalias ll='eza -la --git'`n"
Write-Text (Join-Path $src 'dot_config\wezterm\wezterm.lua') "return { font_size = 13 }`n"
Write-Text (Join-Path $src 'hermitcrab.yaml') @'
groups:
  base:
    cli: [git, jq]
    dotfiles: [.testrc, .gitconfig, .config/wezterm/wezterm.lua]
    manual: {1password-signin: Sign in to 1Password}
  dev:
    toolchains:
      node: {via: fnm, versions: ["22", "24"], default: "24"}
profiles:
  personal: {includes: [base, dev]}
  office: {includes: [base]}
'@
Copy-Item (Join-Path $src 'dot_gitconfig') (Join-Path $home_ '.gitconfig')
Write-Text (Join-Path $home_ '.testrc') "export EDITOR=nano`n"
$home_
