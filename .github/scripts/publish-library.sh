#!/usr/bin/env bash
# Publishes a signed library file as the one asset of the rolling GitHub prerelease tagged `library`, which installed
# copies of HermitCrab download once a day (docs/releasing.md#library-updates). Each publish replaces the one before,
# under the same asset name, so .../releases/download/library/hermitcrab-library.signed is always the newest. It is
# always a prerelease and never latest, so .../releases/latest/... and the installers never see it.
#
# Usage: publish-library.sh <signed file>
# Environment (library.yml sets them; never interpolated into the script):
#   REPO        owner/name    SHA       the commit it's published from    RUN_NUMBER, RUN_URL    the workflow run
#   GH_TOKEN    for gh, with contents: write
#
# In this order, the one publish-preview.sh uses, which keeps the old library whole until the new one is uploaded and
# makes a re-run safe:
#   1. Check the file against the keys in this commit's LibraryKeys.cs. Nothing signed by a key HermitCrab doesn't
#      know is uploaded, though HermitCrab would refuse it anyway.
#   2. If a library is published already: stop, having done nothing, when it's this same file; fail when this one's
#      serial isn't higher, since HermitCrab would refuse it.
#   3. Delete any draft an earlier, failed run left (tag library-staging-<run>).
#   4. Create a draft under the tag library-staging-<run> with the file, and check GitHub holds it whole.
#   5. Point the `library` tag at SHA, creating it the first time.
#   6. Delete the published library release. Its tag stays.
#   7. Publish the draft as `library`: prerelease, not latest. Then check that's what GitHub has, byte for byte.
# Between 6 and 7, two API calls apart, the download is a 404; HermitCrab counts that as a failed check and tries
# again the next day.
set -euo pipefail

file=${1:?usage: publish-library.sh <signed file>}
: "${REPO:?}" "${SHA:?}" "${RUN_NUMBER:?}" "${RUN_URL:?}"
[ -f "$file" ] || { echo "::error::missing $file"; exit 1; }

tag=library
asset=hermitcrab-library.signed
staging="library-staging-$RUN_NUMBER"
[ "$(basename "$file")" = "$asset" ] || { echo "::error::the file must be named $asset, the name HermitCrab downloads"; exit 1; }

signing() { dotnet run --file tools/library-signing.cs -- "$@"; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# 1. The signature, against the keys in this commit.
signing verify "$file"

# Every release, drafts included: id, tag, draft, name, one per line.
releases() { gh api --paginate "repos/$REPO/releases?per_page=100" --jq '.[] | [.id, .tag_name, .draft, .name] | @tsv'; }

# 2. What's published now, if anything.
listing=$(releases)
old_id=''
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$release_tag" = "$tag" ] && [ "$draft" = false ]; then old_id=$id; fi
done <<<"$listing"
if [ -n "$old_id" ]; then
    mkdir "$work/published"
    if gh release download "$tag" --repo "$REPO" --pattern "$asset" --dir "$work/published"; then
        if cmp -s "$file" "$work/published/$asset"; then
            echo "This library is published already; nothing to do."
            exit 0
        fi
        signing verify "$file" --newer-than "$work/published/$asset"
    else
        echo "The $tag release has no $asset to compare with; publishing over it."
    fi
else
    echo "There is no library release yet."
fi

# 3. Drafts a failed run left behind. Only one library job runs at a time (library.yml's concurrency group).
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$draft" = true ] && [[ "$release_tag" == library-staging-* ]]; then
        echo "Deleting the draft '$name' ($release_tag) an earlier run left"
        gh api -X DELETE "repos/$REPO/releases/$id" >/dev/null
    fi
done <<<"$listing"

# 4. The new release, as a draft holding the file.
summary=$(signing verify "$file" | tail -n 1)
server=${GITHUB_SERVER_URL:-https://github.com}
cat >"$work/notes" <<EOF
**The library of settings and recipes that installed copies of HermitCrab download, not a release of HermitCrab.**
Each new library replaces this one. HermitCrab uses it only when its signature matches a key built into HermitCrab.

- $summary
- Published from commit $server/$REPO/commit/$SHA
- Published by $RUN_URL
EOF
title="HermitCrab library"
gh release create "$staging" "$file" --draft --prerelease --latest=false --target "$SHA" --title "$title" --notes-file "$work/notes"

draft_id=''
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$release_tag" = "$staging" ] && [ "$draft" = true ]; then draft_id=$id; fi
done <<<"$(releases)"
[ -n "$draft_id" ] || { echo "::error::the draft $staging isn't among the releases after creating it"; exit 1; }
size=$(wc -c <"$file" | tr -d ' ')
line=$(gh api "repos/$REPO/releases/$draft_id/assets?per_page=100" --jq '.[] | [.name, .size, .state] | @tsv')
[ "$line" = "$asset"$'\t'"$size"$'\t'uploaded ] || { echo "::error::the draft holds '${line:-nothing}', not $asset at $size bytes, uploaded"; exit 1; }

# 5. The tag, at the commit published from. A lightweight tag, moved by force: it is only ever "the newest library".
if gh api "repos/$REPO/git/ref/tags/$tag" >/dev/null 2>&1; then
    gh api -X PATCH "repos/$REPO/git/refs/tags/$tag" -f sha="$SHA" -F force=true >/dev/null
else
    gh api -X POST "repos/$REPO/git/refs" -f ref="refs/tags/$tag" -f sha="$SHA" >/dev/null
fi

# 6 and 7. The swap.
if [ -n "$old_id" ]; then
    gh api -X DELETE "repos/$REPO/releases/$old_id" >/dev/null
fi
gh api -X PATCH "repos/$REPO/releases/$draft_id" -f tag_name="$tag" -F draft=false -F prerelease=true -f make_latest=false >/dev/null

# What GitHub now says, and serves.
published=$(gh api "repos/$REPO/releases/tags/$tag" --jq '[.id, .draft, .prerelease] | @tsv')
[ "$published" = "$draft_id"$'\t'false$'\t'true ] || { echo "::error::the $tag release is '$published', not the published prerelease $draft_id"; exit 1; }
at=$(gh api "repos/$REPO/git/ref/tags/$tag" --jq '.object.sha')
[ "$at" = "$SHA" ] || { echo "::error::tag $tag is at $at, not $SHA"; exit 1; }
latest=$(gh api "repos/$REPO/releases/latest" --jq '.tag_name' 2>/dev/null || true)
[ "$latest" != "$tag" ] || { echo "::error::GitHub marks the library as the latest release"; exit 1; }
mkdir "$work/served"
gh release download "$tag" --repo "$REPO" --pattern "$asset" --dir "$work/served"
cmp "$file" "$work/served/$asset" || { echo "::error::GitHub serves a different $asset from the one uploaded"; exit 1; }
echo "Published the library ($summary) as the $tag prerelease, at $SHA. The latest release is still ${latest:-none}."
