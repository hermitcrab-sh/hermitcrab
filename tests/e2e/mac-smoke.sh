#!/usr/bin/env bash
# End-to-end smoke test: the real `hermitcrab` CLI against real chezmoi and real Homebrew, on this Mac.
#
# Everything happens in a throwaway HOME, so chezmoi's source, its state and the dotfiles it writes all live in
# a temp directory: your real home and dotfiles are never read or written. The install script is harmless
# (it mentions `brew bundle` only inside an echo, so the fixer finds it but nothing is installed).
#
# Needs: macOS or Linux with chezmoi, brew, Python 3 and the .NET 10 SDK.
# Usage: tests/e2e/mac-smoke.sh
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
for tool in chezmoi brew dotnet python3; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
home="$work/home"
src="$home/.local/share/chezmoi"
mkdir -p "$src/.chezmoiscripts"

# One formula this Mac has, and one nobody has.
installed="$(brew list --formula -1 | head -1)"
[ -n "$installed" ] || { echo "SKIP: no Homebrew formulae installed"; exit 0; }
missing="hermitcrab-e2e-no-such-formula"

printf 'export EDITOR=vim\n' > "$src/dot_zshrc"
printf 'brew "%s"\nbrew "%s"\n' "$installed" "$missing" > "$src/Brewfile"
printf 'hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\nfleet/**\n' > "$src/.chezmoiignore"
printf '#!/bin/sh\necho "(e2e) would run: brew bundle --file=Brewfile"\n' > "$src/.chezmoiscripts/run_onchange_install-packages.sh"
printf '#!/bin/sh\ntouch "$HOME/caps-done"\n' > "$src/.chezmoiscripts/run_onchange_caps-to-escape.sh"
cat > "$src/hermitcrab.yaml" <<YAML
items:
  - id: caps-to-escape
    kind: setting
    check: test -f "\$HOME/caps-done"
    apply: .chezmoiscripts/run_onchange_caps-to-escape.sh
  - id: zshrc
    kind: dotfile
    path: ~/.zshrc
  - id: signin
    kind: manual
YAML

HOME="$home" chezmoi --no-tty apply > /dev/null || { echo "FAIL: initial chezmoi apply"; exit 1; }

dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$work/build.log" 2>&1 || { cat "$work/build.log"; echo "FAIL: build"; exit 1; }
hc="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

failures=0
# expect EXIT-CODE DESCRIPTION -- hermitcrab ARGS... ; then checks on $out
run() { out="$(HOME="$home" dotnet "$hc" "$@" < /dev/null 2>&1)"; code=$?; }
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; echo "$out" | sed 's/^/      | /'; failures=$((failures + 1)); fi
}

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
assert "+export EDITOR=vim" in verbose["zshrc"]["diff"]
assert "caps-done" in verbose["caps-to-escape"]["detail"]
assert extra.isdisjoint(verbose["signin"])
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
check "dry run: exit 0 and shows the dotfile diff" '[ $code -eq 0 ] && [[ "$out" == *"+export EDITOR=vim"* ]]'
check "dry run: changes nothing" '[ "$(cat "$home/.zshrc")" = "export EDITOR=nano" ] && [ ! -e "$home/caps-done" ]'

run fix --all
check "no terminal, no --yes: refuses" '[ $code -eq 1 ] && [[ "$out" == *"Nothing changed."* ]]'

run fix zshrc caps-to-escape --yes
check "fix: exit 0 when everything fixed checks ok" '[ $code -eq 0 ]'
check "fix: overwrote the hand-edited dotfile" '[ "$(cat "$home/.zshrc")" = "export EDITOR=vim" ]'
check "fix: re-ran the unchanged setting script" '[ -e "$home/caps-done" ]'

run status
check "after: only the missing package is left to fix" '[[ "$out" == *"Missing (1)"* && "$out" != *"Drifted"* ]]'
check "after: the fleet file recorded the results" 'grep -q "zshrc: ok" "$src"/fleet/*.yaml'

rm "$src/.chezmoiignore"
run status --json
check "no .chezmoiignore: warned, and HermitCrab's files aren't items" \
  '[[ "$out" == *".chezmoiignore"* && "$out" != *"\"id\": \"Brewfile\""* && "$out" != *"\"id\": \"hermitcrab.yaml\""* ]]'

# Check the extra-copy hint against a separate source. Only these simulated tools see the toolchain queries.
source_dir="$work/node setup"
mkdir -p "$source_dir" "$work/bin" "$work/prefs"
printf '{"status":{"libraryUpdates":false}}\n' > "$work/prefs/preferences.json"
export HERMITCRAB_PREFS_DIR="$work/prefs"
cat > "$source_dir/hermitcrab.yaml" <<'YAML'
items:
  - id: node-24
    kind: toolchain
    runtime: node
    via: fnm
    version: "24"
  - id: login
    kind: manual
