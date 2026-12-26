# Installing HermitCrab

HermitCrab is one native binary, `hermitcrab`, with no .NET runtime to install. It runs on macOS, on Apple silicon
and on Intel Macs. Other platforms aren't released yet ([Releasing: platforms](releasing.md#platforms)).

## The one-liner

On any Mac, even a brand-new one with no Homebrew or git:

```bash
curl -fsSL https://hermitcrab.sh/install.sh | sh
```

The website serves `install/install.sh` from this repository as it is. The installer:

1. picks the archive for this Mac, `hermitcrab-osx-arm64.tar.gz` or `hermitcrab-osx-x64.tar.gz` (arm64 on Apple
   silicon, even from a terminal running under Rosetta);
2. downloads it and `SHA256SUMS` from the latest
   [GitHub Release](https://github.com/hermitcrab-sh/hermitcrab/releases), or from the release `HERMITCRAB_VERSION`
   names, and stops without installing anything if the archive's checksum doesn't match;
3. puts the `hermitcrab` binary in `~/.local/bin`, replacing an older one in place;
4. adds `~/.local/bin` to PATH in the shell's startup file (`~/.zshrc`, `~/.bash_profile`, fish's `conf.d`) if it
   isn't on PATH already, and says so;
5. runs `hermitcrab --version`, then, in a terminal, asks whether to set the Mac up. A yes opens HermitCrab, which
   installs its own prerequisites (Homebrew, git, chezmoi) and then, on its first run, asks for the spec repo. With
   `HERMITCRAB_SETUP_ARGS` it runs `hermitcrab setup` with those arguments instead.

Running it again upgrades in place. It needs only curl, tar and shasum, which every Mac has. When something goes
wrong (no network, no such release, a checksum that doesn't match, an unsupported machine) it says what and exits
non-zero. When `hermitcrab setup` stops, the installer exits with setup's code (2: no spec repo given or found).

| Variable | What it does |
| --- | --- |
| `HERMITCRAB_VERSION` | Install this version (`1.2.3` or `v1.2.3`) instead of the latest release. |
| `HERMITCRAB_SETUP` | `1`: run `hermitcrab setup` without asking, with no terminal needed. `0`: don't offer to set the Mac up. |
| `HERMITCRAB_SETUP_ARGS` | Arguments for `hermitcrab setup`, e.g. the spec repo: `HERMITCRAB_SETUP_ARGS=you/dotfiles`. A yes then runs `hermitcrab setup` with them rather than opening HermitCrab. |
| `HERMITCRAB_INSTALL_DIR` | Install somewhere other than `~/.local/bin`. |
| `HERMITCRAB_NO_MODIFY_PATH` | `1`: leave the shell's startup files alone. |
| `HERMITCRAB_RELEASE_BASE` | For testing: a folder URL (`https:`, `http:` or `file:`) holding the archives and `SHA256SUMS`, used instead of GitHub. `HERMITCRAB_VERSION` is then ignored. |

Variables go after the pipe, on `sh`:

```bash
curl -fsSL https://hermitcrab.sh/install.sh | HERMITCRAB_SETUP=1 HERMITCRAB_SETUP_ARGS=you/dotfiles sh
```

To read the script before running it:

```bash
curl -fsSL https://hermitcrab.sh/install.sh -o install.sh
less install.sh
sh install.sh
```

## Downloading it yourself

Each release has the same three files, under names that don't change from one release to the next:

| File | What it is |
| --- | --- |
| [`hermitcrab-osx-arm64.tar.gz`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/hermitcrab-osx-arm64.tar.gz) | `hermitcrab` for Apple silicon Macs. |
| [`hermitcrab-osx-x64.tar.gz`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/hermitcrab-osx-x64.tar.gz) | `hermitcrab` for Intel Macs. |
| [`SHA256SUMS`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/SHA256SUMS) | The SHA-256 of each archive. |

`https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/<file>` is always the newest release;
`https://github.com/hermitcrab-sh/hermitcrab/releases/download/v1.2.3/<file>` is one release. Each archive holds the
`hermitcrab` binary and `LICENSE` at its root, with no folder around them. From a terminal:

```bash
base=https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download
curl -fsSLO "$base/hermitcrab-osx-arm64.tar.gz"
curl -fsSLO "$base/SHA256SUMS"
shasum -a 256 -c SHA256SUMS --ignore-missing
tar -xzf hermitcrab-osx-arm64.tar.gz
mkdir -p ~/.local/bin && mv hermitcrab ~/.local/bin/
```

### macOS Gatekeeper

The binaries are not signed with an Apple Developer ID or notarized by Apple yet. What that means depends on how the
file arrived:

- **Through the one-liner, or curl as above: nothing.** curl doesn't mark what it downloads as quarantined, so
  Gatekeeper never checks it and `hermitcrab` just runs.
- **Through a browser: a block.** Safari, Chrome and the rest mark the download as quarantined, and the Finder passes
  the mark on to the binary it unpacks. The first `hermitcrab` then stops with "Apple could not verify “hermitcrab” is
  free of malware" (older macOS: "cannot be opened because the developer cannot be verified"). To allow it, either
  open System Settings → Privacy & Security and click **Open Anyway** for `hermitcrab` after the first attempt, or
  remove the mark before running it:

  ```bash
  xattr -d com.apple.quarantine ~/.local/bin/hermitcrab
  ```

  Check `SHA256SUMS` first: the quarantine is the only thing that stood between the download and running it.

## Building from source

With the .NET 10 SDK (the version `global.json` names) and Xcode's command line tools, on a Mac:

```bash
git clone https://github.com/hermitcrab-sh/hermitcrab.git
cd hermitcrab
rid="osx-$(uname -m | sed 's/x86_64/x64/')"   # osx-arm64 on Apple silicon, osx-x64 on Intel
dotnet publish src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -r "$rid"
src/HermitCrab.Cli/bin/Release/net10.0/$rid/publish/hermitcrab --version
```

That is the release build: one Native AOT binary in `publish/`, which you can copy anywhere. A plain
`dotnet run --project src/HermitCrab.Cli` runs it in place without the ahead-of-time compile.

## Testing the installer

To try a change to `install/install.sh` without a release, build an archive, serve it, and install into a throwaway
home:

```bash
# The archive the installer will look for: arm64 on Apple silicon, even in a shell running under Rosetta.
rid=osx-arm64; [ "$(/usr/sbin/sysctl -n hw.optional.arm64 2>/dev/null)" = 1 ] || rid=osx-x64
dotnet publish src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -r "$rid"
mkdir -p /tmp/hc-release /tmp/hc-home
COPYFILE_DISABLE=1 tar -czf "/tmp/hc-release/hermitcrab-$rid.tar.gz" -C "src/HermitCrab.Cli/bin/Release/net10.0/$rid/publish" hermitcrab
(cd /tmp/hc-release && shasum -a 256 hermitcrab-*.tar.gz > SHA256SUMS)
HOME=/tmp/hc-home HERMITCRAB_RELEASE_BASE=file:///tmp/hc-release HERMITCRAB_SETUP=0 sh install/install.sh
```

`tests/e2e/install-clean-mac.sh` runs it end to end on a clean Mac: a piped install, a new login shell finding
`hermitcrab`, a re-run, and, in a terminal, the yes that opens HermitCrab on its prerequisites screen and then its
first-run screen. It changes the real `~/.local/bin` and `~/.zshrc`, so run it only on a throwaway VM. By default it
installs the latest release; set `HERMITCRAB_RELEASE_BASE` to test archives of your own.
