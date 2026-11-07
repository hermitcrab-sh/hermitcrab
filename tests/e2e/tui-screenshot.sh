#!/usr/bin/env bash
# Screenshots of the TUI for comparing by eye: the real `hermitcrab` in tmux against the e2e fixture
# (tests/e2e/tui-fixture.sh), captured with colour, turned into HTML (tests/e2e/ansi2html.py) and rendered to PNG
# by headless Chrome. Needs no desktop. Not a pass/fail test.
#
# Each mode is a value of HERMITCRAB_TUI: `renderer` (the default cell renderer) and `xaml` (the Consolonia XAML
# views, src/HermitCrab.Tui/Views). For each it writes MODE.png, MODE.html, MODE.ansi and MODE.txt (plain text, for diffing).
#
# Needs: macOS or Linux with tmux, chezmoi, brew, python3, Google Chrome (or CHROME=path) and the .NET 10 SDK.
# Usage: tests/e2e/tui-screenshot.sh OUT_DIR [MODE...] [-- COLSxROWS]   (default modes: renderer xaml; 156x42)
# HERMITCRAB=path/to/hermitcrab screenshots that executable (a Native AOT publish, say) instead of building.
# KEYS='C-p f i x' sends those tmux keys once the screen has loaded, to screenshot an overlay (the palette, here).
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
[ $# -ge 1 ] || { echo "usage: $0 OUT_DIR [MODE...] [-- COLSxROWS]"; exit 2; }
out="$1"; shift
modes=(); size=156x42
while [ $# -gt 0 ]; do
  case "$1" in
    --) size="${2:-$size}"; shift $#;;
    *) modes+=("$1"); shift;;
  esac
done
[ ${#modes[@]} -gt 0 ] || modes=(renderer xaml)
cols="${size%x*}"; rows="${size#*x}"

chrome="${CHROME:-}"
for candidate in "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" google-chrome chromium; do
  [ -n "$chrome" ] && break
  command -v "$candidate" > /dev/null 2>&1 && chrome="$candidate"
done
tools=(tmux chezmoi brew python3)
[ -n "${HERMITCRAB:-}" ] || tools+=(dotnet)   # a prebuilt binary needs no SDK
for tool in "${tools[@]}"; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done
[ -n "$chrome" ] || { echo "SKIP: no Chrome; set CHROME=path"; exit 0; }

mkdir -p "$out"
out="$(cd "$out" && pwd)"
home="$("$repo/tests/e2e/tui-fixture.sh")" || { echo "FAIL: fixture"; exit 1; }
session="hermitcrab-tui-screenshot-$$"
trap 'tmux kill-session -t "$session" 2> /dev/null; rm -rf "$(dirname "$home")"' EXIT

if [ -n "${HERMITCRAB:-}" ]; then
  tui="'$HERMITCRAB'"
else
  log="$(mktemp)"
  dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
  tui="dotnet '$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll'"
fi

failures=0
for mode in "${modes[@]}"; do
  tmux new-session -d -s "$session" -x "$cols" -y "$rows" \
    "HOME='$home' HERMITCRAB_PREFS_DIR='$home/prefs' HERMITCRAB_TUI='$mode' TERM=xterm-256color COLORTERM=truecolor $tui 2> '$out/$mode.stderr'; sleep 30"
  # Once loaded, the wide layout titles the Items pane with its count, and the narrow ones show the list's group
  # headers; then give the checks a moment to stream in.
  loaded=false
  for _ in $(seq 1 80); do tmux capture-pane -p -t "$session" | grep -qE "\[3\] Items · |^ ▾ " && { loaded=true; break; }; sleep 0.25; done
  $loaded && sleep 4
  if $loaded && [ -n "${KEYS:-}" ]; then
    # shellcheck disable=SC2086 # one tmux key per word
    tmux send-keys -t "$session" $KEYS
    sleep 1
  fi
  tmux capture-pane -e -p -t "$session" > "$out/$mode.ansi"
  tmux capture-pane -p -t "$session" > "$out/$mode.txt"
  tmux send-keys -t "$session" q
  sleep 1
  tmux kill-session -t "$session" 2> /dev/null

  python3 -I "$repo/tests/e2e/ansi2html.py" "$out/$mode.ansi" "$out/$mode.html" "hermitcrab $mode"
  # 13px/20px cells are about 7.8 wide, plus 8px padding each side.
  width=$(( cols * 78 / 10 + 16 )); height=$(( rows * 20 + 16 ))
  rm -f "$out/$mode.png"   # so a failed render can't pass on an earlier run's screenshot
  "$chrome" --headless=new --disable-gpu --hide-scrollbars --window-size="$width,$height" \
    --screenshot="$out/$mode.png" "file://$out/$mode.html" > /dev/null 2>&1
  [ -s "$out/$mode.stderr" ] || rm -f "$out/$mode.stderr"
  if ! $loaded; then
    echo "FAIL  $mode: the Items pane never appeared $( [ -f "$out/$mode.stderr" ] && echo "(see $out/$mode.stderr)")"
    failures=$((failures + 1))
  elif [ -f "$out/$mode.png" ]; then
    echo "ok    $mode → $out/$mode.png"
  else
    echo "FAIL  $mode: no screenshot"
    failures=$((failures + 1))
  fi
done
[ "$failures" -eq 0 ]
