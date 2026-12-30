#!/usr/bin/env bash
# End-to-end profile provisioning on a disposable macOS or Linux VM. Installs real software.
# Needs chezmoi, git, Homebrew, bash, curl, tar and network access. Never use a personal machine.
# Env:   HERMITCRAB_REF       the branch or tag to build (default main)
#        HERMITCRAB_SOURCE    a local checkout to build instead of fetching one
#        HERMITCRAB_E2E_REPO  a local disposable profile fixture
# Usage: tests/e2e/clean-vm-setup.sh
#        tests/e2e/clean-vm-setup.sh --print-fixture DIR
set -uo pipefail

write_fixture() {
  local dir="$1"
  mkdir -p "$dir/.hermitcrab/settings"
  printf 'test -f "$HOME/.hermitcrab-e2e-setting"\n' > "$dir/.hermitcrab/settings/check.sh"
  cat > "$dir/.hermitcrab/settings/apply.sh" <<'EOF'
#!/bin/sh
for jq in /opt/homebrew/bin/jq /usr/local/bin/jq /home/linuxbrew/.linuxbrew/bin/jq; do
  if [ -x "$jq" ]; then exec "$jq" -n '"set"' > "$HOME/.hermitcrab-e2e-setting"; fi
done
echo "Homebrew's jq isn't installed yet." >&2
exit 1
EOF
  cat > "$dir/hermitcrab.yaml" <<'EOF'
groups:
  base:
    cli: [jq]
    manual: {sign-in: Sign in}
    settings:
      macos:
        a-setting: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/apply.sh}
      linux:
        a-setting: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/apply.sh}
  dev:
    toolchains:
      node: {via: mise, versions: ["22", "24"], default: "24"}
profiles:
  e2e: {includes: [base, dev]}
  other: {includes: [base]}
EOF
}

if [ "${1:-}" = "--print-fixture" ]; then
  [ -n "${2:-}" ] || { echo "usage: $0 --print-fixture DIR" >&2; exit 2; }
  write_fixture "$2"
  echo "Wrote the fixture to $2. Set HERMITCRAB_E2E_REPO to this directory."
  exit 0
fi

os="$(uname -s)"
case "$os" in
  Darwin | Linux) ;;
  *) echo "SKIP: $os isn't macOS or Linux"; exit 0 ;;
esac
command -v curl > /dev/null || { echo "FAIL: curl is needed"; exit 1; }

# A runner's environment can lack TMPDIR, and the .NET SDK's first run then fails creating a named mutex (lstat("")).
export TMPDIR="${TMPDIR:-/tmp}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; failures=$((failures + 1)); fi
}

echo "== Building HermitCrab"
if [ -n "${HERMITCRAB_SOURCE:-}" ]; then
  src="$HERMITCRAB_SOURCE"
else
  ref="${HERMITCRAB_REF:-main}"
  curl -fsSL "https://github.com/hermitcrab-sh/hermitcrab/archive/$ref.tar.gz" -o "$work/hermitcrab.tar.gz" \
    || { echo "FAIL: couldn't download HermitCrab at $ref"; exit 1; }
  mkdir -p "$work/src" && tar -xzf "$work/hermitcrab.tar.gz" -C "$work/src" --strip-components=1
  src="$work/src"
fi

# The SDK global.json asks for, per user, from Microsoft's script (https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script).
curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$work/dotnet-install.sh" || { echo "FAIL: couldn't download dotnet-install.sh"; exit 1; }
bash "$work/dotnet-install.sh" --channel 10.0 --install-dir "$work/dotnet" > "$work/dotnet-install.log" 2>&1 \
  || { cat "$work/dotnet-install.log"; echo "FAIL: .NET SDK install"; exit 1; }
export DOTNET_ROOT="$work/dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# Framework-dependent, not the Native AOT binary the release ships: AOT links with clang, which comes with the Command
# Line Tools that setup is about to install, so a clean Mac can't build it yet.
"$work/dotnet/dotnet" publish "$src/src/HermitCrab.Cli" -c Release -p:PublishAot=false -o "$work/bin" > "$work/build.log" 2>&1 \
  || { tail -40 "$work/build.log"; echo "FAIL: build"; exit 1; }
hc="$work/bin/hermitcrab"
[ -x "$hc" ] || hc="$work/dotnet/dotnet $work/bin/hermitcrab.dll"

repo="${HERMITCRAB_E2E_REPO:-}"
if [ -z "$repo" ]; then
  $hc setup --yes --source "$work/not-a-repo" < /dev/null
  code=$?
  check "a missing source is refused before setup" '[ $code -eq 2 ]'
  repo="$work/fixture"
  write_fixture "$repo"
fi
repo="$(cd "$repo" && pwd -P)" || exit 1
$hc generate e2e --source "$repo" --write || exit 1
review="$($hc assign e2e --source "$repo")" || exit 1
hash="$(awk '/^Repeat with --save / {print $4}' <<<"$review")"
[[ -n "$hash" ]] && $hc assign e2e --source "$repo" --save "$hash" || exit 1
$hc setup --source "$repo" --profile e2e --yes < /dev/null 2>&1 | tee "$work/setup.log"
code=${PIPESTATUS[0]}
check "setup exits 0: everything but the manual step is set up" '[ $code -eq 0 ]'
check "setup said what it installed or found" 'grep -q "Profile e2e: finished" "$work/setup.log"'

# A new process's PATH, as a new shell has it after the shell lines.
export PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$HOME/.local/bin:$PATH"
check "chezmoi is installed" 'command -v chezmoi > /dev/null'
check "git is installed" 'command -v git > /dev/null'
check "the setting that needs jq ran, so packages installed first" '[ -f "$HOME/.hermitcrab-e2e-setting" ]'

status="$($hc status --source "$repo" --json < /dev/null 2> "$work/status.err")"
check "status --json has nothing drifted, missing or failed" \
  '! printf "%s" "$status" | grep -Eq "\"state\": \"(drifted|missing|check-failed)\""'
check "the manual step is still manual" 'printf "%s" "$status" | grep -A2 "\"id\": \"manual.sign-in\"" | grep -q "\"state\": \"manual\""'
# Without this, a status that read no repo at all would pass the nothing-drifted check above.
check "status --json read the repo (it lists the setting)" 'printf "%s" "$status" | grep -q "\"id\": \"a-setting\""'

if [ "$os" = "Linux" ]; then
  check "Homebrew is installed in /home/linuxbrew, for the Brewfile's formulae" '[ -x /home/linuxbrew/.linuxbrew/bin/brew ]'
  check "jq came from Homebrew" '[ -x /home/linuxbrew/.linuxbrew/bin/jq ]'
fi

if [ "$os" = "Darwin" ]; then
  check "Homebrew is installed" '[ -x /opt/homebrew/bin/brew ] || [ -x /usr/local/bin/brew ]'
fi
check "mise installed both requested Node versions" 'mise ls --installed node | grep -q "22\\." && mise ls --installed node | grep -q "24\\."'

echo
if [ "$failures" -eq 0 ]; then echo "PASS"; else echo "$failures check(s) failed. setup's output:"; sed 's/^/  | /' "$work/setup.log"; exit 1; fi
