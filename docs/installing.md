# Installing on a new machine

On a brand-new Mac, with no .NET, Homebrew or git, one command installs HermitCrab:

```bash
curl -fsSL https://gist.githubusercontent.com/<owner>/<gist-id>/raw/install.sh | sh
```

`install/publish-gist.sh` prints the exact line (see [Publishing the installer](#publishing-the-installer)). Only
macOS is supported for now, on Apple silicon and Intel; elsewhere the script says so and stops.

The installer:

1. picks the package for this Mac, `HermitCrab.osx-arm64` or `HermitCrab.osx-x64` (arm64 on Apple silicon, even from
   a terminal running under Rosetta);
2. asks the feed's NuGet v3 service index for the newest stable version, unless `HERMITCRAB_VERSION` names one;
3. downloads that `.nupkg`, takes the native `hermitcrab` binary out of it, and puts it in `~/.local/bin`;
4. adds `~/.local/bin` to PATH in the shell's startup file (`~/.zshrc`, `~/.bash_profile`, fish's `conf.d`) if it
   isn't on PATH already, and says so;
5. runs `hermitcrab --version`, then, in a terminal, asks whether to set the Mac up. A yes opens HermitCrab, which
   installs its own prerequisites (Homebrew, git, chezmoi) and then, on its first run, asks for the spec repo. With
   `HERMITCRAB_SETUP_ARGS` it runs `hermitcrab setup` with those arguments instead.

Running it again upgrades in place. It needs only curl and unzip (or ditto), which every Mac has. When something goes
wrong (no network, a refused token, an unsupported machine) it says what and exits non-zero. When `hermitcrab setup`
stops, the installer exits with setup's code (2: no spec repo given or found).

| Variable | What it does |
| --- | --- |
| `HERMITCRAB_VERSION` | Install this version instead of the newest stable one. |
| `HERMITCRAB_SETUP` | `1`: run `hermitcrab setup` without asking, with no terminal needed. `0`: don't offer to set the Mac up. |
| `HERMITCRAB_SETUP_ARGS` | Arguments for `hermitcrab setup`, e.g. the spec repo: `HERMITCRAB_SETUP_ARGS=example-user`. A yes then runs `hermitcrab setup` with them rather than opening HermitCrab. |
| `HERMITCRAB_INSTALL_DIR` | Install somewhere other than `~/.local/bin`. |
| `HERMITCRAB_NO_MODIFY_PATH` | `1`: leave the shell's startup files alone. |
| `HERMITCRAB_FEED_TOKEN` | The feed's read token; wins over the one the published copy carries. |
| `HERMITCRAB_FEED` | Another NuGet v3 service index, for testing; may be plain http (a local feed). |

Variables go after the pipe, on `sh`:

```bash
curl -fsSL <url> | HERMITCRAB_SETUP=1 HERMITCRAB_SETUP_ARGS=example-user sh
```

## The token

The feed is private, so the installer needs a feedz read token. In the repo, `install/install.sh` holds a placeholder
and reads `HERMITCRAB_FEED_TOKEN`. The **published copy in the gist carries the read-only token baked in**, by John's
choice, so a new Mac needs nothing but the one-liner. The token is the one already committed in `NuGet.config`: it
can read the feed and cannot push. The gist is secret (unlisted), not private: anyone with its URL can read it.
To revoke the token, replace it in feedz and `NuGet.config` and publish the gist again.

## Publishing the installer

```bash
install/publish-gist.sh --dry-run   # build the published copy and check it; nothing leaves the machine
install/publish-gist.sh             # create or update the gist, then print the one-liner
```

It takes the token from `HERMITCRAB_FEED_TOKEN`, or else from `NuGet.config`, the same way as `dotnet.auth` in
`.changeset/config.json`. The copy that carries the token is written only to a temporary folder, which the script
deletes. The first run creates a secret gist and writes its id to `install/gist-id`, to commit. Later runs update
that gist. The raw URL serves the gist's latest version, give or take a few minutes of caching.

Publish again after changing `install/install.sh`. A new HermitCrab release needs no new installer, since the
installer always looks up the newest version.

## Testing the installer

`tests/e2e/install-clean-mac.sh` runs it on a clean Mac against the real feed: a piped install, a new login shell
finding `hermitcrab`, a re-run, and, in a terminal, the yes that opens HermitCrab on its prerequisites screen and
then its first-run screen. It changes `~/.local/bin` and `~/.zshrc`, so run it only on a throwaway VM
(`mac-vm`), with `HERMITCRAB_FEED_TOKEN` set.

When HermitCrab goes public ([Going public](releasing.md#going-public)), the token goes, and so does the gist: the
installer can then live in the repo itself.
