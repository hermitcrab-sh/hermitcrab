#!/usr/bin/env bash
# Run the real preview entry point with a throwaway home and source. Needs only the .NET 10 SDK.
# Usage: bash tests/e2e/preview-profiles.sh
set -euo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$work/build.log" 2>&1 || { cat "$work/build.log"; exit 1; }
hc="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

src="$work/profile source"
mkdir -p "$src" "$work/home" "$work/broken" "$work/empty" "$work/legacy"
cat > "$src/hermitcrab.yaml" <<'YAML'
groups:
  development:
    toolchains:
      node: { version: "24", via: fnm }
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
        node: { version: "22", via: fnm }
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
grep -Eq 'toolchains\.node .*22' "$work/out" || fail "effective Node version"
grep -Fq 'From: development (hermitcrab.yaml:4:7)' "$work/out" || fail "origin"
grep -Eq 'Override: office sets .*22.*instead of development = .*24.*hermitcrab\.yaml:20:9' "$work/out" || fail "override explanation and location"
grep -Fq 'settings.windows.show-file-extensions' "$work/out" || fail "Windows setting"
if grep -Fq 'settings.macos.' "$work/out"; then fail "macOS setting on Windows"; fi
grep -Fq 'Sign in to the company VPN' "$work/out" || fail "office task"

preview 0 --os macos
grep -Fq 'Profile: personal (macos)' "$work/out" || fail "first profile in the current directory"
grep -Eq 'toolchains\.node .*24' "$work/out" || fail "personal version"
grep -Fq 'settings.macos.show-hidden-files' "$work/out" || fail "macOS setting"
if grep -Eq 'Override:|company VPN|settings\.windows\.' "$work/out"; then fail "office or Windows changes leaked into personal"; fi

example="$repo/docs/examples/composable-profiles"
cp -R "$example" "$work/example-before"
preview 0 --source "$example" --profile office --os windows
grep -Fq 'Effective items (19):' "$work/out" || fail "example office item count"
grep -Eq 'toolchains\.node .*22 via fnm' "$work/out" || fail "example office override"
grep -Fq 'folders.documents (Folder): C:\Work\Documents' "$work/out" || fail "example Windows folder"
grep -Fq 'settings.windows.show-file-extensions' "$work/out" || fail "example Windows setting"
grep -Fq 'Sign in to the company VPN' "$work/out" || fail "example office task"

preview 0 --source "$example" --profile personal --os macos
grep -Fq 'Effective items (13):' "$work/out" || fail "example personal item count"
grep -Eq 'toolchains\.node .*24 via fnm' "$work/out" || fail "example personal version"
grep -Fq 'settings.macos.show-hidden-files' "$work/out" || fail "example macOS setting"
if grep -Eq 'folders\.|settings\.windows\.|company VPN' "$work/out"; then fail "example personal leakage"; fi
diff -ru "$work/example-before" "$example"
[[ -z "$(ls -A "$work/home")" ]] || fail "preview wrote to the temporary home"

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
