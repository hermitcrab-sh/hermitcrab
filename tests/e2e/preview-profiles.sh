#!/usr/bin/env bash
# Run the real preview entry point with a throwaway home and source. Needs only the .NET 10 SDK.
# PowerShell 7.4+ enables schema checks and tmux enables isolated startup checks.
# Usage: bash tests/e2e/preview-profiles.sh
set -euo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
work="$(cd "$work" && pwd -P)"
socket="$work/preview.sock"
cleanup() {
  if [[ -S "$socket" ]]; then
    tmux -S "$socket" -f /dev/null kill-session -t hc-preview 2>/dev/null || true
  fi
  rm -rf "$work"
}
trap cleanup EXIT
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$work/build.log" 2>&1 || { cat "$work/build.log"; exit 1; }
hc="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

src="$work/profile source"
mkdir -p "$src" "$work/home" "$work/broken" "$work/empty" "$work/legacy"
cat > "$src/hermitcrab.yaml" <<'YAML'
groups:
  development:
    toolchains:
      node: { via: fnm, versions: ["22", "24"], default: "24" }
    settings:
      windows:
        show-file-extensions: true
      macos:
        show-hidden-files: true
  work:
    manual:
      vpn-login: Sign in to the company VPN
profiles:
  personal:
    includes: [development]
  office:
    includes: [development, work]
    overrides:
      toolchains:
        node: { via: fnm, versions: ["22"] }
YAML
cp -R "$src" "$work/original"
printf 'profiles: [\n' > "$work/broken/hermitcrab.yaml"
printf 'items: []\n' > "$work/legacy/hermitcrab.yaml"
cd "$src"

fail() {
  echo "FAIL: $1" >&2
  cat "$work/out" "$work/err" >&2
  exit 1
}

preview() {
  local expected="$1" code=0
  shift
  HOME="$work/home" XDG_CONFIG_HOME="$work/home/config" XDG_CACHE_HOME="$work/home/cache" \
    dotnet "$hc" preview "$@" </dev/null >"$work/out" 2>"$work/err" || code=$?
  [[ $code == "$expected" ]] || fail "preview $* returned $code, expected $expected"
  echo "ok    preview $* (exit $code)"
}

preview 0 --profile office --os windows --source "$src"
grep -Fq 'Profile: office (windows)' "$work/out" || fail "selected profile and OS"
grep -Fq 'Included groups: development, work' "$work/out" || fail "included groups"
grep -Fq 'toolchains.node (Toolchain): 22 via fnm (implicit default 22)' "$work/out" || fail "effective Node version"
grep -Fq 'From: development (hermitcrab.yaml:4:7)' "$work/out" || fail "origin"
grep -Eq 'Override: office sets .*22.*instead of development = .*24.*hermitcrab\.yaml:20:9' "$work/out" || fail "override explanation and location"
grep -Fq 'settings.windows.show-file-extensions' "$work/out" || fail "Windows setting"
if grep -Fq 'settings.macos.' "$work/out"; then fail "macOS setting on Windows"; fi
grep -Fq 'Sign in to the company VPN' "$work/out" || fail "office task"

preview 0 --os macos
grep -Fq 'Profile: personal (macos)' "$work/out" || fail "first profile in the current directory"
grep -Fq 'toolchains.node (Toolchain): 22, 24 via fnm (default 24)' "$work/out" || fail "personal version"
grep -Fq 'settings.macos.show-hidden-files' "$work/out" || fail "macOS setting"
if grep -Eq 'Override:|company VPN|settings\.windows\.' "$work/out"; then fail "office or Windows changes leaked into personal"; fi

example="$repo/docs/examples/composable-profiles"
cp -R "$example" "$work/example-before"
if command -v pwsh >/dev/null; then
  pwsh -NoLogo -NoProfile -NonInteractive -File "$repo/tests/e2e/composable-profile-schema.ps1"
else
  echo "SKIP: pwsh unavailable for the toolchain schema checks"
fi
preview 0 --source "$example" --profile office --os windows
grep -Fq 'Effective items (19):' "$work/out" || fail "example office item count"
grep -Fq 'toolchains.node (Toolchain): 22 via fnm (implicit default 22)' "$work/out" || fail "example office override"
grep -Fq 'folders.documents (Folder): C:\Work\Documents' "$work/out" || fail "example Windows folder"
grep -Fq 'settings.windows.show-file-extensions' "$work/out" || fail "example Windows setting"
grep -Fq 'Sign in to the company VPN' "$work/out" || fail "example office task"

