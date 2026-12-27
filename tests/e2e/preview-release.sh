#!/bin/bash
# shellcheck disable=SC2016 # check() evals its test, written in single quotes on purpose
# Tests the preview path of .github/workflows/release.yml without GitHub: the scripts its jobs run, with a stub `gh`
# that keeps releases, assets and the `preview` tag in a folder, answers the calls publish-preview.sh makes the way the
# GitHub API does, and records every call.
#
#   1. preview-version.sh: 0.2.1 and run 57 give 0.2.2-preview.57; a suffixed version and a bad run number are refused.
#   2. check-release-assets.sh: a whole dist passes and gains SHA256SUMS; a missing archive and a damaged one fail.
#   3. publish-preview.sh, in sequence against the same stub:
#      a. the first preview: no release, no tag; after, a published prerelease `preview` holding the assets byte for
#         byte, the tag at the commit, the latest release unchanged, no draft left;
#      b. a replacement from another branch: the old release gone, the tag moved, and the calls in the safe order
#         (draft and its check, then the tag, then the old release deleted, then the draft published);
#      c. a failure while uploading: the old preview is still whole; the re-run cleans the partial draft and publishes;
#      d. a failure at the final publish, after the old one was deleted: no preview; the re-run publishes;
#      e. an older run after a newer one: refused, the newer preview untouched, nothing deleted or moved.
#
# Needs: bash, awk, sha256sum or shasum. Runs in a temporary folder; changes nothing else.
# Usage: tests/e2e/preview-release.sh   (exit 0 pass, 1 fail)
set -uo pipefail

repo_root=$(cd "$(dirname "$0")/../.." && pwd)
scripts="$repo_root/.github/scripts"
failures=0
pass() { echo "PASS: $*"; }
fail() {
    echo "FAIL: $*"
    failures=$((failures + 1))
}
# check '<shell test>' <what>: the test is eval'd here, so it is written in single quotes.
check() { if eval "$1"; then pass "$2"; else fail "$2"; fi; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/bin"

# sha256sum, which the Ubuntu runner has, from shasum where it doesn't.
if ! command -v sha256sum >/dev/null 2>&1; then
    printf '#!/bin/sh\nexec shasum -a 256 "$@"\n' >"$work/bin/sha256sum"
    chmod +x "$work/bin/sha256sum"
fi

# ---- The stub gh --------------------------------------------------------------------------------------------------
# State in $GH_STATE: releases.tsv (id, tag, draft, name, prerelease, make_latest), assets/<id>/<name>, tag (the sha
# `preview` points at), next-id, calls.log. STUB_FAIL=<text> fails the first call whose arguments contain <text>
# (with "upload" it fails `gh release create` after two assets, as a cut connection would); the failure is used up.
cat >"$work/bin/gh" <<'STUB'
#!/bin/bash
set -uo pipefail
s=$GH_STATE
printf '%s\n' "$*" >>"$s/calls.log"
die() { echo "gh: $*" >&2; exit 1; }
inject() {  # inject <what>: true once when STUB_FAIL names it
    [ -n "${STUB_FAIL:-}" ] && [[ "$1" == *"$STUB_FAIL"* ]] && [ ! -e "$s/failed" ] && touch "$s/failed"
}
row() { awk -F'\t' -v id="$1" '$1 == id' "$s/releases.tsv"; }
set_row() {  # set_row <id> <tsv line>, or no line to delete
    awk -F'\t' -v id="$1" '$1 != id' "$s/releases.tsv" >"$s/r.tmp"
    [ -n "${2:-}" ] && printf '%s\n' "$2" >>"$s/r.tmp"
    mv "$s/r.tmp" "$s/releases.tsv"
}
if [ "${1:-}" = release ] && [ "${2:-}" = create ]; then
    shift 2
    tag=$1; shift
    files=() draft=false pre=false latest='' title='' notes='' target=''
    while [ $# -gt 0 ]; do
        case "$1" in
            --draft) draft=true ;;
            --prerelease) pre=true ;;
            --latest=*) latest=${1#--latest=} ;;
            --target) target=$2; shift ;;
            --title) title=$2; shift ;;
            --notes-file) notes=$2; shift ;;
            -*) die "stub: unexpected flag $1" ;;
            *) files+=("$1") ;;
        esac
        shift
    done
    [ -n "$target" ] || die "stub: no --target"
    awk -F'\t' -v t="$tag" '$2 == t && $3 == "false"' "$s/releases.tsv" | grep -q . && die "HTTP 422: tag_name already_exists"
    id=$(cat "$s/next-id"); echo $((id + 1)) >"$s/next-id"
    printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$id" "$tag" "$draft" "$title" "$pre" "$latest" >>"$s/releases.tsv"
    cp "$notes" "$s/notes-$id.md"
    mkdir -p "$s/assets/$id"
    n=0
    for f in "${files[@]}"; do
        if [ "$n" -eq 2 ] && inject upload; then die "HTTP 502: upload of ${f##*/} failed"; fi
        cp "$f" "$s/assets/$id/"
        n=$((n + 1))
    done
    exit 0
