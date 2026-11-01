#!/usr/bin/env bash
# End-to-end smoke test: the real `hermitcrab` CLI against real chezmoi and real Homebrew, on this Mac.
#
# Everything happens in a throwaway HOME, so chezmoi's source, its state and the dotfiles it writes all live in
# a temp directory: your real home and dotfiles are never read or written. The install script is harmless
# (it mentions `brew bundle` only inside an echo, so the fixer finds it but nothing is installed).
#
# Needs: macOS or Linux with chezmoi, brew and the .NET 10 SDK. Takes about 20 seconds.
# Usage: tests/e2e/mac-smoke.sh
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
for tool in chezmoi brew dotnet; do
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

run status
check "status: exit 1 while a package is missing" '[ $code -eq 1 ]'
check "status: $missing is missing" '[[ "$out" == *"Missing (1)"* && "$out" == *"$missing"* ]]'
check "status: $installed, the setting and the dotfile are ok" '[[ "$out" == *"Ok (3)"* ]]'
check "status: the manual step waits on a person" '[[ "$out" == *"Manual (1)"* ]]'

printf 'export EDITOR=nano\n' > "$home/.zshrc"
rm "$home/caps-done"
run status
check "drift: the edited dotfile and the undone setting are drifted" '[[ "$out" == *"Drifted (2)"* ]]'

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

echo
if [ $failures -eq 0 ]; then echo "e2e: all checks passed"; else echo "e2e: $failures check(s) failed"; exit 1; fi
