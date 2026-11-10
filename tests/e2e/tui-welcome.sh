#!/usr/bin/env bash
# The first-run welcome against real chezmoi and Homebrew: the real `hermitcrab` in tmux, in a throwaway HOME with
# nothing set up, starting a new repo drafted from this machine. Reads what's installed; installs nothing.
#
# Needs: macOS or Linux with tmux, chezmoi, brew and the .NET 10 SDK.
# Usage: tests/e2e/tui-welcome.sh
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
for tool in tmux chezmoi brew dotnet; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done

home="$(mktemp -d)"
source_repo="$home/.local/share/chezmoi"
session="hermitcrab-tui-welcome-$$"
trap 'tmux kill-session -t "$session" 2> /dev/null; rm -rf "$home"' EXIT
printf 'export TOKEN=not-to-be-copied\n' > "$home/.zshrc"

log="$(mktemp)"
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
tui="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

failures=0
screen() { tmux capture-pane -p -t "$session"; }
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; screen | sed 's/^/      | /'; failures=$((failures + 1)); fi
}
key() { tmux send-keys -t "$session" "$@"; sleep 0.4; }
wait_for() { for _ in $(seq 1 ${2:-120}); do screen | grep -qF -- "$1" && return 0; sleep 0.25; done; return 1; }

# No GitHub account here, so the guide asks for a URL and can't create anything real.
tmux new-session -d -s "$session" -x 156 -y 42 "env -u GH_TOKEN -u GITHUB_TOKEN HOME='$home' HERMITCRAB_PREFS_DIR='$home/prefs' PATH='$PATH' dotnet '$tui'; sleep 30"

check "welcome: offers the three choices" 'wait_for "Clone my dotfiles repo" && screen | grep -qF "Start a new repo from this machine" && screen | grep -qF "Use a folder"'
key j
check "welcome: j highlights the next choice" 'wait_for "› Start a new repo from this machine"'
key Enter
check "draft: says what it found" 'wait_for "Drafted from this machine"'
check "draft: the repo has a Brewfile that lists packages" 'grep -qE "^(brew|cask) " "$source_repo/Brewfile"'
check "draft: chezmoi knows the repo" '[ -d "$source_repo/.git" ]'
check "draft: the spec names the dotfile" 'grep -qF "chezmoi add ~/.zshrc" "$source_repo/hermitcrab.yaml"'
check "draft: the dotfile's contents stayed out of the repo" '! grep -rqF "not-to-be-copied" "$source_repo" --exclude-dir=.git'
check "draft: nothing was committed" '! git -C "$source_repo" rev-parse --verify HEAD > /dev/null 2>&1'
check "draft: chezmoi leaves its own files alone" '! HOME="$home" chezmoi --source "$source_repo" managed | grep -qE "^(hermitcrab.yaml|Brewfile)$"'

# The guide opens by itself: pick a dotfile, commit, stop before pushing; then come back from What's next and push.
git -C "$source_repo" config user.name "HermitCrab test"
git -C "$source_repo" config user.email "test@example.invalid"
git init -q --bare "$home/remote.git"
type_in() { tmux send-keys -t "$session" -l "$1"; sleep 0.4; }