YAML
printf 'hermitcrab.yaml\nfleet/**\n' > "$source_dir/.chezmoiignore"
printf '%s\n' '#!/bin/sh' '[ "$*" = "list" ] && echo "* v24.16.0 default"' > "$work/bin/fnm"
printf '%s\n' '#!/bin/sh' '[ "$*" = "list --formula --versions" ] && echo "node 26.12.1"' > "$work/bin/brew"
printf '%s\n' '#!/bin/sh' 'echo "{}"' > "$work/bin/mise"
printf '%s\n' '#!/bin/sh' 'exit 1' > "$work/bin/pkgutil"
printf '%s\n' '#!/bin/sh' 'exit 1' > "$work/bin/which"
chmod +x "$work/bin/"*
export PATH="$work/bin:$PATH"
hint='hermitcrab status --json --verbose --source DIR'
run status --source "$source_dir"
check "status points to removal steps in the same source" '[ $code -eq 1 ] && [[ "$out" == *"$hint"* && "$out" == *"toolchain.others[].remove"* ]]'
run fix node-24 --dry-run --source "$source_dir"
check "fix points to removal steps without removing anything" '[ $code -eq 1 ] && [[ "$out" == *"$hint"* && "$out" == *"never removes extra copies"* ]]'
run fix login --dry-run --source "$source_dir"
check "fix ignores copies outside the selection" '[ $code -eq 0 ] && [[ "$out" != *"toolchain.others"* ]]'
run status --json --source "$source_dir"
printf '%s' "$out" > "$work/standard.json"
run status --json --verbose --source "$source_dir"
printf '%s' "$out" > "$work/verbose.json"
if python3 - "$work/standard.json" "$work/verbose.json" <<'PYTHON'
import json, sys

def node(path):
    with open(path) as report:
        return next(item for item in json.load(report)["items"] if item["id"] == "node-24")

standard, verbose = map(node, sys.argv[1:])
assert standard["state"] == "drifted" and "toolchain" not in standard
assert standard["summary"] == verbose["summary"] and "hermitcrab status" not in standard["summary"]
other, = verbose["toolchain"]["others"]
assert other["owner"] == "Homebrew" and other["what"] == "node 26.12.1"
assert other["remove"].startswith("brew uninstall node,")
PYTHON
then
  echo "ok    verbose status gives removal instructions for each extra copy"
else
  echo "FAIL  toolchain JSON"
  failures=$((failures + 1))
fi

# A profile fix goes through setup. Stub chezmoi so even a regression cannot apply the generated scripts.
profile_dir="$(cd "$work" && pwd -P)/node profile"
mkdir -p "$profile_dir" "$work/profile-bin" "$work/profile-home"
cat > "$profile_dir/hermitcrab.yaml" <<'YAML'
profiles:
  office:
    toolchains: {node: {via: fnm, versions: ["24"]}}
YAML
cat > "$work/profile-bin/chezmoi" <<'SH'
#!/bin/sh
case " $* " in
  *" state dump "*) echo '{}' ;;
  *" managed "*|*" status "*) exit 0 ;;
  *) exit 1 ;;
esac
SH
chmod +x "$work/profile-bin/chezmoi"
run_profile() {
  local home="$work/profile-home"
  XDG_CONFIG_HOME="$home/.config" PATH="$work/profile-bin:$PATH" run "$@" --source "$profile_dir"
}
run_profile generate office --write
check "generate the toolchain profile" '[ $code -eq 0 ]'
run_profile assign office
hash="$(awk '/^Repeat with --save / {print $4}' <<< "$out")"
check "review the toolchain profile" '[ $code -eq 0 ] && [ -n "$hash" ]'
run_profile assign office --save "$hash"
check "assign the toolchain profile" '[ $code -eq 0 ]'
run_profile fix --all --dry-run
check "profile preview gives no hint without checks" '[ $code -eq 0 ] && [[ "$out" != *"$hint"* ]]'
run_profile fix --all --yes
check "profile fix points to removal steps even when extra copies block apply" \
  '[ $code -eq 1 ] && [[ "$out" == *"never removes extra copies"* && "$out" == *"$hint"* && "$out" == *"toolchain.others[].remove"* ]]'

run_profile setup --profile personal --yes
check "setup gives no hint before checking an active profile" '[ $code -eq 2 ] && [[ "$out" == *"Active profile: office"* && "$out" != *"$hint"* ]]'
run_profile setup --profile office --yes
check "setup points to removal steps in the same source when extra copies block apply" \
  '[ $code -eq 1 ] && [[ "$out" == *"never removes extra copies"* && "$out" == *"$hint"* && "$out" == *"toolchain.others[].remove"* ]]'

# With the default source, the hint needs no scope flag and a missing fnm version still has its own remedy.
mv "$src" "$work/previous"
mv "$source_dir" "$src"
printf '%s\n' '#!/bin/sh' '[ "$*" = "list" ] && echo "* v22.11.0 default"' > "$work/bin/fnm"
run status
check "missing fnm version keeps its remedy and unscoped hint" \
  '[ $code -eq 1 ] && [[ "$out" == *"fnm install 24"* && "$out" == *"hermitcrab status --json --verbose"* && "$out" != *"$hint"* ]]'

echo
if [ $failures -eq 0 ]; then echo "e2e: all checks passed"; else echo "e2e: $failures check(s) failed"; exit 1; fi
