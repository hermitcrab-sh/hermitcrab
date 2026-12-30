#!/usr/bin/env bash
# End-to-end smoke test: the real `hermitcrab` CLI against real chezmoi and real Homebrew, on this Mac.
#
# Everything happens in a throwaway HOME, so chezmoi's source, its state and the dotfiles it writes all live in
# a temp directory. Only the fixture setting and dotfile are applied.
#
# Needs: macOS or Linux with chezmoi, brew, Python 3 and the .NET 10 SDK.
# Usage: tests/e2e/mac-smoke.sh
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
for tool in chezmoi brew dotnet python3; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done

work="$(mktemp -d)"
work="$(cd "$work" && pwd -P)"
trap 'rm -rf "$work"' EXIT
home="$work/home"
src="$home/.local/share/chezmoi"
mkdir -p "$src/.hermitcrab/settings"

# One formula this Mac has, and one nobody has.
installed="$(brew list --formula -1 | head -1)"
[ -n "$installed" ] || { echo "SKIP: no Homebrew formulae installed"; exit 0; }
missing="hermitcrab-e2e-no-such-formula"

printf 'export EDITOR=vim\n' > "$src/dot_zshrc"
platform=macos
[[ $(uname -s) == Darwin ]] || platform=linux
printf 'test -f "$HOME/caps-done"\n' > "$src/.hermitcrab/settings/check.sh"
printf 'touch "$HOME/caps-done"\n' > "$src/.hermitcrab/settings/apply.sh"
cat > "$src/hermitcrab.yaml" <<YAML
groups:
  base:
    dotfiles: [.zshrc]
    cli: ["brew:$installed", "brew:$missing"]
    settings:
      $platform:
        caps-to-escape: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/apply.sh}
    manual: {signin: Sign in}
profiles: {test: {includes: [base]}}
YAML
cp "$src/dot_zshrc" "$home/.zshrc"
touch "$home/caps-done"

dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$work/build.log" 2>&1 || { cat "$work/build.log"; echo "FAIL: build"; exit 1; }
hc="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

failures=0
# expect EXIT-CODE DESCRIPTION -- hermitcrab ARGS... ; then checks on $out
export HOME="$home" USERPROFILE="$home" XDG_CONFIG_HOME="$home/.config" HERMITCRAB_PREFS_DIR="$home/prefs"
run() { out="$(dotnet "$hc" "$@" < /dev/null 2>&1)"; code=$?; }
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; echo "$out" | sed 's/^/      | /'; failures=$((failures + 1)); fi
}

run generate test --source "$src" --write
[[ $code == 0 ]] || { echo "$out"; exit 1; }
run assign test --source "$src"
hash="$(awk '/^Repeat with --save / {print $4}' <<<"$out")"
[[ $code == 0 && -n "$hash" ]] || { echo "$out"; exit 1; }
run assign test --source "$src" --save "$hash"
[[ $code == 0 ]] || { echo "$out"; exit 1; }
run
check "no command, no terminal: usage rather than the TUI" '[ $code -eq 2 ] && [[ "$out" == *"(opens the TUI)"* ]]'

run prompt
check "prompt requests the standard audit" '[ $code -eq 0 ] && [[ "$out" == *"hermitcrab status --json"* && "$out" != *"--verbose"* && "$out" == *"updateAvailable"* ]]'
run prompt --verbose
check "verbose prompt requests the detailed audit" '[ $code -eq 0 ] && [[ "$out" == *"hermitcrab status --json --verbose"* && "$out" == *"indexUpdatedAt"* && "$out" == *"toolchain.others"* ]]'
run prompt --json
check "prompt rejects unsupported options" '[ $code -eq 2 ]'
run status --verbose
check "verbose status requires JSON" '[ $code -eq 2 ] && [[ "$out" == *"--json"* ]]'
run fix --all --verbose --dry-run
check "fix rejects verbose" '[ $code -eq 2 ] && [[ "$out" == *"fix takes"* ]]'

