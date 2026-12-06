# Releasing HermitCrab

HermitCrab ships as one .NET tool, `HermitCrab`, on the **private** feedz.io feed
`https://f.feedz.io/example-user/packages/nuget/index.json`. Never nuget.org, and no GitHub release binaries, until it goes
public ([below](#going-public)).

The tool is the CLI project, `src/HermitCrab.Cli`. It already contains the TUI (`hermitcrab` with no command opens
it), so one executable covers both. It is packaged the .NET 10 way for native tools
([RID-specific tools](https://learn.microsoft.com/dotnet/core/tools/rid-specific-tools)):

| Package | What it is |
| --- | --- |
| `HermitCrab` | The top-level package `dotnet tool install` asks for. A few KB: it names the platform packages below. |
| `HermitCrab.<rid>` | `hermitcrab` compiled with Native AOT for one platform, with no .NET runtime to install. About 8 MB. |

The platforms are `osx-arm64` and `osx-x64` (`ToolPackageRuntimeIdentifiers` in
`src/HermitCrab.Cli/HermitCrab.Cli.csproj`). On any other platform `dotnet tool install` finds no package for the
machine and fails.

### macOS only, for now

Releases are macOS-only until Windows builds. The first release run (v0.1.0) packed all four macOS and Linux packages,
but `dotnet pack -r win-x64` failed in Native AOT compilation: Vanara (`Vanara.Core`, `Vanara.PInvoke.Shared`), which
Consolonia.PlatformSupport uses for the Windows console, produces trim warnings, and `TreatWarningsAsErrors` turns
their IL2104 summaries into errors. That is tracked separately, as the Foxcraft bug an internal issue ("Windows Native AOT
build fails on Vanara trim warnings"). Linux packed fine in that run but is left out for now
too.

To widen again: add the RIDs back to `ToolPackageRuntimeIdentifiers` (`win-x64;win-arm64;linux-x64;linux-arm64`) and
uncomment their entries in the `pack-native` matrix of `.github/workflows/release.yml`. Both are needed: `publish`
checks that every RID the csproj names has a package. On Linux the binary needs glibc 2.35 or newer (Ubuntu 22.04,
Debian 12), because CI builds it on Ubuntu 22.04.

## How a release runs

```mermaid
graph LR
  A["shiprig release (your Mac)"] -->|"version, commit, tag v1.2.3, push"| B["tag on GitHub"]
  B --> C["test (macOS)"]
  B --> D["pack-native: one AOT package per RID, on each OS"]
  C --> E["publish: pack HermitCrab, push all to feedz"]
  D --> E
```

- **Locally**, `shiprig release` (`.changeset/release.jsonc`) consumes the changesets, bumps `<Version>` in the Cli
  csproj, writes `src/HermitCrab.Cli/CHANGELOG.md`, commits, tags `v<version>` and pushes after asking. It publishes
  nothing itself.
- **The tag** starts `.github/workflows/release.yml`:
  1. `version` checks that the tag matches the csproj's `<Version>`.
  2. `test` runs the whole suite on macOS.
  3. `pack-native` runs `dotnet pack -r <rid>` on a runner of each OS, because Native AOT compiles only for the OS
     it runs on. One macOS runner builds both macOS packages, the only ones for now
     ([above](#macos-only-for-now)). Each job runs its native binary's `--version` and
     `info` as a smoke test.
  4. `publish` packs the top-level `HermitCrab` package, checks that every platform package is present, and pushes
     them to feedz with `--skip-duplicate`, the top-level package last. A user who installs before the platform
     package for their machine is on the feed gets a failed install, so it has to come last.
- Run by hand from the Actions tab (`workflow_dispatch`), the workflow builds and uploads every package as a
  `packages` artifact and pushes nothing.

## One-time setup: the `FEEDZ_API_KEY` secret

The workflow pushes with the repository secret **`FEEDZ_API_KEY`**. It needs to be:

- a feedz.io API token for the **example-user** organisation with permission to **push** packages to the **`packages`**
  feed (feedz.io → example-user → Settings → API Keys / tokens);
- stored in GitHub as a repository secret named exactly `FEEDZ_API_KEY`: hermitcrab-sh/hermitcrab → Settings →
  Secrets and variables → Actions → New repository secret. A secret, not a variable. (An environment secret
  instead, once the `feedz` environment below exists.)

A dedicated token for this repository is better than reusing the one on your Mac, so it can be revoked alone. The
workflow reads it only in the push step, and Actions masks it in the logs.

The workflow refuses a tag whose commit isn't on `main`, but that check lives in the workflow file, so it only catches
mistakes: anyone who can push could change it on a branch, and any branch's workflow can read a repository secret.
Two repository settings close that gap:

- **A tag ruleset** (Settings → Rules → Rulesets → New tag ruleset): target `v*`, restrict creations, updates and
  deletions, and bypass for repository admins only. Then only you can make the tag that publishes.
- **An environment for the key**, if the organisation's plan offers environments for private repositories (GitHub
  Team or Pro): create an environment `feedz` that only `v*` tags may deploy to, move `FEEDZ_API_KEY` into it as an
  environment secret, and add `environment: feedz` to the workflow's `publish` job. A branch's workflow then can't
  read the key at all.

Restoring needs no secret: `NuGet.config` carries the feed's read-only token (for `Avalloy.Base`).

## Cutting a release

From an up-to-date `main` with a clean working tree:

```bash
git switch main && git pull
shiprig status --verbose          # what will release, at which version
shiprig release --dry-run         # the plan; nothing runs
shiprig release                   # version, commit, tag, then asks before pushing
```

Then watch the **Release** run in the Actions tab. When it's green the version is on feedz.

### The first release (0.1.0)

The workflow hasn't run yet. Before the first tag, run it once by hand: Actions → Release → Run workflow on `main`.
That packs on every runner, including the arm64 ones, and pushes nothing. (`gh workflow run release.yml --ref main`
does the same from a terminal.)

The csproj already says 0.1.0, which has never shipped, so a plain `shiprig release` would bump past it. Release the
version on disk instead, with the pending changesets as its notes:

```bash
git switch main && git pull
shiprig version --release-as HermitCrab=0.1.0
shiprig release --from commit
```

`--release-as` refuses if `v0.1.0` exists as a tag or 0.1.0 is already on the feed. It asks feedz using the read-only
token from `NuGet.config` (`dotnet.auth` in `.changeset/config.json`).

### Changesets

A PR that changes what users get adds a changeset:

```bash
shiprig add -p HermitCrab --bump patch -m "What changed, for the person reading the changelog."
```

### When a release fails

- **Before the push** (local steps): fix it, then `shiprig release --from <step>` as shiprig prints.
- **In CI, before `publish`**: nothing reached feedz. Fix it on `main`, then either delete the tag and release again
  (`git push --delete origin v1.2.3`, `git tag -d v1.2.3`), or release the fix as the next version.
- **In CI, during `publish`**: re-run the failed job. `--skip-duplicate` skips what is already on the feed.
- **Rehearsing**: `shiprig release --rehearse` runs `version` for real (the csproj's `<Version>`,
  `src/HermitCrab.Cli/CHANGELOG.md`, the changesets it consumes) and commits, tags and pushes nothing. On a clean
  `main`, `git restore .` undoes it. Before the first release, also delete the new `src/HermitCrab.Cli/CHANGELOG.md`.

### Packing locally

The same packages as CI, for the Mac you're on. `global.json` pins the SDK to the newest installed .NET 10 (never 11,
which fails the pack with NETSDK1047); if `dotnet --version` says no 10.0 SDK is found, install the latest .NET 10
SDK, as CI's `setup-dotnet` does from the same file.

```bash
rid="osx-$(uname -m | sed 's/x86_64/x64/')"   # osx-arm64 on Apple silicon, osx-x64 on Intel
dotnet pack src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -o artifacts
dotnet pack src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -r "$rid" -o artifacts
dotnet tool install --tool-path /tmp/hc HermitCrab --add-source artifacts
/tmp/hc/hermitcrab --version
```

## Installing from feedz

On a new Mac, with no .NET, use the one-line installer instead: [Installing on a new machine](installing.md).

Installing with `dotnet tool` needs the **.NET 10 SDK** or later, since RID-specific tool packages are a .NET 10 feature. Once installed,
`hermitcrab` is a native binary and needs no .NET runtime.

The feed is private, so the installer needs a feedz **read** token. Create one in feedz.io (example-user → Settings → API
Keys / tokens, read-only on the `packages` feed). One per person is best, so each can be revoked alone. Then keep it
in a NuGet config file of its own:

```bash
mkdir -p ~/.config/hermitcrab
cat > ~/.config/hermitcrab/nuget.config <<'EOF'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="hermitcrab" value="https://f.feedz.io/example-user/packages/nuget/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="hermitcrab">
      <package pattern="HermitCrab" />
      <package pattern="HermitCrab.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
  <packageSourceCredentials>
    <hermitcrab>
      <add key="Username" value="feedz" />
      <add key="ClearTextPassword" value="PASTE-THE-READ-TOKEN-HERE" />
    </hermitcrab>
  </packageSourceCredentials>
</configuration>
EOF
chmod 600 ~/.config/hermitcrab/nuget.config
dotnet tool install -g HermitCrab --configfile ~/.config/hermitcrab/nuget.config
```

Update with `dotnet tool update -g HermitCrab --configfile ~/.config/hermitcrab/nuget.config`.

Why this shape:

- **nuget.org stays in.** The SDK's tool installer fetches a `microsoft.netcore.app.host.*` package from nuget.org
  even for a native tool, and fails without it.
- **The mapping pins `HermitCrab` to feedz.** Without it, `dotnet tool install` takes the highest version from
  either source, and anyone could publish a `HermitCrab` on nuget.org.
- **`ClearTextPassword`** is how NuGet stores a credential on macOS and Linux, which have no encrypted form. Once
  Windows is released again ([above](#macos-only-for-now)), the file goes at `%APPDATA%\hermitcrab\nuget.config`
  there, and the `dotnet tool` commands are the same.

## Going public

When HermitCrab is open-sourced:

1. **Avalloy.Base from a public source.** Restore must not need the private feed. Then remove the `avalloy` source
   and its read-only token from `NuGet.config`, as its comment says.
2. **Reserve the ID.** Register the `HermitCrab` ID prefix on nuget.org (ID prefix reservation) before publishing,
   so nobody else can use it.
3. **Publish to nuget.org with trusted publishing** instead of feedz, as jev-net does: a nuget.org trusted-publishing
   policy for `hermitcrab-sh/hermitcrab` and `release.yml`, `id-token: write` on the publish job, `NuGet/login@v1`
   for a short-lived key, and push to `https://api.nuget.org/v3/index.json`. Delete the `FEEDZ_API_KEY` secret.
4. **shiprig:** in `.changeset/config.json`, point `dotnet.packageSource` at nuget.org, drop `dotnet.auth` and
   `dotnet.user`, set `"oidc": "auto"` and `"access": "public"`.
5. **Docs:** installing becomes `dotnet tool install -g HermitCrab`, with no token and no config file.
6. **Lock down the release tag.** Add the `v*` tag ruleset, or the `feedz` environment, from
   [the setup above](#one-time-setup-the-feedz_api_key-secret). For now, an accepted risk: while John is the only
   one with push access, the workflow's check that the tag is on `main` is enough. Revisit it before adding any
   collaborator, not only before going public.
7. **Make the repository public.**

The versions already on feedz stay there; nuget.org starts at the first version pushed to it.
