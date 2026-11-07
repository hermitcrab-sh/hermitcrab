#!/usr/bin/env bash
# The Settings, Log and startup screens in a real terminal, renderer against XAML: the real `hermitcrab` in tmux
# against the e2e fixture (tests/e2e/tui-fixture.sh), once per HERMITCRAB_TUI mode. Each screen is captured with
# colour (MODE-SCREEN.ansi/.txt/.html/.png, as tui-screenshot.sh writes them), then the two modes' text is
# compared: rounded corners read as square (Consolonia draws them square) and "checked Ns ago" as one clock.
#
# Needs: macOS with tmux, chezmoi, brew, python3, Google Chrome (or CHROME=path) and the .NET 10 SDK.
# Usage: tests/e2e/tui-screens-compare.sh OUT_DIR    HERMITCRAB=path compares that executable instead of building.
set -uo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
[ $# -ge 1 ] || { echo "usage: $0 OUT_DIR"; exit 2; }
out="$1"; mkdir -p "$out"; out="$(cd "$out" && pwd)"
chrome="${CHROME:-/Applications/Google Chrome.app/Contents/MacOS/Google Chrome}"
for tool in tmux chezmoi brew dotnet python3; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done
if [ -z "${HERMITCRAB:-}" ]; then
  log="$(mktemp)"
  dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
fi
home="$("$repo/tests/e2e/tui-fixture.sh")" || { echo "FAIL: fixture"; exit 1; }
session="hc-screens-$$"
bad="$(dirname "$home")/bad-repo"; mkdir -p "$bad"; printf 'items:\n  - id: a\n    kind: gadget\n' > "$bad/hermitcrab.yaml"
empty="$(dirname "$home")/empty-repo"; mkdir -p "$empty"
trap 'tmux kill-session -t "$session" 2> /dev/null; rm -rf "$(dirname "$home")"' EXIT
tui="${HERMITCRAB:-dotnet '$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll'}"

screen() { tmux capture-pane -p -t "$session"; }
wait_for() { for _ in $(seq 1 80); do screen | grep -qF -- "$1" && return 0; sleep 0.25; done; echo "  (never saw: $1)"; return 1; }
grab() { # grab MODE NAME
  tmux capture-pane -e -p -t "$session" > "$out/$1-$2.ansi"
  tmux capture-pane -p -t "$session" | sed 's/[[:space:]]*$//' | tr '╭╮╰╯' '┌┐└┘' | sed -E 's/checked [0-9]+[smh] ago/checked … ago/' > "$out/$1-$2.txt"
  python3 -I "$repo/tests/e2e/ansi2html.py" "$out/$1-$2.ansi" "$out/$1-$2.html" "hermitcrab $1 $2"
  "$chrome" --headless=new --disable-gpu --hide-scrollbars --window-size=1233,856 --screenshot="$out/$1-$2.png" "file://$out/$1-$2.html" > /dev/null 2>&1
}
start() { # start MODE [ARGS]
  tmux kill-session -t "$session" 2> /dev/null
  tmux new-session -d -s "$session" -x 156 -y 42 \
    "HOME='$home' HERMITCRAB_PREFS_DIR='$home/prefs' HERMITCRAB_TUI='$1' TERM=xterm-256color COLORTERM=truecolor $tui ${2:-} 2> '$out/$1.stderr'; sleep 30"
}

for mode in renderer xaml; do
  echo "== $mode"
  start "$mode"
  wait_for "[3] Items · " && sleep 4
  tmux send-keys -t "$session" ,; wait_for "NAME" && sleep 1; grab "$mode" settings
  tmux send-keys -t "$session" j j j j j j; sleep 0.5
  tmux send-keys -t "$session" Enter; sleep 0.3; tmux send-keys -t "$session" -l "~/dots"; sleep 0.5; grab "$mode" settings-edit
  tmux send-keys -t "$session" Escape; sleep 1.5
  tmux send-keys -t "$session" Escape; sleep 1.5
  tmux send-keys -t "$session" L; wait_for "Log · " && sleep 0.5; grab "$mode" log
  tmux send-keys -t "$session" q; sleep 1

  start "$mode" "--source '$bad'"
  wait_for "r try again" && sleep 0.5; grab "$mode" failed
  start "$mode" "--source '$empty'"
  wait_for "Welcome to HermitCrab" && sleep 0.5; grab "$mode" welcome
  tmux send-keys -t "$session" q; sleep 1
done

status=0
for name in settings settings-edit log failed welcome; do
  if diff -u "$out/renderer-$name.txt" "$out/xaml-$name.txt" > "$out/$name.diff"; then
    echo "same  $name"; rm -f "$out/$name.diff"
  else
    echo "DIFF  $name ($out/$name.diff)"; status=1
  fi
done
exit $status
