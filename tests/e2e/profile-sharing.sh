#!/usr/bin/env bash
# Exercise the offline CLI against two throwaway repos. Run with bash tests/e2e/profile-sharing.sh.
set -euo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
work="$(cd "$work" && pwd -P)"
trap 'rm -rf "$work"' EXIT
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$work/build.log" 2>&1 || { cat "$work/build.log"; exit 1; }
hc="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"
mkdir -p "$work/home" "$work/from" "$work/to"
cd "$work"
export HOME="$work/home" XDG_CONFIG_HOME="$work/home/config" XDG_CACHE_HOME="$work/home/cache"
export DOTNET_CLI_HOME="$work/home" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
printf 'groups: {base: {dotfiles: [.gitconfig]}}\nprofiles: {dev: {includes: [base]}}\n' > from/hermitcrab.yaml
printf 'groups: {} # keep\nprofiles: {dev: {includes: []}}\n' > to/hermitcrab.yaml
printf '[user]\n  name = Example\n' > from/dot_gitconfig
cp -R to original

exchange() {
  local expected="$1" code=0
  shift
  dotnet "$hc" groups "$@" </dev/null >out 2>err || code=$?
  if [[ $code != "$expected" ]]; then
    cat out err >&2
    echo "groups $* returned $code, expected $expected" >&2
    exit 1
  fi
}

exchange 0 --help
grep -q 'groups export' out
exchange 2 import base.json --confirm
exchange 0 export base base.json --source from
exchange 1 export base base.json --source from
exchange 0 import base.json --source to --as shared
grep -q 'name = Example' out
hash="$(awk '/^--confirm / { print $2 }' out)"
[[ ${#hash} == 64 ]]
exchange 1 import base.json --source to --as changed --confirm "$hash"
diff -r original to
exchange 0 import base.json --source to --as shared --confirm "$hash"
cmp from/dot_gitconfig to/dot_gitconfig
grep -q '# keep' to/hermitcrab.yaml
grep -q 'shared' to/hermitcrab.yaml
exchange 1 import base.json --source to --as shared
grep -q 'CONFLICT' out
printf 'new content\n' > from/dot_gitconfig
exchange 0 export base update.json --source from
exchange 1 update update.json --source to --as shared
exchange 0 update update.json --source to --as shared --replace-assets
hash="$(awk '/^--confirm / { print $2 }' out)"
exchange 0 update update.json --source to --as shared --replace-assets --confirm "$hash"
cmp from/dot_gitconfig to/dot_gitconfig
echo "Offline group sharing passed."