preview 0 --source "$example" --profile personal --os macos
grep -Fq 'Effective items (13):' "$work/out" || fail "example personal item count"
grep -Fq 'toolchains.node (Toolchain): 22, 24 via fnm (default 24)' "$work/out" || fail "example personal version"
grep -Fq 'settings.macos.show-hidden-files' "$work/out" || fail "example macOS setting"
if grep -Eq 'folders\.|settings\.windows\.|company VPN' "$work/out"; then fail "example personal leakage"; fi
diff -ru "$work/example-before" "$example"
[[ -z "$(ls -A "$work/home")" ]] || fail "preview wrote to the temporary home"

# Overlapping runtime declarations produce one entry with both source locations.
mkdir "$work/merged"
cat > "$work/merged/hermitcrab.yaml" <<'YAML'
groups:
  base: { toolchains: { node: { via: fnm, versions: ["22", "24"] } } }
  dev: { toolchains: { node: { via: fnm, versions: ["24"], default: "24" } } }
profiles:
  demo: { includes: [dev, base] }
YAML
preview 0 --source "$work/merged"
grep -Fq 'toolchains.node (Toolchain): 22, 24 via fnm (default 24)' "$work/out" || fail "merged Node versions"
grep -Eq 'From: base, dev \(hermitcrab.yaml:2:.*hermitcrab.yaml:3:' "$work/out" || fail "merged origins"
grep -Fq 'Effective items (1)' "$work/out" || fail "one effective runtime"

# YAML can contain real terminal controls and embedded line breaks after decoding.
mkdir "$work/untrusted"
cat > "$work/untrusted/hermitcrab.yaml" <<'YAML'
groups:
  "base\e[2K\nname":
    manual:
      "task\e[2K\nid": "first\e]52;c;ZXZpbA==\a\nsecond"
profiles:
  "demo\e[2K\nname":
    includes: ["base\e[2K\nname", "missing\e[2K\nname"]
    overrides:
      manual:
        "task\e[2K\nid": "café\e[2K\r\nlast"
YAML
preview 1 --source "$work/untrusted" --os windows
if LC_ALL=C grep -q '[[:cntrl:]]' "$work/out" "$work/err"; then fail "terminal control in preview"; fi
grep -Fq 'Profile: demo name' "$work/out" || fail "profile line"
grep -Fq 'manual.task id (Manual): café last' "$work/out" || fail "item line"
grep -Fq 'base name = first second' "$work/out" || fail "override line"
grep -Fq 'missing name' "$work/err" || fail "diagnostic line"
[[ $(wc -l < "$work/err") -eq 1 ]] || fail "injected diagnostic line"

# Exercise the host before the child window opens, without real setup tools or preferences.
if command -v tmux >/dev/null; then
  mkdir "$work/bin" "$work/tui-home" "$work/dotnet"
  for tool in git chezmoi gh brew mise op fnm; do
    printf '%s\n' '#!/bin/sh' 'echo "$0 $*" >> "$HOME/probes"' 'exit 1' > "$work/bin/$tool"
    chmod +x "$work/bin/$tool"
  done
  # Keep the pane alive long enough to capture the last frame and the actual child exit code.
  cat > "$work/start" <<'SH'
