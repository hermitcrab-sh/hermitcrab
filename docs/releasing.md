# Releasing HermitCrab

HermitCrab ships as downloads on [GitHub Releases](https://github.com/hermitcrab-sh/hermitcrab/releases): one Native
AOT `hermitcrab` binary per platform, with no .NET runtime to install, which `install/install.sh` on macOS and
`install/install.ps1` on Windows (served by the website as `https://hermitcrab.sh/install.sh` and `/install.ps1`)
download and install. It is on no NuGet feed.

The binary is the CLI project, `src/HermitCrab.Cli`. It already contains the TUI (`hermitcrab` with no command opens
it), so one executable covers both.

## What a release carries

Five files, under names with no version in them, so that
`https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/<name>` always serves the newest release. The
website and the installer link to these exact names: renaming one breaks them.

| Asset | What it is |
| --- | --- |
| `hermitcrab-osx-arm64.tar.gz` | `hermitcrab` for Apple silicon, and `LICENSE`, at the archive's root. |
| `hermitcrab-osx-x64.tar.gz` | `hermitcrab` for Intel Macs, and `LICENSE`, at the archive's root. |
| `hermitcrab-win-x64.zip` | `hermitcrab.exe` for x64 Windows, `conpty.dll`, `x64\OpenConsole.exe`, `arm64\OpenConsole.exe` and `LICENSE`, at the archive's root. |
| `hermitcrab-win-arm64.zip` | The same for Arm64 Windows. |
| `SHA256SUMS` | The SHA-256 of all four archives, which the installers check before installing. |

A version with a prerelease suffix
(`1.2.0-beta.1`) is released as a GitHub prerelease, which `releases/latest` skips.

## Platforms

macOS, on Apple silicon (`osx-arm64`) and Intel (`osx-x64`), and Windows, on x64 (`win-x64`) and Arm64
(`win-arm64`). A platform is released only once it is shown to build and run in CI:

- **Windows** builds with Native AOT once `src/HermitCrab.Cli/WindowsAot.targets` lets Vanara's two known trim
  warnings through ([windows.md](windows.md)). The release smoke-tests the x64 binary on the Windows runner; the
  Arm64 one is cross-compiled there and checked for its architecture, not run. The test suite still runs on macOS
  only: `HermitCrab.Tui.Tests` has Windows-only failures ([windows.md: tests on Windows](windows.md#tests-on-windows)).
- **Linux** built in an earlier release run, but nothing runs on it in CI: the test suite runs on macOS only, and the
  terminal pane's pty shim (`src/HermitCrab.Cli/Native/PortaPty`) is linked into the binary on macOS only, so a Linux
  build would need the shim beside it or linked in the same way.

To add one: get it building and its tests running on its own runner, then add a job to `build` in
`.github/workflows/release.yml` that publishes `-r <rid>`, smoke-tests the binary where it runs, and makes
`hermitcrab-<rid>.tar.gz` (a `.zip` for Windows) and its own `SHA256SUMS.<os>` lines; add the asset to the release
job's check, its join of the checksum files, and the installer's `rid()`. On Linux, build on the oldest Ubuntu to
support (the binary links the build machine's glibc: Ubuntu 22.04 gives glibc 2.35).

## How a release runs

```mermaid
graph LR
  A["shiprig release (your Mac)"] -->|"version, commit, tag v1.2.3, push"| B["tag on GitHub"]
  B --> C["test (macOS)"]
  B --> D["build: AOT binary per Mac, archives, checksums"]
  B --> W["build-windows: AOT exe per Windows, zips, checksums"]
  C --> E["release: GitHub Release v1.2.3 with the archives and SHA256SUMS"]
  D --> E
  W --> E
```

- **Locally**, `shiprig release` (`.changeset/release.jsonc`) consumes the changesets, bumps `<Version>` in the Cli
  csproj, writes `src/HermitCrab.Cli/CHANGELOG.md`, commits, tags `v<version>` and pushes after asking. It builds and
  publishes nothing itself.
- **The tag** starts `.github/workflows/release.yml`:
  1. `version` checks that the tag is on `main` and matches the csproj's `<Version>`.
  2. `test` runs the whole suite on macOS.
  3. `build` runs `dotnet publish -r osx-arm64` and `-r osx-x64` on one macOS runner (Native AOT compiles only for
     the OS it runs on; the arm64 runner links x64 too). It smoke-tests the binaries (`--version` must say the
     tag's version, `info` must run, the x64 one under Rosetta when the runner has it), checks each is one file of
     the right architecture, then makes the archives and their lines of `SHA256SUMS` (`SHA256SUMS.macos`).
  4. `build-windows` runs `dotnet publish -r win-x64` and `-r win-arm64` on one Windows runner, whose Visual Studio
     links Arm64 too. It smoke-tests the x64 exe (`--version` and `info`, as on macOS), checks that each publish
     folder holds exactly `hermitcrab.exe`, `conpty.dll`, `x64\OpenConsole.exe` and `arm64\OpenConsole.exe`, each
     built for the right processor, then zips each folder with `LICENSE` and writes `SHA256SUMS.windows`.
  5. `release`, the only job that can write to the repository (`contents: write`), joins the two checksum files into
     `SHA256SUMS`, checks the five assets and their checksums, takes the version's section of the changelog as the notes, and creates the GitHub Release: as a
     draft with its assets, then published, so `releases/latest` never points at a release still uploading.
- Run by hand from the Actions tab (`workflow_dispatch`), the workflow tests and builds, and uploads the assets as
  `release-assets-macos` and `release-assets-windows` workflow artifacts (each with its own `SHA256SUMS.<os>`), and
  releases nothing.

No secrets are needed: the release job uses the workflow's own `GITHUB_TOKEN`.

## Cutting a release

From an up-to-date `main` with a clean working tree:

```bash
git switch main && git pull
shiprig status --verbose          # what will release, at which version
shiprig release --dry-run         # the plan; nothing runs
shiprig release                   # version, commit, tag, then asks before pushing
```

Then watch the **Release** run in the Actions tab. When it's green the release is on the
[releases page](https://github.com/hermitcrab-sh/hermitcrab/releases), and the installer installs it.

### Changesets

A PR that changes what users get adds a changeset:

```bash
shiprig add -p HermitCrab --bump patch -m "What changed, for the person reading the changelog."
```

### shiprig and NuGet

shiprig sees the Cli csproj as a .NET package, and has no setting that makes a .NET package tag-only: `shiprig
publish` would pack it and push it to nuget.org. So the release pipeline has no `publish` step (and no `release`
step: the GitHub Release is the workflow's, made once the binaries exist), and `.changeset/config.json` turns trusted
publishing off, so a stray `shiprig publish` has no credential to push with. Don't run `shiprig publish`.

### When a release fails

- **Before the push** (local steps): fix it, then `shiprig release --from <step>` as shiprig prints.
- **In CI, before `release`**: nothing was released. Fix it on `main`, then either delete the tag and release again
  (`git push --delete origin v1.2.3`, `git tag -d v1.2.3`), or release the fix as the next version.
- **In CI, during `release`**: re-run the failed job. It finds the release if it was already made and replaces its
  assets.
- **Rehearsing**: `shiprig release --rehearse` runs `version` for real (the csproj's `<Version>`,
  `src/HermitCrab.Cli/CHANGELOG.md`, the changesets it consumes) and commits, tags and pushes nothing. On a clean
  `main`, `git restore .` undoes it. To rehearse the build, run the workflow by hand.

### Building locally

The same binary as CI, for the Mac you're on. `global.json` pins the SDK to .NET 10 (never 11); if `dotnet --version`
says no 10.0 SDK is found, install the latest .NET 10 SDK, as CI's `setup-dotnet` does from the same file.

```bash
rid="osx-$(uname -m | sed 's/x86_64/x64/')"   # osx-arm64 on Apple silicon, osx-x64 on Intel
dotnet publish src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -r "$rid"
src/HermitCrab.Cli/bin/Release/net10.0/$rid/publish/hermitcrab --version
```

[Testing the installer](installing.md#testing-the-installer) turns that into an archive and installs it the way a
release would.

## Signing and notarization

The binaries are not signed with a Developer ID or notarized, so a copy downloaded with a browser is blocked by
Gatekeeper until the user allows it; the one-liner is not affected ([Installing: macOS
Gatekeeper](installing.md#macos-gatekeeper)). (Each binary carries the ad-hoc signature the linker adds, which Apple
silicon needs to run it at all.) Signing would take:

1. An Apple Developer Program membership and a **Developer ID Application** certificate for it.
2. In `build`: import the certificate into a temporary keychain from two secrets (the `.p12`, base64, and its
   password), then `codesign --sign "Developer ID Application: …" --options runtime --timestamp` each binary before
   archiving.
3. Notarize: zip each signed binary and `xcrun notarytool submit --wait` it, with an App Store Connect API key (three
   more secrets: key, key id, issuer). A bare binary can't have its ticket stapled, so Gatekeeper checks it with
   Apple online on first run.
4. `SHA256SUMS` then covers the signed archives.

## Repository settings

The workflow refuses a tag whose commit isn't on `main`, but that check lives in the workflow file, so it only catches
mistakes: anyone who can push could change it on a branch. Two settings close that gap:

- **A tag ruleset** (Settings → Rules → Rulesets → New tag ruleset): target `v*`, restrict creations, updates and
  deletions, and bypass for repository admins only. Then only an admin can make the tag that releases.
- **An environment for the release job**: an environment `release` that only `v*` tags may deploy to, and
  `environment: release` on the workflow's `release` job. Environments are free on public repositories.

While only the maintainer has push access, the `main` check is enough; add both before adding any collaborator.

## Before the first public release

Release v0.1.0 went out before the switch to GitHub Releases, so it has a tag and no GitHub Release; the first public
release is the next version, made by a plain `shiprig release`.

1. Make the repository public: release downloads from a private repository need a GitHub sign-in, so the installer
   and the website's links would fail.
2. Optionally rehearse: Actions → Release → Run workflow on `main`, which builds everything and releases nothing.
3. `shiprig release`.