fi
[ "${1:-}" = api ] || die "stub: unexpected command $*"
shift
method=GET paginate=false jq='' endpoint=''
fields=()
while [ $# -gt 0 ]; do
    case "$1" in
        -X) method=$2; shift ;;
        --paginate) paginate=true ;;
        --jq) jq=$2; shift ;;
        -f | -F) fields+=("$2"); shift ;;
        -*) die "stub: unexpected flag $1" ;;
        *) endpoint=$1 ;;
    esac
    shift
done
inject "$method $endpoint ${fields[*]:-}" && die "HTTP 502: Bad Gateway"
field() { for kv in "${fields[@]}"; do [ "${kv%%=*}" = "$1" ] && { printf '%s' "${kv#*=}"; return; }; done; }
repo=$STUB_REPO
case "$method $endpoint" in
    "GET repos/$repo/releases?per_page=100")
        cut -f1-4 "$s/releases.tsv" ;;
    "DELETE repos/$repo/releases/"*)
        id=${endpoint##*/}
        [ -n "$(row "$id")" ] || die "HTTP 404: Not Found"
        set_row "$id"; rm -rf "$s/assets/$id" ;;
    "GET repos/$repo/releases/"*"/assets?per_page=100")
        id=${endpoint#"repos/$repo/releases/"}; id=${id%%/*}
        for f in "$s/assets/$id"/*; do
            [ -f "$f" ] && printf '%s\t%s\tuploaded\n' "${f##*/}" "$(wc -c <"$f" | tr -d ' ')"
        done ;;
    "GET repos/$repo/releases/tags/preview")
        line=$(awk -F'\t' '$2 == "preview" && $3 == "false"' "$s/releases.tsv")
        [ -n "$line" ] || die "HTTP 404: Not Found"
        awk -F'\t' '{ printf "%s\t%s\t%s\t%s\n", $1, $3, $5, $4 }' <<<"$line" ;;
    "GET repos/$repo/releases/latest")
        line=$(awk -F'\t' '$3 == "false" && $5 == "false"' "$s/releases.tsv" | tail -n 1)
        [ -n "$line" ] || die "HTTP 404: Not Found"
        cut -f2 <<<"$line" ;;
    "PATCH repos/$repo/releases/"*)
        id=${endpoint##*/}
        line=$(row "$id"); [ -n "$line" ] || die "HTTP 404: Not Found"
        tag=$(field tag_name)
        [ -n "$tag" ] && awk -F'\t' -v t="$tag" -v id="$id" '$2 == t && $3 == "false" && $1 != id' "$s/releases.tsv" |
            grep -q . && die "HTTP 422: tag_name already_exists"
        [ "$(field draft)" = false ] && [ ! -f "$s/tag" ] && die "stub: publishing with no tag; the script must make it first"
        IFS=$'\t' read -r _ t d n p l <<<"$line"
        set_row "$id" "$(printf '%s\t%s\t%s\t%s\t%s\t%s' "$id" "${tag:-$t}" "$(field draft || true)" "$n" \
            "$(field prerelease)" "$(field make_latest)")" ;;
    "GET repos/$repo/git/ref/tags/preview")
        [ -f "$s/tag" ] || die "HTTP 404: Not Found"
        if [ -n "$jq" ]; then cat "$s/tag"; fi ;;
    "PATCH repos/$repo/git/refs/tags/preview")
        [ -f "$s/tag" ] || die "HTTP 422: Reference does not exist"
        [ "$(field force)" = true ] || die "stub: moving a tag needs force"
        field sha >"$s/tag" ;;
    "POST repos/$repo/git/refs")
        [ "$(field ref)" = refs/tags/preview ] || die "stub: unexpected ref $(field ref)"
        [ -f "$s/tag" ] && die "HTTP 422: Reference already exists"
        field sha >"$s/tag" ;;
    *) die "stub: unexpected call $method $endpoint" ;;
