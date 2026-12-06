#!/bin/sh
# Installs HermitCrab on a Mac, with nothing but what a new Mac has (curl, and unzip or ditto):
#
#   curl -fsSL <url-of-this-script> | sh
#
# It fetches the native package for this Mac (HermitCrab.osx-arm64 or HermitCrab.osx-x64) from HermitCrab's private
# feedz feed, puts its `hermitcrab` binary in ~/.local/bin, adds that folder to PATH if it isn't on it, and offers to
# set the Mac up (opening HermitCrab, or `hermitcrab setup` with HERMITCRAB_SETUP_ARGS). Running it again upgrades in
# place. See docs/installing.md.
#
# Environment:
#   HERMITCRAB_VERSION         a version to install instead of the newest stable one
#   HERMITCRAB_FEED_TOKEN      the feed's read token; wins over the one baked into a published copy
#   HERMITCRAB_INSTALL_DIR     where to put the binary (default ~/.local/bin)
#   HERMITCRAB_SETUP           1: run `hermitcrab setup` without asking; 0: don't offer to set the Mac up
#   HERMITCRAB_SETUP_ARGS      arguments for `hermitcrab setup`, e.g. the spec repo to clone; without them, a yes
#                              opens HermitCrab, whose first run asks for the repo
#   HERMITCRAB_NO_MODIFY_PATH  1: don't touch shell startup files
#   HERMITCRAB_FEED            another NuGet v3 service index to install from, for testing
#
# Everything is inside main, called on the last line, so a download cut short runs nothing.

set -u

FEED_TOKEN_BAKED='__HERMITCRAB_FEED_TOKEN__'
DEFAULT_FEED='https://f.feedz.io/example-user/packages/nuget/index.json'

say() { printf '%s\n' "$*"; }
fail() {
    printf 'hermitcrab install: %s\n' "$*" >&2
    exit 1
}

# The environment's token, else the one publish-gist.sh baked in. The check is split so publishing doesn't rewrite it.
token() {
    if [ -n "${HERMITCRAB_FEED_TOKEN:-}" ]; then
        printf '%s' "$HERMITCRAB_FEED_TOKEN"
    elif [ "$FEED_TOKEN_BAKED" != "__HERMITCRAB_FEED""_TOKEN__" ]; then
        printf '%s' "$FEED_TOKEN_BAKED"
    fi
}

host_of() { printf '%s' "$1" | sed -E 's#^[a-z]+://([^/]+).*#\1#'; }

# fetch URL FILE: downloads URL to FILE with the feed's credentials. Returns 4 for a 404; fails saying why otherwise.
# The token goes to curl in a config on stdin, never on a command line where `ps` would show it.
fetch() {
    code=$(printf 'user = "feedz:%s"\n' "$(token)" | curl -sS -L --proto "$protocols" --retry 2 --connect-timeout 20 \
        -K - -o "$2" -w '%{http_code}' "$1" 2>"$work/curl.err") ||
        fail "couldn't reach $(host_of "$1"): $(sed 's/^curl: ([0-9]*) //' "$work/curl.err"). Check the network connection."
    case "$code" in
        2??) ;;
        401 | 403) fail "the feed refused the token (HTTP $code). Set HERMITCRAB_FEED_TOKEN to a current feedz read token." ;;
        404) return 4 ;;
        *) fail "the feed answered HTTP $code for $1." ;;
    esac
}

rid() {
    [ "$(uname -s)" = Darwin ] || fail "only macOS is supported yet; this is $(uname -s)."
    # A shell running under Rosetta says x86_64; on Apple silicon the arm64 binary is the one to have.
    if [ "$(sysctl -n hw.optional.arm64 2>/dev/null)" = 1 ]; then
        printf 'osx-arm64'
    else
        case "$(uname -m)" in
            x86_64) printf 'osx-x64' ;;
            *) fail "this Mac's $(uname -m) processor isn't supported." ;;
        esac
    fi
}

