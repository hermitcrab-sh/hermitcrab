#!/usr/bin/env bash
# Fill a partial preview under the release-preview lock. Windows builds need both Macs.
# Apple Silicon builds need Intel and both Windows archives. Keep the original builders
# in the notes, even across alternating partial publications and draft recovery.
#
# Usage: carry-macos-assets.sh <dist folder>
# Environment: REPO (owner/name), RUN_NUMBER, GH_TOKEN for gh. PREVIEW_BUILD=macos-arm64
# selects the Apple Silicon build. Unset means Windows-only. GITHUB_OUTPUT receives
# intel (Intel Mac origin) and from (Windows origin for Apple builds, Apple Silicon
# origin for Windows builds). If the swap left no preview, retry from this run's own
# preview-staging-macos-arm64-<run> or preview-staging-<run> draft, respectively.
set -euo pipefail

dist=${1:?usage: carry-macos-assets.sh <dist folder>}
: "${REPO:?}" "${RUN_NUMBER:?}"

arm=hermitcrab-osx-arm64.tar.gz
intel=hermitcrab-osx-x64.tar.gz
windows=(hermitcrab-win-x64.zip hermitcrab-win-arm64.zip)
if [ "${PREVIEW_BUILD:-}" = macos-arm64 ]; then
    staging="preview-staging-macos-arm64-$RUN_NUMBER"
    carry=("$intel" "${windows[@]}")
    (cd "$dist" && sha256sum "$arm" | cmp - SHA256SUMS.macos) || {
        echo "::error::missing Apple Silicon archive or invalid SHA256SUMS.macos"; exit 1; }
    [ ! -e "$dist/SHA256SUMS.windows" ] || { echo "::error::unexpected $dist/SHA256SUMS.windows"; exit 1; }
else
    staging="preview-staging-$RUN_NUMBER"
    carry=("$arm" "$intel")
    [ ! -e "$dist/SHA256SUMS.macos" ] || { echo "::error::unexpected $dist/SHA256SUMS.macos"; exit 1; }
fi
patterns=()
for archive in "${carry[@]}"; do
    [ ! -e "$dist/$archive" ] || { echo "::error::$dist/$archive is there already"; exit 1; }
    patterns+=(--pattern "$archive")
done

# Only a missing release allows a retry from this run's own draft.
found() {
    local out
    if out=$(gh release view "$1" --repo "$REPO" --json name --jq .name 2>&1); then printf '%s' "$out"; return; fi
    [[ "$out" == *"release not found"* ]] || { echo "::error::gh release view $1: $out" >&2; exit 1; }
}
tag=preview
name=$(found "$tag")
if [ -z "$name" ]; then
    tag=$staging
    name=$(found "$tag")
    [ -n "$name" ] || {
        echo "::error::there is no published preview to carry archives from. Run with platforms=all to build them."
        exit 1
    }
    echo "There is no published preview; this run is recovering from its own draft ($tag)."
fi
body=$(gh release view "$tag" --repo "$REPO" --json body --jq .body | tr -d '\r')
echo "Carrying archives over from '$name' ($tag)"

from=$(mktemp -d)
trap 'rm -rf "$from"' EXIT
gh release download "$tag" --repo "$REPO" --dir "$from" "${patterns[@]}" --pattern SHA256SUMS

# Match literal names and the complete line, including the two spaces. Never pass
# downloaded paths to sha256sum. Reject duplicates even if only one line is valid.
[ "$(awk 'END {print NR}' "$from/SHA256SUMS")" = 4 ] || { echo "::error::expected four checksums"; exit 1; }
for archive in "$arm" "$intel" "${windows[@]}"; do
    line=$(awk -v n="$archive" 'length($1)==64 && $1 ~ /^[0-9a-f]+$/ && $0 == $1 "  " n {print}' "$from/SHA256SUMS")
    [ -n "$line" ] || { echo "::error::missing checksum for $archive"; exit 1; }
done
for archive in "${carry[@]}"; do
    [ -f "$from/$archive" ] || { echo "::error::the preview '$name' has no $archive"; exit 1; }
    line=$(cd "$from" && sha256sum "$archive")
    grep -Fx -- "$line" "$from/SHA256SUMS" >>"$from/verified" || {
        echo "::error::the preview's archives don't match its SHA256SUMS"; exit 1; }
done
for archive in "${carry[@]}"; do cp "$from/$archive" "$dist/"; done
grep -F '  hermitcrab-osx-' "$from/verified" >>"$dist/SHA256SUMS.macos"
if [ "${PREVIEW_BUILD:-}" = macos-arm64 ]; then
    grep -F '  hermitcrab-win-' "$from/verified" >"$dist/SHA256SUMS.windows"
fi

# Older Windows-only previews have one shared Mac line. Split it on first use.
built_by=$(sed -n 's/^- Built by //p' <<<"$body" | head -n 1)
origin() {
    local key=$1 platform=$2 source
    source=$(sed -n "s/^- $platform: //p" <<<"$body" | head -n 1)
    if [ -z "$source" ] && [ "$platform" != Windows ]; then
        source=$(sed -n 's/^- Mac archives: //p' <<<"$body" | head -n 1)
    fi
    if [ -z "$source" ]; then
        source="carried over from \`${name#HermitCrab }\`${built_by:+, built by $built_by}"
    fi
    echo "- $platform: $source"
    if [ -n "${GITHUB_OUTPUT:-}" ]; then printf '%s=- %s: %s\n' "$key" "$platform" "$source" >>"$GITHUB_OUTPUT"; fi
}
origin intel "Intel Mac"
if [ "${PREVIEW_BUILD:-}" = macos-arm64 ]; then
    origin from Windows
else
    origin from "Apple Silicon"
fi
