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
run_cli 0 --help
grep -q 'assign' out
grep -Fq 'hermitcrab setup [--profile NAME] [--source DIR] [--yes] [--overwrite-local-changes]' out
if grep -Eq -- '--(1password|clone|init|from-machine)' out; then exit 1; fi
run_cli 2 status --source invalid --source source
mkdir -p legacy/.chezmoiscripts legacy/empty legacy/git-only/.git bin
cat > legacy/hermitcrab.yaml <<'YAML'
items:
  - id: canary
    kind: setting
    check: touch "$HOME/probed"
    apply: .chezmoiscripts/run_onchange_canary.sh
YAML
printf '#!/bin/sh\ntouch "$HOME/applied"\n' > legacy/.chezmoiscripts/run_onchange_canary.sh
printf 'brew "jq"\n' > legacy/Brewfile
cp -R legacy before-legacy
cat > bin/chezmoi <<'SH'
#!/bin/sh
if [ "$*" = "--no-tty source-path" ]; then echo "$PWD/legacy"; exit 0; fi
echo "$*" >> "$HOME/probed"
exit 1
SH
printf '#!/bin/sh\necho git >> "$HOME/probed"\nexit 1\n' > bin/git
chmod +x bin/chezmoi bin/git
mkdir -p mixed occupied
cp source/hermitcrab.yaml mixed/
printf 'items: []\n' >> mixed/hermitcrab.yaml
printf 'keep local edits\n' > occupied/Brewfile
ln -s legacy linked
for tool in brew op gh mise fnm; do cp bin/git "bin/$tool"; done
redirected() {
  local folder="$1" diagnostic="$2"
  if [[ -d "$folder" ]]; then cp -R "$folder/." snapshot; fi
  PATH="$work/bin:$PATH" run_cli 2 --source "$folder"
  grep -Fq "$diagnostic" err
  [[ ! -e "$config" && ! -e "$HOME/probed" && ! -e "$HOME/applied" && ! -e "$HERMITCRAB_PREFS_DIR" ]]
  if [[ -d snapshot ]]; then
    diff -ru snapshot "$folder"
    rm -rf snapshot
  else
    [[ ! -e "$folder" ]]
  fi
}
redirected invalid 'occupied'
redirected occupied 'occupied'
redirected legacy 'left untouched'
redirected mixed 'left untouched'
redirected linked 'without links'
redirected linked/not-created 'without links'
redirected missing 'in a terminal'
redirected legacy/empty 'in a terminal'
redirected legacy/git-only 'in a terminal'
redirected source 'in a terminal'
reject_legacy() {
  PATH="$work/bin:$PATH" run_cli "$@"
  grep -q 'items:.*groups:.*profiles:.*preview' err
  [[ ! -e "$config" && ! -e "$HOME/probed" && ! -e "$HOME/applied" ]]
  diff -ru before-legacy legacy
}
reject_legacy 2 status --source source/../legacy
reject_legacy 2 status --json
reject_legacy 2 fix --all --yes
reject_legacy 2 fix canary --source legacy --yes
reject_legacy 2 setup --source legacy --yes
reject_legacy 2 setup --yes
reject_legacy 2 assign personal --source legacy
reject_legacy 1 preview --source legacy
run_cli 2 status --source legacy/empty
grep -q 'No hermitcrab.yaml' err
for directory in linked linked/empty linked/git-only; do
  run_cli 2 status --source "$directory" --json
  grep -q 'without links' err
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