# The PackageBaseAddress (flat container) out of a service index: one resource object per line, then the one whose
# @type is PackageBaseAddress/3.0.0.
package_base() {
    tr -d '\n\r' <"$1" | tr '{}' '\n\n' | grep '"PackageBaseAddress/3\.0\.0"' | head -n 1 |
        sed -E 's/.*"@id"[[:space:]]*:[[:space:]]*"([^"]+)".*/\1/' | sed 's#/*$##'
}

# The newest stable version in a flat-container index ({"versions":["0.1.0",...]}); prereleases have a '-'.
newest_stable() {
    tr -d '\n\r ' <"$1" | sed -E 's/.*"versions":\[([^]]*)\].*/\1/' | tr ',' '\n' | tr -d '"' |
        sed 's/+.*//' | grep -E '^[0-9]+(\.[0-9]+)*$' | sort -t. -k1,1n -k2,2n -k3,3n -k4,4n | tail -n 1
}

unpack() {
    if command -v unzip >/dev/null 2>&1; then
        unzip -q -o "$1" -d "$2"
    else
        ditto -x -k "$1" "$2"
    fi
}

# The startup file a new shell of the user's reads.
rc_file() {
    case "$(basename "${SHELL:-/bin/zsh}")" in
        bash) printf '%s' "$HOME/.bash_profile" ;;
        fish) printf '%s' "${XDG_CONFIG_HOME:-$HOME/.config}/fish/conf.d/hermitcrab.fish" ;;
        sh) printf '%s' "$HOME/.profile" ;;
        *) printf '%s' "${ZDOTDIR:-$HOME}/.zshrc" ;;
    esac
}