esac
STUB
chmod +x "$work/bin/gh"
export PATH="$work/bin:$PATH"

# ---- 1. preview-version.sh -----------------------------------------------------------------------------------------
v=$("$scripts/preview-version.sh" 0.2.1 57)
check '[ "$v" = 0.2.2-preview.57 ]' "0.2.1, run 57 -> $v"
v=$("$scripts/preview-version.sh" 1.9.9 3)
check '[ "$v" = 1.9.10-preview.3 ]' "1.9.9, run 3 -> $v"
check '! "$scripts/preview-version.sh" 1.2.0-beta.1 5 2>/dev/null' "a suffixed version is refused"
check '! "$scripts/preview-version.sh" 1.2 5 2>/dev/null' "a two-part version is refused"
check '! "$scripts/preview-version.sh" 1.2.3 "" 2>/dev/null' "an empty run number is refused"
check '! "$scripts/preview-version.sh" 1.2.3 "5; true" 2>/dev/null' "a run number that isn't digits is refused"

# ---- 2. check-release-assets.sh ------------------------------------------------------------------------------------
# make_dist <folder> <content>: the two build jobs' artifacts, merged as download-artifact merges them.
make_dist() {
    mkdir -p "$1"
    for name in hermitcrab-osx-arm64.tar.gz hermitcrab-osx-x64.tar.gz hermitcrab-win-x64.zip hermitcrab-win-arm64.zip; do
        printf '%s %s\n' "$2" "$name" >"$1/$name"
    done
    (cd "$1" && sha256sum hermitcrab-*.tar.gz >SHA256SUMS.macos && sha256sum hermitcrab-*.zip >SHA256SUMS.windows)
}
make_dist "$work/dist-ok" one
check '"$scripts/check-release-assets.sh" "$work/dist-ok" >/dev/null 2>&1' "a whole dist passes the asset check"
check '[ "$(wc -l <"$work/dist-ok/SHA256SUMS" | tr -d " ")" = 4 ] && [ ! -e "$work/dist-ok/SHA256SUMS.macos" ]' \
    "it joins the checksum files into one SHA256SUMS of four lines"
make_dist "$work/dist-missing" one
rm "$work/dist-missing/hermitcrab-win-arm64.zip"
check '! "$scripts/check-release-assets.sh" "$work/dist-missing" >/dev/null 2>&1' "a missing archive fails the check"
make_dist "$work/dist-bad" one
echo tampered >>"$work/dist-bad/hermitcrab-osx-x64.tar.gz"
check '! "$scripts/check-release-assets.sh" "$work/dist-bad" >/dev/null 2>&1' "a damaged archive fails the check"

# ---- 3. publish-preview.sh -----------------------------------------------------------------------------------------
export GH_STATE="$work/gh" STUB_REPO=hermitcrab-sh/hermitcrab REPO=hermitcrab-sh/hermitcrab
mkdir -p "$GH_STATE/assets"
echo 100 >"$GH_STATE/next-id"
# The repository's real releases, which must stay as they are.
printf '1\tv0.2.0\tfalse\tHermitCrab 0.2.0\tfalse\t\n2\tv0.2.1\tfalse\tHermitCrab 0.2.1\tfalse\t\n' >"$GH_STATE/releases.tsv"

