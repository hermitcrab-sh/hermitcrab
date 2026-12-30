#!/usr/bin/env bash
# Clone confirmation and cancellation with an isolated Git stand-in. No network access.
# Usage: tests/e2e/tui-welcome.sh
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
for tool in tmux dotnet; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done

work="$(mktemp -d)"
home="$(cd "$work" && pwd -P)"
source_repo="$home/new"
fixture_tmux() { tmux -S "$home/hc.sock" -f /dev/null "$@"; }
session="hermitcrab-tui-welcome-$$"
trap 'fixture_tmux kill-session -t "$session" 2> /dev/null; rm -rf "$home"' EXIT
mkdir -p "$home/bin" "$home/.config/chezmoi"
printf 'export TOKEN=not-to-be-copied\n' > "$home/.zshrc"
printf '[diff]\n    pager = "less"\n' > "$home/.config/chezmoi/chezmoi.toml"
cp "$home/.config/chezmoi/chezmoi.toml" "$home/before"
cat > "$home/bin/git" <<'SH'
#!/bin/sh
case " $* " in
  *" clone "*)
    echo "$*" >> "$HOME/cloned"
    for destination do :; done
    [ "$destination" != . ] || destination="$PWD"
    case "$destination" in *..*) exit 1 ;; "$HOME"/*) ;; *) exit 1 ;; esac
    mkdir -p "$destination/.git"
    printf 'groups: {base: {cli: [git]}}\nprofiles: {demo: {includes: [base]}}\n' > "$destination/hermitcrab.yaml"
    ;;
  *" --version "*) echo "git version 2.45" ;;
  *) exit 1 ;;
esac
SH
chmod +x "$home/bin/git"
log="$home/build.log"
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
tui="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

failures=0
screen() { fixture_tmux capture-pane -p -t "$session"; }
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; screen | sed 's/^/      | /'; failures=$((failures + 1)); fi
}
key() { fixture_tmux send-keys -t "$session" "$@"; sleep 0.4; }
wait_for() { for _ in $(seq 1 ${2:-120}); do screen | grep -qF -- "$1" && return 0; sleep 0.25; done; return 1; }

start_welcome() {
  fixture_tmux new-session -d -s "$session" -x 156 -y 42 \
    env HOME="$home" USERPROFILE="$home" XDG_CONFIG_HOME="$home/.config" HERMITCRAB_PREFS_DIR="$home/prefs" \
    PATH="$home/bin:$PATH" GIT_ALLOW_PROTOCOL=file dotnet "$tui" --source "$source_repo"
}
start_welcome
check "welcome offers a blank profile" 'wait_for "Create a profile" && screen | grep -qF "b Blank"'
open_clone() {
  key w
  key Down
  key Enter
  fixture_tmux send-keys -t "$session" -l "https://example.invalid/team/dotfiles.git"
  key Enter
  wait_for "y Clone here" || { screen; exit 1; }
}
open_clone
check "typing the remote did not clone" '[[ ! -e "$home/cloned" ]]'
key Escape
check "cancellation leaves the destination alone" '[[ ! -e "$home/cloned" && ! -e "$source_repo/hermitcrab.yaml" ]]'
# Start from a fresh screen even if cancellation returned to the URL field.
fixture_tmux kill-session -t "$session"
start_welcome
wait_for "Create a profile" || exit 1
open_clone
key y
check "confirmed clone opens preview" 'wait_for "Preview · demo"'
check "one clone, no config or dotfile edits" '[[ $(wc -l < "$home/cloned") -eq 1 ]] && cmp "$home/before" "$home/.config/chezmoi/chezmoi.toml" && grep -q not-to-be-copied "$home/.zshrc"'
check "clone does not run setup" '[[ ! -e "$source_repo/fleet" && ! -e "$source_repo/.hermitcrab/generated" ]]'
exit $(( failures > 0 ))