add_to_path() {
    dir=$1
    case ":${PATH:-}:" in *":$dir:"*) return 0 ;; esac
    shown=$dir
    case "$dir" in "$HOME"/*) shown="\$HOME${dir#"$HOME"}" ;; esac
    if [ "${HERMITCRAB_NO_MODIFY_PATH:-0}" = 1 ]; then
        say "$dir isn't on PATH. To use hermitcrab by name, add it: export PATH=\"$shown:\$PATH\""
        return 0
    fi
    file=$(rc_file)
    case "$file" in
        *.fish) line="fish_add_path -g \"$shown\"" ;;
        *) line="export PATH=\"$shown:\$PATH\"" ;;
    esac
    if [ -f "$file" ] && grep -qF "$line" "$file"; then
        say "$file already puts $dir on PATH; a new terminal will find hermitcrab."
        return 0
    fi
    mkdir -p "$(dirname "$file")" && printf '\n# Added by the HermitCrab installer\n%s\n' "$line" >>"$file" ||
        fail "hermitcrab is installed, but $file couldn't be written to put $dir on PATH."
    say "Added $dir to PATH in $file. Open a new terminal, or run: export PATH=\"$shown:\$PATH\""
}

# stdin is this script's pipe, so questions are asked on /dev/tty, when there is one.
has_tty() { (: </dev/tty) 2>/dev/null; }

# The terminal's own device (/dev/ttys003), for what hermitcrab reads from. macOS can't poll /dev/tty, so the TUI opened
# on it never sees the terminal's answers to its startup queries and draws nothing.
tty_device() {
    t=$(ps -o tty= -p $$ 2>/dev/null | tr -d ' ')
    if [ -n "$t" ] && [ -c "/dev/$t" ]; then printf '/dev/%s' "$t"; else printf '/dev/tty'; fi
}

setup() {
    bin=$1
    case "${HERMITCRAB_SETUP:-}" in
        0) return 0 ;;
        1) ;;
        *)
            if ! has_tty; then
                say "Run 'hermitcrab' in a terminal to set this Mac up."
                return 0
            fi
            printf 'Set this Mac up with HermitCrab now? [y/N] ' >/dev/tty
            read -r answer </dev/tty || answer=
            case "$answer" in
                y | Y | yes | Yes) ;;
                *)
                    say "Run 'hermitcrab' when you're ready."
                    return 0
                    ;;
            esac
            # With no repo named, HermitCrab itself does it: it checks its prerequisites, then its first run asks for
            # the spec repo. It needs the terminal for stdin and stdout; stdin here is this script's pipe. exec skips
            # the EXIT trap, so the temporary folder goes first.
            if [ -z "${HERMITCRAB_SETUP_ARGS:-}" ]; then
                terminal=$(tty_device)
                rm -rf "$work"
                trap - EXIT
                exec "$bin" <"$terminal" >"$terminal"
            fi
            ;;
    esac
    say ""
    # HERMITCRAB_SETUP_ARGS is a list of arguments, so it is split on purpose.
    # shellcheck disable=SC2086
    if has_tty; then
        "$bin" setup ${HERMITCRAB_SETUP_ARGS:-} <"$(tty_device)"
    else
        "$bin" setup ${HERMITCRAB_SETUP_ARGS:-} </dev/null
    fi
    code=$?
    if [ "$code" -ne 0 ]; then
        say "hermitcrab is installed; hermitcrab setup stopped with exit code $code."
        exit "$code"
    fi
}

main() {
    target=$(rid) || exit 1
    command -v curl >/dev/null 2>&1 || fail "curl isn't installed."
    [ -n "${HOME:-}" ] || fail "HOME isn't set."
    [ -n "$(token)" ] ||
        fail "there's no feed token. Set HERMITCRAB_FEED_TOKEN to a feedz read token, or use the published installer, which carries one."

    feed=${HERMITCRAB_FEED:-$DEFAULT_FEED}
    protocols='=https'
    # Only a feed given for testing may be plain http (a local one).
    if [ -n "${HERMITCRAB_FEED:-}" ]; then protocols='=https,http'; fi

    work=$(mktemp -d -t hermitcrab) || fail "couldn't create a temporary folder."
    trap 'rm -rf "$work"' EXIT
    trap 'exit 130' INT TERM

    id="HermitCrab.$target"
    lower=$(printf '%s' "$id" | tr '[:upper:]' '[:lower:]')

    fetch "$feed" "$work/index.json" || fail "there's no NuGet feed at $feed."
    base=$(package_base "$work/index.json")
    [ -n "$base" ] || fail "$feed isn't a NuGet v3 feed: it has no PackageBaseAddress."

    version=${HERMITCRAB_VERSION:-}
    if [ -z "$version" ]; then
        fetch "$base/$lower/index.json" "$work/versions.json" || fail "the feed has no $id package yet."
        version=$(newest_stable "$work/versions.json")
        [ -n "$version" ] || fail "the feed has no stable version of $id yet."
    fi
    vlower=$(printf '%s' "$version" | tr '[:upper:]' '[:lower:]')

    say "Downloading $id ${version}..."
    fetch "$base/$lower/$vlower/$lower.$vlower.nupkg" "$work/package.nupkg" || fail "the feed has no $id $version."
    mkdir "$work/package" && unpack "$work/package.nupkg" "$work/package" || fail "the package didn't unzip."
    found=$(find "$work/package/tools" -type f -name hermitcrab 2>/dev/null | head -n 1)
    [ -n "$found" ] || fail "$id $version has no hermitcrab binary in it."

    dir=${HERMITCRAB_INSTALL_DIR:-$HOME/.local/bin}
    mkdir -p "$dir" || fail "couldn't create $dir."
    bin="$dir/hermitcrab"
    # Copied beside the old one, then renamed over it, so a hermitcrab that's running keeps its file.
    cp "$found" "$bin.new" && chmod 755 "$bin.new" || fail "couldn't write to $dir."
    xattr -d com.apple.quarantine "$bin.new" 2>/dev/null || true
    mv -f "$bin.new" "$bin" || fail "couldn't replace $bin."

    installed=$("$bin" --version 2>&1) || fail "$bin was installed but doesn't run: $installed"
    say "Installed $installed to $bin"
    add_to_path "$dir"
    setup "$bin"
}

main "$@"