first="$(grep -m1 -E '^(brew|cask) "' "$source_repo/Brewfile")"
check "guide: opens on the packages, all ticked" 'wait_for "Step 1 of 3 · Your packages" && wait_for "[x] $(echo "$first" | sed -E "s/^(brew|cask) \"([^\"]+)\".*/\1 \2/")"'
key Space
key Enter
check "guide: the unticked package left the Brewfile, the rest stayed" '! grep -qxF "$first" "$source_repo/Brewfile" && grep -qE "^(brew|cask) " "$source_repo/Brewfile"'
check "guide: then the dotfiles, unticked" 'wait_for "Step 2 of 3" && wait_for "[ ] ~/.zshrc"'
check "guide: warns that adding copies secrets" 'screen | grep -qF "token or password"'
key Space
check "guide: space ticks it" 'wait_for "[x] ~/.zshrc"'
key Enter
check "guide: then saving" 'wait_for "Step 3 of 3"'
check "guide: chezmoi has the dotfile in the repo" '[ -f "$source_repo/dot_zshrc" ]'
key Enter
check "save: asks where to push" 'wait_for "↵ push to this URL"'
check "save: committed" 'git -C "$source_repo" log --name-only --format= | grep -q "^dot_zshrc$"'
check "save: not pushed yet" '[ -z "$(git -C "$home/remote.git" for-each-ref)" ]'
key Escape
check "guide: esc stops short of pushing" 'wait_for "Nothing was pushed"'
key Enter
check "what's next: on the status screen, with what's left" 'wait_for "What'"'"'s next" && wait_for "not pushed anywhere"'
check "status: it reloaded with the new dotfile" 'wait_for "Added 1 dotfile"'
key g
check "what's next: g goes back to where it left off" 'wait_for "↵ push to this URL"'
type_in "$home/remote.git"
key Enter
check "save: pushed when asked" 'wait_for "You'"'"'re set up" && [ -n "$(git -C "$home/remote.git" for-each-ref)" ]'
check "save: what was pushed has the dotfile" 'git -C "$home/remote.git" log --all --name-only --format= | grep -q "^dot_zshrc$"'
check "guide: says how to set up another machine" 'screen | grep -qF "Clone my dotfiles repo"'
key Enter
check "status: back, and what's next has gone" 'wait_for "[3] Items" && ! screen | grep -qF "What'"'"'s next"'

key a
check "add item: a opens its own screen" 'wait_for "Add a step or setting" && ! screen | grep -qF "Group status by"'
key Tab
type_in "signin"
key Enter
check "add item: written and loaded" 'wait_for "Added signin to hermitcrab.yaml" && grep -qF "id: \"signin\"" "$source_repo/hermitcrab.yaml"'
check "add item: it's on the status screen" 'wait_for "☐ manual                 1"'

# A setting with a set command: real chezmoi renders the script, and f runs it through the fixer.
key a
wait_for "Add a step or setting" > /dev/null
key l
key l
key Tab
type_in "marker"
key Tab
key Tab
type_in "test -f '$home/marker'"
key Tab
type_in "touch '$home/marker'"
key Enter
check "setting: added with a script" 'wait_for "with a chezmoi script" && [ -f "$source_repo/.chezmoiscripts/run_onchange_marker.sh.tmpl" ]'
check "setting: the spec points at it" 'grep -qF "apply: \".chezmoiscripts/run_onchange_marker.sh.tmpl\"" "$source_repo/hermitcrab.yaml"'
check "setting: it's drifted until set" 'wait_for "Drifted (1)"'
check "setting: chezmoi renders the script" 'HOME="$home" chezmoi --source "$source_repo" execute-template < "$source_repo/.chezmoiscripts/run_onchange_marker.sh.tmpl" | head -1 | grep -qF "#!/bin/sh"'
key f
check "setting: f runs the set command" 'for _ in $(seq 1 80); do [ -f "$home/marker" ] && break; sleep 0.25; done; [ -f "$home/marker" ]'

# The tweak picker. Added but never fixed from here: f would really change this Mac's Dock.
key a
check "picker: offered on the form" 'wait_for "/ browse tweaks"'
key /
check "picker: lists the catalog" 'wait_for "Browse tweaks" && wait_for "Finder"'
type_in "autohide"
check "picker: search narrows it and shows the command" 'wait_for "defaults write com.apple.dock"'
key Enter
check "picker: fills in the form" 'wait_for "(•) Setting" && wait_for "dock-autohide"'
check "picker: nothing written yet" '! grep -qF "dock-autohide" "$source_repo/hermitcrab.yaml"'
key Enter
check "picker: added with its script" 'wait_for "with a chezmoi script" && grep -qF "dock-autohide" "$source_repo/hermitcrab.yaml" && ls "$source_repo"/.chezmoiscripts/run_onchange_dock-autohide*.sh.tmpl > /dev/null'
sleep 1

key q
sleep 0.5
key q
sleep 1
check "q: quits" '! screen | grep -qF "[3] Items"'

echo
[ "$failures" -eq 0 ] && echo "PASS" || echo "$failures FAILED"
exit $(( failures > 0 ))
