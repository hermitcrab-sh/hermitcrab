#!/usr/bin/env bash
# Exercise profile navigation and resizing using an isolated terminal and HOME.
# Usage: tests/e2e/tui-smoke.sh
# HERMITCRAB=path/to/hermitcrab tests that executable (a Native AOT publish, say) instead of building.
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
tools=(tmux)
[ -n "${HERMITCRAB:-}" ] || tools+=(dotnet)   # a prebuilt binary needs no SDK
for tool in "${tools[@]}"; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done

home="$("$repo/tests/e2e/tui-fixture.sh")" || { echo "FAIL: fixture"; exit 1; }
fixture_tmux() { tmux -S "$home/hc.sock" -f /dev/null "$@"; }
session="hermitcrab-tui-smoke-$$"
trap 'fixture_tmux kill-session -t "$session" 2> /dev/null; rm -rf "$(dirname "$home")"' EXIT

if [ -n "${HERMITCRAB:-}" ]; then
  tui="'$HERMITCRAB'"
else
  log="$home/build.log"
  dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
  tui="dotnet '$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll'"
fi

failures=0
screen() { fixture_tmux capture-pane -p -t "$session"; }
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; screen | sed 's/^/      | /'; failures=$((failures + 1)); fi
}
key() { fixture_tmux send-keys -t "$session" "$@"; sleep 0.4; }
# Wait (up to 20s) for text to appear on screen.
wait_for() { for _ in $(seq 1 80); do screen | grep -qF -- "$1" && return 0; sleep 0.25; done; return 1; }
echo_on() { stty -a < "$(fixture_tmux display -p -t "$session" '#{pane_tty}')" | tr ' ' '\n' | grep -qx echo; }

fixture_tmux new-session -d -s "$session" -x 156 -y 42 "HOME='$home' USERPROFILE='$home' XDG_CONFIG_HOME='$home/.config' HERMITCRAB_PREFS_DIR='$home/prefs' $tui --source '$home/.local/share/chezmoi'; sleep 30"

check "starts on profile preview" 'wait_for "Preview · personal"'
key l
check "next profile" 'wait_for "Preview · office"'
key Left
check "previous profile" 'wait_for "Preview · personal"'
key g
check "group declarations" 'wait_for "Used by"'
key f
check "files" 'wait_for "hermitcrab.yaml"'
key p
key L
check "log" 'wait_for "diagnostics"'
key Escape
key ,
check "settings" 'wait_for "unassigned"'
key Escape
check "escape returns to Spec" 'wait_for "Preview · personal"'
check "navigation keeps terminal echo disabled" '! echo_on'
fixture_tmux resize-window -t "$session" -x 80 -y 24
key l
check "narrow profile preview" 'wait_for "Preview · office"'
fixture_tmux resize-window -t "$session" -x 156 -y 42
key h
check "wide profile preview" 'wait_for "Preview · personal"'
check "preview never checks, assigns or applies" '[[ ! -e "$home/.local/share/chezmoi/fleet" && ! -e "$home/.config/chezmoi" ]] && grep -q nano "$home/.zshrc"'
key q
check "q quits" 'echo_on'

echo
[ "$failures" -eq 0 ] && echo "PASS" || echo "$failures FAILED"
exit $(( failures > 0 ))