run status
check "status: exit 1 while a package is missing" '[ $code -eq 1 ]'
check "status: $missing is missing" '[[ "$out" == *"Missing (1)"* && "$out" == *"$missing"* ]]'
check "status: $installed, the setting and the dotfile are ok" '[[ "$out" == *"Ok (3)"* ]]'
check "status: the manual step waits on a person" '[[ "$out" == *"Manual (1)"* ]]'

printf 'export EDITOR=nano\n' > "$home/.zshrc"
rm "$home/caps-done"
run status
check "drift: the edited dotfile and the undone setting are drifted" '[[ "$out" == *"Drifted (2)"* ]]'

run status --json
check "standard JSON keeps the drift exit code" '[ $code -eq 1 ]'
printf '%s' "$out" > "$work/standard.json"
run status --json --verbose
check "verbose JSON keeps the drift exit code" '[ $code -eq 1 ]'
printf '%s' "$out" > "$work/verbose.json"
if python3 - "$work/standard.json" "$work/verbose.json" <<'PY'
import json, sys

def unique_keys(pairs):
    obj = dict(pairs)
    assert len(obj) == len(pairs), "duplicate JSON property"
    return obj

def items(path):
    with open(path) as report:
        return {item["id"]: item for item in json.load(report, object_pairs_hook=unique_keys)["items"]}

standard, verbose = map(items, sys.argv[1:])
extra = {"detail", "diff", "pinned", "index", "indexUpdatedAt", "toolchain", "needsPerson"}
assert all(extra.isdisjoint(item) for item in standard.values())
assert standard.keys() == verbose.keys()
for item in standard.values():
    if "installed" in item:
        assert isinstance(item["updatesItself"], bool)
assert "+export EDITOR=vim" in verbose["dotfiles..zshrc"]["diff"]
assert verbose["caps-to-escape"]["state"] == "drifted"
assert extra.isdisjoint(verbose["manual.signin"])
for item in verbose.values():
    if "installed" in item:
        assert item["index"] == "Homebrew"
        assert isinstance(item["pinned"], bool) and isinstance(item["updatesItself"], bool)
PY
then
  echo "ok    verbose JSON adds findings only where available"
else
  echo "FAIL  standard and verbose JSON"
  failures=$((failures + 1))
fi

run fix --all --dry-run
check "dry run: shows the profile without running checks" '[ $code -eq 0 ] && [[ "$out" == *"No check commands"* ]]'
check "dry run: changes nothing" '[ "$(cat "$home/.zshrc")" = "export EDITOR=nano" ] && [ ! -e "$home/caps-done" ]'

run fix --all
check "no terminal, no --yes: refuses" '[ $code -eq 1 ] && [[ "$out" == *"Nothing changed."* ]]'

run fix dotfiles..zshrc caps-to-escape --yes
check "fix: unattended drift is protected" '[ $code -eq 1 ] && grep -q nano "$home/.zshrc"'
rm "$home/.zshrc"
run fix dotfiles..zshrc caps-to-escape --yes
check "fix: exit 0 when everything fixed checks ok" '[ $code -eq 0 ]'
check "fix: restored the missing dotfile" '[ "$(cat "$home/.zshrc")" = "export EDITOR=vim" ]'
check "fix: re-ran the unchanged setting script" '[ -e "$home/caps-done" ]'

run status
check "after: only the missing package is left to fix" '[[ "$out" == *"Missing (1)"* && "$out" != *"Drifted"* ]]'
check "after: the fleet file recorded the results" 'grep -q "zshrc: ok" "$src"/fleet/*.yaml'

rm "$src/.chezmoiignore"
run status --json
check "missing selector refuses stale generation" '[ $code -eq 2 ] && [[ "$out" == *"generate"* ]]'

echo
if [ $failures -eq 0 ]; then echo "e2e: all checks passed"; else echo "e2e: $failures check(s) failed"; exit 1; fi
