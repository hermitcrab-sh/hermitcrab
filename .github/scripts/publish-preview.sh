#!/usr/bin/env bash
# Publishes a checked dist folder (check-release-assets.sh) as the rolling GitHub prerelease tagged `preview`, which
# the installers' --preview installs (docs/releasing.md#preview-builds). Each preview replaces the one before, under
# the same five asset names a release has, so .../releases/download/preview/<name> is always the newest preview. It is
# always a prerelease and never latest, so .../releases/latest/... and an ordinary install never see it.
#
# Usage: publish-preview.sh <dist folder>
# Environment (both preview publishers set these; never interpolated into the script):
#   REPO        owner/name          SHA         the commit built      REF_NAME    the branch (or tag) it was built from
#   VERSION     0.2.2-preview.57    RUN_NUMBER  57                    RUN_URL     the workflow run's page
#   GH_TOKEN    for gh, with contents: write
#   CARRIED_FROM, INTEL_FROM  optional origin lines for the two carried platforms
#
# In this order, which keeps the gap small and makes a re-run safe:
#   1. Check ordering before any mutation, including cleanup of a recovery draft.
#   2. Reserve a separate staging name when recovering without a published preview.
#   3. Stage all five assets under preview-staging-<run> or preview-staging-macos-arm64-<run>.
#      Check GitHub holds each one, whole.
#      A draft creates no tag and nobody downloads it, so this can take as long as it takes.
#   4. Point the `preview` tag at SHA, creating it the first time.
#   5. Delete the published preview release. Its tag stays.
#   6. Publish the draft as `preview`: tag preview, prerelease, not latest. Verify it before retiring old drafts.
# Until step 5 the old preview serves in full. Between 5 and 6, two API calls apart, .../download/preview/... is a 404,
# which the installers report as "no preview build". An install that straddles the swap gets the new SHA256SUMS and an
# old archive (or the reverse), which fails its checksum check and installs nothing. A failure at any step leaves either
# the old preview whole or no preview, and the next run (or a re-run of this one) starts again at step 1.
set -euo pipefail

dist=${1:?usage: publish-preview.sh <dist folder>}
: "${REPO:?}" "${SHA:?}" "${REF_NAME:?}" "${VERSION:?}" "${RUN_NUMBER:?}" "${RUN_URL:?}"
carried=${CARRIED_FROM:-}
intel=${INTEL_FROM:-}
[[ "$carried$intel" != *$'\n'* ]] || { echo "::error::expected single-line origins"; exit 1; }

tag=preview
workflow=${PREVIEW_BUILD:-release}
staging="preview-staging-$RUN_NUMBER"
built="all platforms"
if [ "$workflow" = macos-arm64 ]; then
    staging="preview-staging-macos-arm64-$RUN_NUMBER"
    built="Apple Silicon"
elif [ -n "$carried" ]; then
    built="Windows"
fi
title="HermitCrab $VERSION"
# The asset contract, as check-release-assets.sh checks it.
assets=(hermitcrab-osx-arm64.tar.gz hermitcrab-osx-x64.tar.gz hermitcrab-win-x64.zip hermitcrab-win-arm64.zip SHA256SUMS)
files=()
for name in "${assets[@]}"; do
    [ -f "$dist/$name" ] || { echo "::error::missing $dist/$name"; exit 1; }
    files+=("$dist/$name")
done

# Every release, drafts included: id, tag, draft, name, one per line.
releases() { gh api --paginate "repos/$REPO/releases?per_page=100" --jq '.[] | [.id, .tag_name, .draft, .name] | @tsv'; }

# Run numbers are local to each workflow. Across workflows compare original creation
# times (unchanged on retry). GitHub timestamps have second precision, so fail closed
# on a tie. A run ID identifies a run for lookup only.
timestamp='[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z'
order_pattern="^<!-- preview-order: (release|macos-arm64) ([0-9]+) ($timestamp) -->$"
created_at() {
    local stamp
    stamp=$(gh api "repos/$REPO/actions/runs/$1" --jq .created_at) || return 1
    [[ "$stamp" =~ ^$timestamp$ ]] || return 1
    printf '%s' "$stamp"
}
created=$(created_at "${RUN_URL##*/}")
check_order() {
    local body previous old_run stamp url
    body=$(gh release view "$1" --repo "$REPO" --json body --jq .body | tr -d '\r')
    previous=$(awk '/preview-order:/ {print}' <<<"$body")
    if [ -n "$previous" ]; then
        [[ "$previous" =~ $order_pattern ]] || { echo "::error::invalid preview order for $2"; exit 1; }
        previous=${BASH_REMATCH[1]} old_run=${BASH_REMATCH[2]} stamp=${BASH_REMATCH[3]}
    else
        # Before the second publisher only release.yml wrote rolling previews.
        previous=release
        old_run=$(sed -n 's/.*-preview\.\([0-9][0-9]*\)$/\1/p' <<<"$2")
        [ -n "$old_run" ] || { echo "::error::unknown preview order for $2"; exit 1; }
        if [ "$workflow" != release ]; then
            url=$(sed -n 's/^- Built by //p' <<<"$body")
            [[ "${url##*/}" =~ ^[0-9]+$ ]] || { echo "::error::missing original run"; exit 1; }
            stamp=$(created_at "${url##*/}")
        fi
    fi
    if [ "$previous" = "$workflow" ]; then
        if [ "$old_run" -gt "$RUN_NUMBER" ]; then
            echo "::error::the preview is already '$2', from run $old_run, later than this run ($RUN_NUMBER)"
            exit 1
        fi
    elif [[ ! "$created" > "$stamp" ]]; then
        echo "::error::the preview '$2' is from another workflow started at or after this run. Dispatch again."
        exit 1
    fi
}