# publish <run> <sha> <branch> <dist>: runs the script as the preview job does; its output goes to $work/out-<run>.
publish() {
    rm -f "$GH_STATE/failed"
    : >"$GH_STATE/calls.log"
    SHA=$2 REF_NAME=$3 VERSION="0.2.2-preview.$1" RUN_NUMBER=$1 RUN_URL="https://example.invalid/runs/$1" \
        "$scripts/publish-preview.sh" "$4" >"$work/out-$1" 2>&1
}
preview_row() { awk -F'\t' '$2 == "preview"' "$GH_STATE/releases.tsv"; }
drafts() { awk -F'\t' '$3 == "true"' "$GH_STATE/releases.tsv"; }
# same_assets <dist>: the published preview's assets are exactly the dist's five files.
same_assets() {
    id=$(preview_row | cut -f1)
    # shellcheck disable=SC2012 # the names are the five fixed asset names
    [ "$(LC_ALL=C ls "$GH_STATE/assets/$id" | tr '\n' ' ')" = "SHA256SUMS hermitcrab-osx-arm64.tar.gz hermitcrab-osx-x64.tar.gz hermitcrab-win-arm64.zip hermitcrab-win-x64.zip " ] || return 1
    for f in "$1"/*; do cmp -s "$f" "$GH_STATE/assets/$id/${f##*/}" || return 1; done
}
# line_of <pattern>: the first line of calls.log that matches.
line_of() { grep -n -- "$1" "$GH_STATE/calls.log" | head -n 1 | cut -d: -f1; }
latest_is_v021() { [ "$(gh api "repos/$REPO/releases/latest" --jq .tag_name)" = v0.2.1 ]; }

# a. The first preview.
make_dist "$work/dist-57" fifty-seven && "$scripts/check-release-assets.sh" "$work/dist-57" >/dev/null
if publish 57 aaaa111 main "$work/dist-57"; then pass "first preview: publishes"; else fail "first preview: exited non-zero"; cat "$work/out-57"; fi
check '[ "$(preview_row | cut -f3-6)" = "false	HermitCrab 0.2.2-preview.57	true	false" ]' \
    "first preview: one release 'preview', published, prerelease, not latest"
check 'same_assets "$work/dist-57"' "first preview: holds the five assets, byte for byte"
check '[ "$(cat "$GH_STATE/tag")" = aaaa111 ]' "first preview: the tag is created at the commit"
check 'grep -q "^api -X POST repos/$REPO/git/refs" "$GH_STATE/calls.log"' "first preview: the tag is created, not moved"
check 'latest_is_v021' "first preview: the latest release is still v0.2.1"
check '[ -z "$(drafts)" ]' "first preview: no draft is left"
# shellcheck disable=SC2034 # used by the check below
notes="$GH_STATE/notes-$(preview_row | cut -f1).md"
check 'grep -q "untested preview build" "$notes" && grep -q "0.2.2-preview.57" "$notes" && grep -q "Built from \`main\` at commit .*aaaa111" "$notes"' \
    "first preview: the notes name the version, branch and commit and say it's untested"
check 'grep -q "^release create preview-staging-57 .* --draft --prerelease --latest=false --target aaaa111 " "$GH_STATE/calls.log"' \
    "first preview: the draft is made under the staging tag, as a prerelease, not latest"

# b. A replacement, from a branch.
make_dist "$work/dist-58" fifty-eight && "$scripts/check-release-assets.sh" "$work/dist-58" >/dev/null
old_id=$(preview_row | cut -f1)
if publish 58 bbbb222 feature/x "$work/dist-58"; then pass "replacement: publishes"; else fail "replacement: exited non-zero"; cat "$work/out-58"; fi
check '[ "$(preview_row | wc -l | tr -d " ")" = 1 ] && [ "$(preview_row | cut -f3-6)" = "false	HermitCrab 0.2.2-preview.58	true	false" ]' \
    "replacement: one preview, the new one"
check 'same_assets "$work/dist-58"' "replacement: holds the new assets"
check '[ ! -d "$GH_STATE/assets/$old_id" ] && [ -z "$(awk -F"\t" -v id="$old_id" "\$1 == id" "$GH_STATE/releases.tsv")" ]' \
    "replacement: the old preview release is gone"
