#!/bin/sh
# Publishes install/install.sh to HermitCrab's secret installer gist, with the feed's read-only token baked in (John's
# choice: a new Mac then needs nothing but the one-liner). Creates the gist the first time and keeps its id in
# install/gist-id; updates that gist after. Prints the one-liner at the end.
#
#   install/publish-gist.sh            # publish
#   install/publish-gist.sh --dry-run  # build and check the published copy, touch nothing on GitHub
#
# The token comes from HERMITCRAB_FEED_TOKEN, else from NuGet.config (as .changeset/config.json's dotnet.auth reads
# it). It is never printed, and the copy that carries it lives only in a temporary folder this script deletes.

set -eu

cd "$(dirname "$0")/.."
placeholder='__HERMITCRAB_FEED_TOKEN__'
id_file=install/gist-id
dry_run=0
case "${1:-}" in
    --dry-run) dry_run=1 ;;
    '') ;;
    *)
        echo "usage: install/publish-gist.sh [--dry-run]" >&2
        exit 2
        ;;
esac

if [ -z "${HERMITCRAB_FEED_TOKEN:-}" ]; then
    HERMITCRAB_FEED_TOKEN=$(sed -n -E 's/.*key="ClearTextPassword" value="([^"]+)".*/\1/p' NuGet.config | head -n 1)
fi
[ -n "$HERMITCRAB_FEED_TOKEN" ] || {
    echo "No token: set HERMITCRAB_FEED_TOKEN, or check NuGet.config has the feed's ClearTextPassword." >&2
    exit 1
}
export HERMITCRAB_FEED_TOKEN

work=$(mktemp -d -t hermitcrab-gist)
trap 'rm -rf "$work"' EXIT
chmod 700 "$work"

# awk reads the token from its environment, so it never appears on a command line; index/substr replaces it literally.
awk -v p="$placeholder" '{
    while ((i = index($0, p)) > 0) { $0 = substr($0, 1, i - 1) ENVIRON["HERMITCRAB_FEED_TOKEN"] substr($0, i + length(p)); n++ }
    print
} END { if (n != 1) exit 3 }' install/install.sh >"$work/install.sh" || {
    echo "install/install.sh should hold the placeholder $placeholder exactly once." >&2
    exit 1
}
sh -n "$work/install.sh"
if grep -qF "$placeholder" "$work/install.sh"; then
    echo "The published copy still has the placeholder in it." >&2
    exit 1
fi
echo "Built the published install.sh, with the token in it."

if [ "$dry_run" = 1 ]; then
    echo "Dry run: nothing published."
    exit 0
fi

gist_id=$(cat "$id_file" 2>/dev/null || true)
if [ -n "$gist_id" ]; then
    gh gist edit "$gist_id" --filename install.sh "$work/install.sh"
    echo "Updated gist $gist_id."
else
    # gh makes gists secret unless given --public (recent gh has no --secret flag).
    url=$(gh gist create --desc "HermitCrab installer (macOS)" "$work/install.sh")
    gist_id=${url##*/}
    printf '%s\n' "$gist_id" >"$id_file"
    echo "Created secret gist $gist_id; its id is in $id_file. Commit that file."
fi

owner=$(gh api "gists/$gist_id" --jq .owner.login)
echo
echo "Install on a new Mac (the raw URL always serves the gist's latest version, give or take a few minutes of caching):"
echo
echo "  curl -fsSL https://gist.githubusercontent.com/$owner/$gist_id/raw/install.sh | sh"