#!/bin/sh
dotnet "$1" --source "$2"
echo "$?" > "$3"
exec sleep 30
SH
  check_preview_startup() {
    local source="$1" expected="$2" second="${3:-}" i
    rm -f "$work/exit"
    : > "$work/err"
    if [[ -d "$source" ]]; then cp -R "$source" "$work/snapshot"; fi
    tmux -S "$socket" -f /dev/null new-session -d -s hc-preview -x 150 -y 36 \
      env HOME="$work/tui-home" USERPROFILE="$work/tui-home" XDG_CONFIG_HOME="$work/tui-home/.config" \
      XDG_CACHE_HOME="$work/tui-home/.cache" HERMITCRAB_PREFS_DIR="$work/tui-home/prefs" \
      DOTNET_CLI_HOME="$work/dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 PATH="$work/bin:$PATH" \
      sh "$work/start" "$hc" "$source" "$work/exit"
    for ((i=0; i<150; i++)); do
      tmux -S "$socket" -f /dev/null capture-pane -p -S - -t hc-preview > "$work/out" || fail "lost pane for $source"
      if [[ -f "$work/exit" ]]; then
        tmux -S "$socket" -f /dev/null capture-pane -p -S - -t hc-preview > "$work/out"
        fail "$source exited $(cat "$work/exit") before showing $expected"
      fi
      if grep -Fq "$expected" "$work/out" && grep -Fq "$second" "$work/out"; then break; fi
      [[ ! -e "$work/tui-home/probes" ]] || fail "startup probed setup tools"
      sleep 0.1
    done
    [[ $i -lt 150 ]] || fail "$source did not show $expected $second"
    [[ ! -e "$work/exit" ]] || fail "$source exited $(cat "$work/exit")"
    tmux -S "$socket" -f /dev/null kill-session -t hc-preview
    [[ ! -e "$work/tui-home/probes" && ! -e "$work/tui-home/prefs" ]] || fail "setup or preferences ran"
    [[ -z "$(ls -A "$work/tui-home")" ]] || fail "startup wrote to HOME"
    if [[ -d "$work/snapshot" ]]; then
      diff -ru "$work/snapshot" "$source" || fail "startup changed $source"
      rm -rf "$work/snapshot"
    else
      [[ ! -e "$source" ]] || fail "startup created $source"
    fi
    echo "ok    $expected $second skipped setup"
  }
  mkdir -p "$work/mixed" "$work/git-only/.git" "$work/occupied"
  printf 'groups: {}\nprofiles: {demo: {includes: []}}\nitems: []\n' > "$work/mixed/hermitcrab.yaml"
  printf 'keep me\n' > "$work/occupied/notes"
  check_preview_startup "$example" 'Preview · personal'
  check_preview_startup "$work/broken" 'diagnostics'
  for kind in legacy mixed; do
    check_preview_startup "$work/$kind" 'left untouched' 'Choose a fresh folder'
  done
  for kind in empty missing git-only; do
    check_preview_startup "$work/$kind" 'Create a profile' 'b Blank'
  done
  check_preview_startup "$work/occupied" 'Folder occupied'
  mkdir "$work/compact" "$work/indented" "$work/quote" "$work/indent-error"
  printf '%s\n' '{"groups":{"base":{}}' > "$work/compact/hermitcrab.yaml"
  printf '%s\n' '{' '  "profiles": {"demo": {"includes": []}}' > "$work/indented/hermitcrab.yaml"
  printf '%s\n' '{"groups":{"base":{"cli":["git]}}}' > "$work/quote/hermitcrab.yaml"
  printf '%s\n' ' notes: x' 'groups: {}' 'profiles: {}' > "$work/indent-error/hermitcrab.yaml"
  check_preview_startup "$work/compact" 'diagnostics'
  check_preview_startup "$work/indented" 'diagnostics'
  check_preview_startup "$work/quote" 'diagnostics'
  mkdir "$work/commented"
  printf '# shared profile\n' > "$work/commented/hermitcrab.yaml"
  cat "$work/quote/hermitcrab.yaml" >> "$work/commented/hermitcrab.yaml"
  check_preview_startup "$work/commented" 'diagnostics'
  check_preview_startup "$work/indent-error" 'diagnostics'
  diff -ru "$work/example-before" "$example"
else
  echo "SKIP: tmux unavailable for the interactive startup check"
fi

preview 0 --help
grep -Fq 'usage: hermitcrab preview' "$work/out" || fail "help"
preview 1 --profile absent --os linux
grep -Fq 'absent' "$work/err" || fail "unknown profile diagnostic"
preview 1 --source "$work/broken"
grep -Eq 'hermitcrab\.yaml:.*error:' "$work/err" || fail "YAML diagnostic"
preview 1 --source "$work/legacy"
grep -Fq 'items' "$work/err" || fail "legacy items should be rejected"
preview 2 --source "$work/empty"
grep -Fq "$work/empty/hermitcrab.yaml" "$work/err" || fail "missing file path"
preview 2 --os 0
preview 2 --profile --os windows
preview 2 --source "$src" --source .
preview 2 --apply
grep -Fq 'usage: hermitcrab preview' "$work/err" || fail "usage for invalid arguments"
diff -ru "$work/original" "$src"
[[ ! -e "$work/empty/hermitcrab.yaml" ]] || fail "created missing spec"
