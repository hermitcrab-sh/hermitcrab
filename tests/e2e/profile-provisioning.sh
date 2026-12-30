#!/usr/bin/env bash
# Exercise CLI dispatch offline. No installers, dotfiles, scripts or setup actions.
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
work="$(cd "$work" && pwd -P)"
trap 'rm -rf "$work"' EXIT
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo -p:NuGetAudit=false > "$work/build.log" 2>&1 || { cat "$work/build.log"; exit 1; }
hc="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"
cd "$work"
mkdir -p home source invalid/hermitcrab.yaml
export HOME="$work/home" USERPROFILE="$work/home" XDG_CONFIG_HOME="$work/home/.config" XDG_CACHE_HOME="$work/home/cache"
export DOTNET_CLI_HOME="$HOME" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 HERMITCRAB_PREFS_DIR="$work/prefs"
cat > source/hermitcrab.yaml <<'YAML'
groups:
  base:
    manual: {login: Shared sign-in}
    wishes: {login: Automate sign-in}
  work: {manual: {login: Office account}}
profiles:
  personal: {includes: [base]}
  office: {includes: [work]}
YAML
run_cli() {
  local expected="$1" code=0
  shift
  dotnet "$hc" "$@" </dev/null >out 2>err || code=$?
  if [[ $code != "$expected" ]]; then
    cat out err >&2
    echo "$* returned $code, expected $expected" >&2
    exit 1
  fi
}
trap 'echo "Failed at line $LINENO" >&2; cat out err >&2' ERR
config="$XDG_CONFIG_HOME/chezmoi/chezmoi.toml"
mkdir flat
printf '%s\n' '- vscode' > flat/hermitcrab.yaml
run_cli 0 preview --source flat
grep -q 'apps.vscode' out
if grep -q 'default' out; then exit 1; fi
run_cli 0 validate flat/hermitcrab.yaml
run_cli 0 validate source/hermitcrab.yaml
printf 'items: []\n' > legacy.yaml
run_cli 0 validate legacy.yaml
printf 'profiles: {personal: {apps: [vscode]}, work: {cli: [git]}}\n' > direct.yaml
run_cli 0 validate direct.yaml
printf 'profiles: {personal: {}, work: {includes: [missing]}}\n' > invalid.yaml
run_cli 1 validate invalid.yaml
grep -q 'missing' err
run_cli 1 validate absent.yaml
grep -q 'absent.yaml' err
printf 'apps: [\n' > invalid.yaml
run_cli 1 validate invalid.yaml
grep -q 'invalid.yaml' err
printf 'manual: {login: Sign in}\n' > flat/hermitcrab.yaml
run_cli 0 tasks list --source flat
grep -q 'manual.login' out
if grep -q 'default' out; then exit 1; fi
run_cli 0 tasks tick manual.login --source flat
grep -q '1/1 done' out
run_cli 0 tasks untick manual.login --source flat
grep -q '0/1 done' out
run_cli 0 status --source flat --json
grep -q 'manual.login' out
if grep -q '"profile"' out; then exit 1; fi
run_cli 0 fix --source flat --all --dry-run
run_cli 1 fix --source flat --all --yes
run_cli 1 setup --source flat --yes
run_cli 1 debloat --source flat
grep -q 'interactive Windows desktop' err
[[ ! -e "$config" && ! -e flat/.hermitcrab && ! -e "$HERMITCRAB_PREFS_DIR" ]]
run_cli 0 --help
grep -q 'assign' out
run_cli 2 status --source invalid --source source
run_cli 2 --source invalid
grep -q 'occupied' err
mkdir legacy
printf 'items:\n  - id: broken\n    kind: gadget\n' > legacy/hermitcrab.yaml
ln -s legacy linked
for directory in source/../legacy linked; do
  run_cli 2 status --source "$directory"
  grep -q 'hermitcrab.yaml:.*gadget' err
done
# Only editor startup rejects fresh directories behind a linked ancestor.
mkdir -p legacy/empty legacy/git-only/.git bin offline-prefs
printf '{"status":{"libraryUpdates":false}}\n' > offline-prefs/preferences.json
printf '#!/bin/sh\nexit 0\n' > bin/chezmoi
printf '#!/bin/sh\nexit 1\n' > bin/git
chmod +x bin/chezmoi bin/git
for directory in linked/empty linked/git-only; do
  PATH="$work/bin:$PATH" HERMITCRAB_PREFS_DIR="$work/offline-prefs" run_cli 2 --source "$directory"
  grep -q 'without links' err
  PATH="$work/bin:$PATH" HERMITCRAB_PREFS_DIR="$work/offline-prefs" run_cli 0 status --source "$directory" --json
  grep -q 'No hermitcrab.yaml' out
  grep -Fq '"items": []' out
done
ln -s source linked-composition
run_cli 2 status --source linked-composition
grep -q 'without links' err
run_cli 0 preview --source source
run_cli 0 groups --help
grep -q 'groups export' out
run_cli 0 profile-lock --help
grep -q 'profile-lock' out
run_cli 0 tasks list --source source
grep -q 'Read only' out
run_cli 1 tasks tick manual.login --source source
run_cli 0 generate personal --source source --write
run_cli 0 generate office --source source --write
run_cli 2 status --source source
assign_personal() {
  run_cli 0 assign personal --source source --exclude wishes.login --overrides '{manual: {login: Local sign-in}}' "$@"
}
assign_personal
grep -q 'Local sign-in' out
grep -q 'excludes: wishes.login' out
hash="$(awk '/^Repeat with --save / {print $4}' out)"
[[ -n "$hash" && ! -e "$config" && ! -e source/fleet ]]
assign_personal --save "$hash"
test -f "$config"
test -n "$(find "$config" -perm 600)"
if XDG_CONFIG_HOME="$work/elsewhere" dotnet "$hc" assign personal --source source </dev/null >out 2>err; then exit 1; fi
grep -q 'XDG_CONFIG_HOME' err
run_cli 0 tasks tick manual.login --source source
run_cli 0 status --source legacy/../source --json
grep -q 'personal' out
grep -q 'manual.login' out
if grep -q 'wishes.login' out; then exit 1; fi
run_cli 0 fix --source source --all --dry-run
grep -q 'No check commands' out
run_cli 0 assign office --source source
grep -q 'Office account' out
hash="$(awk '/^Repeat with --save / {print $4}' out)"
test -n "$hash"
echo '# preserve concurrent edit' >> "$config"
cp "$config" before
run_cli 2 assign office --source source --save "$hash"
cmp before "$config"
run_cli 0 tasks --source source
grep -q 'Active personal' out
test ! -e "$HERMITCRAB_PREFS_DIR"
echo 'Offline profile provisioning passed.'