check '[ "$(cat "$GH_STATE/tag")" = bbbb222 ]' "replacement: the tag moved to the new commit"
create=$(line_of '^release create') assets=$(line_of '/assets?per_page') tagmove=$(line_of 'PATCH repos/.*/git/refs/tags/preview')
delete=$(line_of "DELETE repos/$REPO/releases/$old_id") publish_at=$(line_of 'draft=false')
check '[ -n "$create" ] && [ "$create" -lt "$assets" ] && [ "$assets" -lt "$tagmove" ] && [ "$tagmove" -lt "$delete" ] && [ "$delete" -lt "$publish_at" ]' \
    "replacement: draft, check, tag, delete the old, publish, in that order (lines $create $assets $tagmove $delete $publish_at)"
check 'latest_is_v021' "replacement: the latest release is still v0.2.1"
check 'grep -q "Built from \`feature/x\`" "$GH_STATE/notes-$(preview_row | cut -f1).md"' "replacement: the notes name the branch"

# c. The upload fails part way: the old preview must be whole, then a re-run publishes.
make_dist "$work/dist-59" fifty-nine && "$scripts/check-release-assets.sh" "$work/dist-59" >/dev/null
if STUB_FAIL=upload publish 59 cccc333 main "$work/dist-59"; then fail "upload failure: exited 0"; else pass "upload failure: exits non-zero"; fi
check 'same_assets "$work/dist-58" && [ "$(cat "$GH_STATE/tag")" = bbbb222 ]' "upload failure: the old preview is whole and the tag unmoved"
check '[ "$(drafts | cut -f2)" = preview-staging-59 ]' "upload failure: leaves a partial draft"
if publish 59 cccc333 main "$work/dist-59"; then pass "upload failure: the re-run publishes"; else fail "upload failure: the re-run failed"; cat "$work/out-59"; fi
check '[ -z "$(drafts)" ] && same_assets "$work/dist-59" && [ "$(cat "$GH_STATE/tag")" = cccc333 ]' \
    "upload failure: after the re-run, no draft, the new assets, the tag moved"

# d. The final publish fails, after the old preview was deleted: no preview, then a re-run publishes.
make_dist "$work/dist-60" sixty && "$scripts/check-release-assets.sh" "$work/dist-60" >/dev/null
if STUB_FAIL=draft=false publish 60 dddd444 main "$work/dist-60"; then fail "publish failure: exited 0"; else pass "publish failure: exits non-zero"; fi
check '[ -z "$(awk -F"\t" "\$2 == \"preview\"" "$GH_STATE/releases.tsv")" ] && [ "$(drafts | cut -f2)" = preview-staging-60 ]' \
    "publish failure: no preview, the draft kept for the re-run to replace"
check 'grep -q "^gh: HTTP 502\|HTTP 502" "$work/out-60"' "publish failure: the error is in the job's log"
if publish 60 dddd444 main "$work/dist-60"; then pass "publish failure: the re-run publishes"; else fail "publish failure: the re-run failed"; cat "$work/out-60"; fi
check '[ -z "$(drafts)" ] && [ "$(preview_row | cut -f3-6)" = "false	HermitCrab 0.2.2-preview.60	true	false" ] && same_assets "$work/dist-60"' \
    "publish failure: after the re-run, the new preview and no draft"

# e. An older run, finishing after a newer one, is refused.
make_dist "$work/dist-55" fifty-five && "$scripts/check-release-assets.sh" "$work/dist-55" >/dev/null
if publish 55 eeee555 old-branch "$work/dist-55"; then fail "older run: exited 0"; else pass "older run: exits non-zero"; fi
check 'grep -q "from run 60, later than this run (55)" "$work/out-55"' "older run: says why"
check '[ "$(preview_row | cut -f4)" = "HermitCrab 0.2.2-preview.60" ] && same_assets "$work/dist-60" && [ "$(cat "$GH_STATE/tag")" = dddd444 ]' \
    "older run: the newer preview is untouched"
check '! grep -q "DELETE\|PATCH\|POST\|release create" "$GH_STATE/calls.log"' "older run: nothing created, deleted or moved"
check '[ "$(awk -F"\t" "\$2 ~ /^v/" "$GH_STATE/releases.tsv" | cut -f2 | tr "\n" " ")" = "v0.2.0 v0.2.1 " ]' \
    "the real releases were never touched"

echo
if [ "$failures" -eq 0 ]; then echo "All passed."; else echo "$failures failed."; fi
[ "$failures" -eq 0 ]