listing=$(releases)
old_id='' old_name='' staged=false
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$release_tag" = "$tag" ] && [ "$draft" = false ]; then old_id=$id old_name=$name; fi
    if [ "$release_tag" = "$staging" ] && [ "$draft" = true ]; then staged=true; fi
done <<<"$listing"
if [ -n "$old_id" ]; then check_order "$tag" "$old_name"; fi
# With no published preview, the original staging draft can be the only copy of
# carried archives. A failed retry can replace its own upload, never that original.
cleanup=()
replace=''
if [ -z "$old_id" ] && [ "$staged" = true ]; then staging="$staging-retry"; fi
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$draft" = true ] && [[ "$release_tag" =~ ^preview-staging-(macos-arm64-)?[0-9]+(-retry)?$ ]]; then
        if [ -z "$old_id" ]; then check_order "$release_tag" "$name"; fi
        if [ "$release_tag" = "$staging" ]; then
            replace=$id
        else
            cleanup+=("$id")
        fi
    fi
done <<<"$listing"
if [ -n "$replace" ]; then gh api -X DELETE "repos/$REPO/releases/$replace" >/dev/null; fi

# 3. The new preview, as a draft with every asset.
notes=$(mktemp)
trap 'rm -f "$notes"' EXIT
server=${GITHUB_SERVER_URL:-https://github.com}
cat >"$notes" <<EOF
**An untested preview build, not a release.** It may be broken. Each new preview build replaces this one.

- Version: \`$VERSION\` (built here for $built)
- Built from \`$REF_NAME\` at commit $server/$REPO/commit/$SHA
- Built by $RUN_URL${carried:+
$carried}${intel:+
$intel}

<!-- preview-order: $workflow $RUN_NUMBER $created -->

To install it, on a Mac:

\`\`\`sh
curl -fsSL https://hermitcrab.sh/preview.sh | sh
\`\`\`

On Windows, in PowerShell:

\`\`\`powershell
irm https://hermitcrab.sh/preview.ps1 | iex
\`\`\`

To go back to the released version, run the ordinary install line from https://hermitcrab.sh/docs/install/.
EOF

echo "Creating the draft '$title' ($staging) at $SHA"
gh release create "$staging" "${files[@]}" --draft --prerelease --latest=false --target "$SHA" \
    --title "$title" --notes-file "$notes"

draft_id=''
listing=$(releases)
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$release_tag" = "$staging" ] && [ "$draft" = true ]; then draft_id=$id; fi
done <<<"$listing"
[ -n "$draft_id" ] || { echo "::error::the draft $staging isn't among the releases after creating it"; exit 1; }

uploaded=$(gh api "repos/$REPO/releases/$draft_id/assets?per_page=100" --jq '.[] | [.name, .size, .state] | @tsv')
for name in "${assets[@]}"; do
    size=$(wc -c <"$dist/$name" | tr -d ' ')
    line=$(awk -F'\t' -v n="$name" '$1 == n' <<<"$uploaded")
    [ "$line" = "$name"$'\t'"$size"$'\t'uploaded ] || {
        echo "::error::the draft's $name is '${line:-missing}', not $size bytes uploaded"; exit 1; }
done
echo "The draft holds all ${#assets[@]} assets."

# 4. The tag, at the commit built. A lightweight tag, moved by force: it is only ever "the newest preview".
if gh api "repos/$REPO/git/ref/tags/$tag" >/dev/null 2>&1; then
    gh api -X PATCH "repos/$REPO/git/refs/tags/$tag" -f sha="$SHA" -F force=true >/dev/null
else
    gh api -X POST "repos/$REPO/git/refs" -f ref="refs/tags/$tag" -f sha="$SHA" >/dev/null
fi
echo "Tag $tag is at $SHA."

# 5 and 6. The swap.
if [ -n "$old_id" ]; then
    gh api -X DELETE "repos/$REPO/releases/$old_id" >/dev/null
    echo "Deleted the old preview, '$old_name'."
fi
gh api -X PATCH "repos/$REPO/releases/$draft_id" -f tag_name="$tag" -F draft=false -F prerelease=true \
    -f make_latest=false >/dev/null

# What GitHub now says.
published=$(gh api "repos/$REPO/releases/tags/$tag" --jq '[.id, .draft, .prerelease, .name] | @tsv')
[ "$published" = "$draft_id"$'\t'false$'\t'true$'\t'"$title" ] || {
    echo "::error::the $tag release is '$published', not the published prerelease '$title' (id $draft_id)"; exit 1; }
at=$(gh api "repos/$REPO/git/ref/tags/$tag" --jq '.object.sha')
[ "$at" = "$SHA" ] || { echo "::error::tag $tag is at $at, not $SHA"; exit 1; }
latest=$(gh api "repos/$REPO/releases/latest" --jq '.tag_name' 2>/dev/null || true)
[ "$latest" != "$tag" ] || { echo "::error::GitHub marks the preview as the latest release"; exit 1; }
for id in ${cleanup[@]+"${cleanup[@]}"}; do
    gh api -X DELETE "repos/$REPO/releases/$id" >/dev/null
done
echo "Published '$title' as the $tag prerelease, at $SHA. The latest release is still ${latest:-none}."
