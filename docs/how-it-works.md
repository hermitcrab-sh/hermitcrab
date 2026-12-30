# How HermitCrab works

**Each tool checks its own part of the machine.** HermitCrab uses `chezmoi apply` to fix drift in managed
packages, settings and dotfiles.

Start with a group in `hermitcrab.yaml`, include it in a profile and preview the result for each OS.
[Setup](#setting-up-a-clean-machine) uses a reviewed assignment on the local machine.

Optional Windows cleanup uses `Remove-AppxPackage` for the current account. Desktop Microsoft 365 and
standalone OneNote removal affects all accounts and requires administrator privileges.

HermitCrab can install its own prerequisites directly with your approval. These include the package manager, git
and chezmoi, plus optional WinGet configuration, the GitHub CLI and the 1Password desktop app and CLI. See [Setting up a clean machine](#setting-up-a-clean-machine).

```mermaid
graph LR
  subgraph Check["Check: is the machine right?"]
    C1[chezmoi status / diff] --> D[Dotfiles]
    C2[brew bundle check] --> P1[Mac packages]
    C3[winget configure test + export] --> P2[Windows packages]
    C6[mise ls] --> P3[Dev tools in mise's config]
    C7["the chosen installer (mise / fnm list / WinGet / its probe), then every other install"] --> T[Toolchains]
    C4[the item's check command] --> S[Settings]
    C8["each file's contents, and Windows' registry"] --> O[Fonts]
    C5[fleet file ticks] --> M[Manual steps and wishes]
  end
  subgraph Fix["Fix: make it right"]
    A[chezmoi apply] --> F1[writes dotfiles]
    A --> F2["runs run_onchange_ scripts → brew bundle / winget configure / mise install / fnm install / dotnet-install / the fonts script / setting scripts"]
  end
```

## Why chezmoi can't do the checking

chezmoi knows two things:

1. **The files it manages:** whether `~/.zshrc` on disk matches its source. That's what `chezmoi status`,
   `diff` and `verify` report, and it's why dotfiles *are* checked through chezmoi.
2. **The scripts it has run:** for each `run_onchange_` script, a hash of the script's contents from the last
   time it ran (in its `entryState` bucket; `run_once_` scripts are tracked in `scriptState`).

It has no idea whether a package is actually installed, or whether a setting is still set. For example:

- Your generated Brewfile lists `ghostty`, and a `run_onchange_before_install-packages.sh` runs `brew bundle`.
- You uninstall Ghostty by hand.
- `chezmoi status` reports **nothing**: no managed file changed, and the script's contents are the same. A
  `chezmoi apply` would do nothing either.
- Only `brew bundle check` notices that Ghostty is gone.

The same goes for settings: chezmoi can *run* the script that maps Caps Lock to Escape, but it can't tell
you that macOS reset the mapping after an update. Only the item's own `check` command can.

Catching exactly this kind of drift, the kind no single tool reports, is what HermitCrab is for.

## How a fix gets past `run_onchange_`

Because a `run_onchange_` script only re-runs when its *contents* change, `chezmoi apply` alone won't
reinstall the hand-uninstalled Ghostty. So a fix for a drifted package or setting first deletes that script's
entry from chezmoi's state, then runs `chezmoi apply` on just that script. The check side knows a fix is
needed; chezmoi still carries it out.

Which entry to delete, as tested with chezmoi v2.73.3:

| Script | Tracked in | Deleting it |
| --- | --- | --- |
| `run_onchange_…` | `entryState`, keyed by the script's target path | makes `chezmoi status` show it pending (` R`) again |
| `run_once_…` | `scriptState`, keyed by a hash of its contents, with its name | makes it run once more |
| `run_…` | nothing | not needed: it runs on every apply |

Deleting the `scriptState` entry of a `run_onchange_` script does nothing. A script that fails isn't recorded
as having run, so a failed fix is simply pending again next time.

The assigned profile and OS determine the generated scripts. Settings use reviewed definitions
or custom scripts, packages use the target's native package file and toolchains use the selected
installer. A dotfile can be applied by its target path. Review the proposed changes before applying.

chezmoi doesn't create a missing folder above a file it's told to apply: `chezmoi apply ~/.config/mise/config.toml` on
a machine with no `~/.config/mise` fails with "no such file or directory" ("The system cannot find the path specified"
on Windows). So when folders above a dotfile, or above mise's config, aren't in the home folder, the fix names them
too, outermost first, with `--recursive=false`: `chezmoi apply --force --recursive=false ~/.config ~/.config/mise
~/.config/mise/config.toml`. That makes each folder alone, not everything the source has in it, and the commands
HermitCrab shows, the apply and the preview's dry run all name the same folders. Only a folder that isn't there at all
is named: one that is there, in any form, is left as it is, and so is everything above it. When every folder is there,
the apply is the plain one.

It doesn't use `chezmoi apply --parent-dirs`, which applies every folder above the file, including those already there.
Tested with chezmoi v2.73.3: a symlinked `~/.config` was replaced with an empty folder, and a `private_` folder that
was `0755` on disk was changed to `0700`, neither of which the fix had said it would do. An `exact_` folder's files
that chezmoi doesn't manage were kept either way. `--parent-dirs` is also new in chezmoi v2.53.0 (October 2024), and an
older chezmoi fails on it; `--recursive` was already in v2.10.0.

chezmoi applies the targets it's named in path order, and ignores a script's `before_` and `after_` while it does: with
chezmoi v2.73.3 and v2.75.0, `chezmoi apply ~/.config/mise/config.toml ~/.chezmoiscripts/install-mise-tools.sh` ran
mise's `after_` install script before it wrote the config, in whichever order the two were named, since
`~/.chezmoiscripts` sorts before `~/.config`; `mise install` found nothing to install, and the apply still succeeded.
A whole `chezmoi apply` keeps the order. So a fix with both files and scripts is separate chezmoi runs: the `before_`
scripts, then the files, then the other scripts, each run deleting its own scripts' state entries just before it
applies them. A fix of only files, or only scripts, is one run, as before. The first run that fails stops the fix, with
every run's output kept, and a script that didn't run keeps the state it had, so it isn't counted as run. The fix's
steps, and the commands HermitCrab shows for them, are listed in the order they run.

## The item kinds

In [Spec](profile-editor.md), open a group in a draft and press `a` to add an entry.
Only profiles that include the group inherit its choices.

| Section | Contents |
| --- | --- |
| `apps`, `cli` | Package aliases or native IDs, optionally with a stage, OS, note and setup commands |
| `toolchains` | One entry per runtime, with its installer and versions |
| `settings` | [Reviewed library choices or custom scripts](profile-settings.md) by OS |
| `folders` | Absolute Windows destinations for known folders and Dropbox |
| `dotfiles` | Paths relative to home, backed by chezmoi sources |
| `fonts` | Font files or families in the source |
| `manual`, `wishes` | [Checklist tasks](profile-checklists.md) keyed by stable IDs |

## Profiles

Define choices under `groups`. Each entry under `profiles` names the groups to use in
`includes`. Start with `includes: []` for an empty profile. To omit an inherited entry,
use `excludes` with its full key, such as `apps.chrome`. Use `overrides` for a choice
specific to one profile. See the [complete example](examples/composable-profiles/).

Previewing a profile leaves the machine's assignment alone. For machine-specific exceptions,
review the [local assignment](profile-provisioning.md). To share just one group, use
[export and import](profile-sharing.md).

## Adding packages

In **Apps** or **CLI**, enter a known alias such as `vscode` or `git`, or use a native
ID such as `brew:tree`, `cask:ghostty` or `winget:Microsoft.PowerToys`. The editor can
search its local catalog with `/query`. Check the package ID before generation.
[Generate](profile-generation.md) the native files for your profile and OS.

### Install stages on macOS and Windows

Set a positive integer `stage` in a package mapping. Setup prepares toolchains and their
prerequisites, runs numbered package stages in ascending order and then applies the rest.

```yaml
groups:
  tools:
    cli: [{id: git, stage: 10}]
    apps: [{id: vscode, stage: 40}]
profiles:
  personal:
    includes: [tools]
```

The [macOS](examples/cloud-macos.yaml) and [Windows](examples/cloud-windows.yaml) examples
add Dropbox, OneDrive, Google Drive and Box Drive at stage 30. Keep the clients you use,
customize paths and account names and review the commands. Each client has a check that
can pause setup before the editor is installed. iCloud is a separate manual reminder.

### Interactive setup after installation

A package's `setup-check` runs after installation. Exit 0 when ready, 1 with instructions
when a person needs to act, or another code if the check failed. Use `setup-launch` for a
command to open the app and `setup-wait: true` to require success before continuing.
Both require a check. Only run checks from sources you trust.

The [Tailscale example](examples/tailscale.yaml) checks sign-in on macOS and Windows.
The [Safari example](examples/safari-extensions.yaml) uses a manual task per extension.
Save each example as `hermitcrab.yaml` in its own fresh folder to preview it independently.

## Toolchains: who installs a runtime

Open **Toolchains** in a group. Confirm **node** in **Runtime**, choose **fnm** in **Installer**,
then enter `22,24` and choose **24** as the default.
The [editor guide](profile-editor.md) covers Blank and Sample, review, save and reopen.

```yaml
groups:
  development:
    toolchains:
      node: { via: fnm, versions: ["22", "24"], default: "24" }
profiles:
  personal:
    includes: [development]
```

Quote numeric versions. A group declares a runtime once. Groups using the same installer combine
versions without duplicates. With fnm or mise, a sole version is the implicit default. For multiple
versions, choose a single default from the list in its declaration. Different defaults or installers
conflict regardless of group order. A profile override replaces the whole runtime. An exclusion
such as `toolchains.node` omits every version.

Omit `default` for official installers. Official .NET supports multiple SDKs. Choose one official
Go release line or exact version and one official Rust version. Official Rust on Windows requires
`stable`. Preview the target OS before generating. See [HermitCrab and mise](hermitcrab-and-mise.md).

| Runtime | mise | fnm | official on Windows | official on macOS |
| --- | --- | --- | --- | --- |
| Node | `node` in `[tools]` | `fnm install`, and `fnm default` for the default | not offered: mise or fnm | nodejs.org's `.pkg` (needs a password) |
| Python | `python` | | python.org's install manager, from its MSI (an administrator, once): `pymanager install --update` | python.org's `.pkg` (needs a password) |
| .NET | `dotnet` | | WinGet `Microsoft.DotNet.SDK.<major>` | Microsoft's `.pkg` into `/usr/local/share/dotnet` (needs a password) |
| Rust | `rust` | | WinGet `Rustlang.Rustup` (stable) | `rustup-init`, per user into `~/.cargo` |
| Go | `go` | | go.dev MSI | go.dev `.pkg` |

On Linux, the official choices are the Go archive and the per-user .NET and Rust scripts.

**The check.** First the chosen installer, through its own tool:

| Installer | Checked with | ok · drifted · missing |
| --- | --- | --- |
| mise | `mise ls --global --json` (the mise backend) | as any mise tool |
| fnm | `fnm list`, which needs no `fnm env` (`fnm current` does) | the version is there (and, for the default, is fnm's `default`) · the default's there but isn't fnm's default · not there |
| WinGet | `winget configure test` (the WinGet backend) | as any WinGet package |
| Microsoft's `.pkg` | `/usr/local/share/dotnet/dotnet --list-sdks` | an SDK within the version · only other SDKs · no `dotnet` there |
| dotnet-install | `~/.dotnet/dotnet --list-sdks` | an SDK within the version · only other SDKs · no `~/.dotnet/dotnet` |
| Official Go | `go version` at the system location with `GOTOOLCHAIN=local` | requested version or patch within it · different version · no executable |
| rustup | `~/.cargo/bin/rustup toolchain list` | a `stable-…` toolchain for `stable` · others only · no rustup |
| nodejs.org `.pkg` | `pkgutil --pkg-info org.nodejs.node.pkg` | its version within the major · another major · no receipt |
| python.org `.pkg` | `pkgutil --pkgs` (`org.python.Python.PythonFramework-3.14`) | that version's receipt · · none |
| Python install manager | `pymanager list --only-managed --format=jsonl` (`"tag": "3.14-64"`), or `C:\Program Files\PyManager\pymanager.exe` when it isn't on PATH | that version · only others · none, or no `pymanager` |

A version matches what asks for it or anything within it: `24` takes `24.16.0`, `stable` takes
`stable-aarch64-apple-darwin`, and `24` doesn't take `240.1`.

**Other installs.** Then every other install of the runtime, whoever the choice is:

- Homebrew's formulae and casks (`node`, `node@*`, `python@*`, `dotnet`, `dotnet@*`, cask `dotnet-sdk`, `rust`, `go`, `go@*`), from one
  `brew list --formula --versions` and one `--cask` for every toolchain;
- mise's copies (`mise ls --installed --json`), and fnm's (`fnm list`), when they aren't the choice;
- the catalog's other installs' probes: Microsoft's `.pkg` in `/usr/local/share/dotnet` beside `~/.dotnet`, rustup,
  the `.pkg` receipts, `C:\Program Files\nodejs`. SDKs in `/usr/local/share/dotnet` are Microsoft's `.pkg`'s only when
  pkgutil has a `com.microsoft.dotnet` receipt; with none they're named as something else's, with no removal guessed;
- Go in `/usr/local/go` on macOS and Linux or `C:\Program Files\Go` on Windows. The check runs that copy's
  `go version` with `GOTOOLCHAIN=local` so a project can't select a different version for the check;
- copies on PATH (`which -a`, with where each link leads; `where.exe` on Windows) that none of those accounts for. A copy
  belongs to whoever's directory it's in, else to where its links lead: Homebrew's links on an Intel Mac lead into its
  Cellar, but a mise shim is a link to mise, which Homebrew may have installed. Apple's `/usr/bin/python3` stub and
  Windows' Store aliases aren't installs. The Python install manager's shims in `C:\Program Files\PyManager` and its
  `%LocalAppData%\Python\bin` are its own, and python.org's full installer's all-users copies are in
  `C:\Program Files\Python3XX`. Every shell started with `fnm env` puts its own `fnm_multishells` directory on
  PATH, so fnm's one Node can show up many times: they're one install.

An install that keeps its copies where the chosen one does isn't another one: mise's Rust is rustup's own `~/.cargo`.
And mise is asked where its copies really are: its .NET installs every SDK into one root, `DOTNET_ROOT` when that's set
and `~/.local/share/mise/dotnet-root` otherwise, and each version's `install_path` is a link to it. Neither `mise where`
nor `mise settings` names that root, so the check follows those links; whatever is there (`~/.dotnet`, with
`DOTNET_ROOT=~/.dotnet`) is mise's, and isn't counted again as dotnet-install's.

When another installer supplies the same runtime, HermitCrab reports the extra installation.
Check which tools depend on it. Changing a group or [removing a choice](#removing-choices)
leaves the installed copies in place.

Sources, read on 2026-11-10:

- fnm: `src/commands/ls_local.rs`, `default.rs`, `current.rs`, `directories.rs`, README and `.ci/install.sh` at
  https://github.com/Schniz/fnm; `fnm list`, `fnm default` and `fnm current` recorded with fnm 1.39.0.
- .NET: https://learn.microsoft.com/dotnet/core/install/windows (WinGet ids),
  https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script, https://learn.microsoft.com/dotnet/core/install/macos
  (`DOTNET_ROOT`, PATH), https://learn.microsoft.com/dotnet/core/install/remove-runtime-sdk-versions and
  `scripts/obtain/uninstall/dotnet-uninstall-pkgs.sh` in https://github.com/dotnet/sdk.
- Node: https://nodejs.org/dist/latest-v24.x/ and its `SHASUMS256.txt`; the macOS installer in `tools/macos-installer`
  and the `Makefile` of https://github.com/nodejs/node (nodejs.org documents no uninstaller); WinGet's
  `manifests/o/OpenJS/NodeJS` in https://github.com/microsoft/winget-pkgs (packages per major only up to 23).
- Python: https://docs.python.org/3/using/windows.html (the install manager, `pymanager` for scripts, the MSI at
  https://docs.python.org/3/using/windows.html#pymanager-advancedinstall; the full installer is deprecated from 3.14),
  https://www.python.org/ftp/python/pymanager/, https://github.com/python/pymanager (`src/manage/`:
  `commands.py` for `-y`, `install_command.py` for `--update`, `list_command.py` for `--format=jsonl`, `installs.py`
  for the fields, `src/pymanager.json` for the paths) at e634365, https://www.python.org/ftp/python/index-windows.json,
  https://docs.python.org/3/using/mac.html and https://www.python.org/ftp/python/.
- Rust: https://rust-lang.github.io/rustup/installation/other.html, rustup's `src/cli/self_update/shell.rs` and
  `env.sh`; winget-pkgs' `manifests/r/Rustlang/Rustup`.
- Elevation and the console check: https://learn.microsoft.com/dotnet/api/system.security.principal.windowsprincipal.isinrole
  (under UAC an administrator's filtered token isn't in the Administrators role),
  https://learn.microsoft.com/windows/win32/msi/command-line-options (`/i`, `/qn`, `/l*v`) and
  https://learn.microsoft.com/windows/win32/msi/error-codes (1601, 3010); Windows' well-known SIDs (INTERACTIVE `S-1-5-4`
  is in the token of every interactive logon, Remote Desktop's too; NETWORK, BATCH and SERVICE logons don't carry it),
  https://learn.microsoft.com/windows/win32/secauthz/well-known-sids;
  https://learn.microsoft.com/dotnet/api/system.environment.userinteractive (a visible window station, not the logon);
  https://learn.microsoft.com/windows/win32/services/interactive-services (services run in session 0). Win32-OpenSSH
  sets `SSH_CLIENT`, `SSH_CONNECTION` and `SSH_TTY`: `session.c` in https://github.com/PowerShell/openssh-portable at 0172cc6.
- mise: `registry/*.toml`, `docs/lang/dotnet.md`, `docs/lang/rust.md`, `src/plugins/core/dotnet.rs` (the shared root and
  its `install_path` links), `src/cli/where.rs` and `src/cli/ls.rs` at https://github.com/jdx/mise.
- .NET's `.pkg`: `https://builds.dotnet.microsoft.com/dotnet/Sdk/<channel>/latest.version`, the files and their `.sha512`
  beside them, and `release-metadata/<channel>/releases.json` (checked live, 2026-11-10); `dotnet-install.sh` builds the
  same `latest.version` URL.
- Homebrew: https://formulae.brew.sh and `Library/Homebrew/cmd/list.rb` in https://github.com/Homebrew/brew.

## Windows folders

Enter an absolute destination in **Folders**. In YAML use single quotes around Windows paths
to preserve backslashes. Folder moves require separate approval. Move Dropbox manually.

**Checking.** One PowerShell run reads every known folder from
`HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders`, expanded (a fresh profile writes
`%USERPROFILE%\Documents` there), where Windows records them; Documents is the value `Personal`, Downloads its GUID. The
item is ok when that's its path, compared as Windows compares paths: case aside, either slash, a trailing separator or
not. Dropbox's folder is the `path` of either account (`personal`, `business`) in `%LOCALAPPDATA%\Dropbox\info.json`;
with no such file Dropbox isn't signed in, and the item is missing.

## Fonts

Place a font file or family directory under `fonts/` in the source. Reference it in a group,
for example `fonts: ["fonts/JetBrains Mono"]`, then regenerate for each profile that uses it.

HermitCrab installs `.ttf`, `.otf` and `.ttc` files, for this user only, so neither OS asks for an administrator. Names
starting with a dot are left out, and so is any other file (a licence, a readme). Every file is installed under its own
name into one folder, so two of the same name in `fonts/` are a warning. Font installation is available on macOS and Windows.

**A public repo shares its fonts with everyone.** Open fonts (the SIL Open Font License, for one) allow that; most
bought ones don't, so keep those in a private repo, as far as their licence lets you copy them at all.

**Checking.** Each file is compared by its contents with the one of the same name in `~/Library/Fonts`, or
`%LOCALAPPDATA%\Microsoft\Windows\Fonts` on Windows. Windows also has to have it registered, as a value under
`HKCU\Software\Microsoft\Windows NT\CurrentVersion\Fonts`, or no app sees it; one PowerShell run reads that for every font.
A font with no file installed is missing, and one with some missing, changed or not registered is drifted. A copy
installed for every user, or under another file name, doesn't count.

## Item states

Every item ends in one of six states, listed here in the order a status list shows them:

| State | Meaning |
| --- | --- |
| **drifted** | Present, but different from the spec: a dotfile edited by hand, a setting changed back, the wrong version. |
| **missing** | Should be there and isn't. |
| **check failed** | The check couldn't produce an answer: the tool isn't installed, it timed out, or its file is broken. |
| **manual** | An unticked manual step or wish, or an installed package that still needs first-run setup. |
| **can't check here** | Doesn't apply to this OS, or needs a desktop session and this is SSH. |
| **ok** | Matches the spec. |

HermitCrab resolves group membership, exclusions, overrides and platform restrictions before
running checks. A broken check reports a failure independently of the machine's desired state.

## Each tool's quirks

These came from recording real output (see `tests/HermitCrab.Engine.Tests/Fixtures/`):

| Tool | Quirk | What HermitCrab does |
| --- | --- | --- |
| `brew bundle check` | Without `--no-upgrade`, an outdated package reads the same as a missing one. | Passes `--no-upgrade`, so outdated counts as ok: a Brewfile doesn't pin versions. |
| `brew bundle check` | Everything goes to stderr, mixed with warnings about the machine's own packages. | Reads only the `→ … needs to be installed` lines. Exit 1 with none of those means brew itself failed. |
| `winget configure test` | Says only "in" or "not in" the described state, so it can't tell missing from wrong-version. | When something isn't in state, also runs `winget export --include-versions` to see what's actually installed. |
| `winget configure test` | With nobody signed in to the PC's desktop, every package fails with a COM error, `0x8000401A` ("the configured identity is incorrect"), and has no verdict. The output's first line is only the first package's header, and the reason comes after each package's Module and Settings and the agreement paragraph. | Says in plain words that WinGet can only check packages while someone is signed in to this PC's desktop. Any other failure shows the first line after the agreement paragraph that carries the error, past WinGet's generic "The configuration unit failed" and its pointer to the log. WinGet's whole output stays in the item's detail. |
| `chezmoi status` | Exits 0 even when files have drifted; `chezmoi verify` exits 1 but names no file. | Reads each line's second letter (what `chezmoi apply` would do): `A` is missing, `M` or `D` is drifted, and a file not listed is ok. Scripts are excluded. |
| `fnm list` | Every line starts with `*`; which version is current is only colour, on a terminal. `fnm current` fails without `fnm env` in the process. | Reads `fnm list`, whose `default` alias says the default. |
| `which -a` | Lists every copy, including one per shell's `fnm_multishells` directory. | Groups copies by who owns them. |
| `pkgutil --pkg-info` | Exits 1 with "No receipt for … found" when the `.pkg` was never installed. | Not there, not a failed check. |
| `mise ls --global --json` | Answers for the config on **disk**, which may differ from the repo's. A requested version that isn't installed is listed with `installed: false`; a tool the config doesn't ask for isn't listed at all. | Compares each tool's `requested_version` with what the repo's config asks for: same and installed is ok, not installed or not listed is missing, another version is drifted. Runs from the home directory, so a project's `mise.toml` doesn't count. |
| A setting's `check` on Windows | Runs in PowerShell, where unquoted `echo not set` prints two lines. | Starts PowerShell with `-NonInteractive -OutputFormat Text`; quote your strings. |
| `winget search` | No structured output. Redirected, it sizes columns to the widest cell and cuts nothing; Source is left out with `--source`. Nothing found is exit 0x8A150014 with "No package found matching input criteria." An msstore package's version is `Unknown`. | Reads the table by its header's positions, as `winget list`; a cell cut short with `…` is skipped. Nothing found is an empty answer, not a failure. |
| `brew search` | Redirected, prints formulae, a blank line, then casks, with no headings; nothing found is exit 1 with "Error: No formulae or casks found". | Runs `--formula` and `--cask` apart, and reads a line without a space as a name. |
| `mise registry --json` | Leaves `description`, `url` and `aliases` out when a tool has none. Constructed from mise's source; not yet recorded against a real mise. | Reads each as optional, and falls back to the plain table when `--json` is refused. |

## Package versions

For each installed Homebrew formula or cask, each WinGet package and each mise tool, HermitCrab also shows the version installed
and the newest its package manager knows of, and marks it **↑** when there's an update. Other Brewfile entries
(`mas`, `vscode`, `whalebrew`) get no versions. An available update is information, not a state: the Brewfile
doesn't pin versions, so an outdated package stays **ok**. A WinGet resource that pins `settings.version` is
different: installed at another version, it is **drifted**, as before. So is a mise tool whose config on this
machine asks for another version than the repo's. Nothing is installed or upgraded.

| Tool | Read with | Notes |
| --- | --- | --- |
| Homebrew | `brew info --json=v2 --installed`, beside `brew bundle check` | Its per-package `outdated` is what `brew outdated` says. Only the Brewfile's entries are shown, not their outdated dependencies. For a cask that updates itself (`auto_updates`) and installs exactly one app, the installed version is the app's own, since Homebrew's record stays at what it installed. It's the app's `bundle_short_version`, or the cask's way of writing it when that, the build (`bundle_version`) or the two together match the newest or recorded version. It's called up to date only when it matches the newest: when it doesn't and Homebrew doesn't count it outdated, both versions are shown without a verdict. Any other (a command, a `.pkg`, several apps, or an app with no usable version) shows Homebrew's record, and says so. `hermitcrab status --json` marks both `updatesItself`, and gives the record as `recorded` when `installed` is the app's own. |
| WinGet | `winget list`, beside `winget configure test` | Read as text (there's no structured output): columns from the header, which must be in English. |
| mise | `mise outdated --json`, beside `mise ls` | Lists only tools with a newer version **within what the config asks for** (`node = "22"` stops at 22.x), as `mise upgrade` would install; a tool it leaves out is up to date. It asks each tool's source, through mise's cache, so offline the newest is unknown and the check stands. |

"Newest" is only as fresh as the package manager's index. For Homebrew that's its last `brew update`, which the
detail pane shows as a date (the newest of `.git/FETCH_HEAD` and the API files in its cache); HermitCrab never
runs `brew update` itself. For winget the time of its last source refresh isn't known, and the detail pane says so.

## Running it

Start `hermitcrab` in a terminal to choose **Blank** or **Sample** on a fresh launch.
Press `w` to [choose a folder or clone](profile-editor.md#choose-a-folder-or-clone).
If a source has an unsupported top-level `items` list, leave it intact and start in a fresh folder.

```text
hermitcrab [--source DIR]
hermitcrab preview --source DIR --profile NAME
hermitcrab generate NAME --source DIR
hermitcrab assign NAME --source DIR
hermitcrab setup [--profile NAME] [--source DIR] [--yes] [--overwrite-local-changes]
hermitcrab status [--source DIR] [--json [--verbose]]
hermitcrab prompt [--verbose]
hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
hermitcrab exclude (check | add | remove) FOLDER... [--backup | --search]
hermitcrab exclude list [--backup | --search] [--all]
```

Use `preview` to inspect a profile without running checks. The [setup process](#setting-up-a-clean-machine)
uses a local assignment. `fix --all --dry-run` lists the effective selection without running checks.

- **`status`** checks every item and lists them grouped by state, with notes on anything that needs
  attention. It exits 0 when nothing needs fixing, 1 when something is drifted, missing or couldn't be
  checked, and 2 when the spec repo can't be loaded. `--json` puts the warnings and items on stdout.
  Read the JSON on both exit 0 and exit 1. An `ok` package can still have `updateAvailable` set to true.
  For apps that update themselves (`updatesItself`), `recorded` gives the package manager's version
  when `installed` comes from the app itself.
- **`status --json --verbose`** adds these fields to each item when available.
  - `detail` holds check output or diagnostics. For drifted or missing dotfiles, HC also asks chezmoi
    for a `diff`. **Check commands, output and diffs can contain secrets.** Review them before sharing.
  - Packages with version data include `pinned`. Where known, `index` names the
    version source and `indexUpdatedAt` gives its last refresh time.
  - `toolchain.installer` gives the chosen installer's status. `toolchain.others` lists other installs
    with `owner`, `what` and `remove` instructions. `needsPerson` identifies a required role such as `administrator`.
- **`prompt`** prints instructions for an agent to run status, verify the findings and report discrepancies
  without applying fixes. `prompt --verbose` asks for the detailed JSON report. Neither prompt runs checks.

## Keeping folders out of backups and search

Use `hermitcrab exclude` for Time Machine and Spotlight on a Mac or Windows Search on Windows.
To run the check and apply as a [custom setting](profile-settings.md), reference two scripts.

```yaml
groups:
  development:
    settings:
      macos:
        git-not-indexed:
          check: .hermitcrab/settings/check-git-search.sh
          apply: .hermitcrab/settings/set-git-search.sh
profiles:
  personal:
    includes: [development]
```

Use `hermitcrab exclude check "$HOME/Git"` in the check script. The apply script can run
`mkdir -p "$HOME/Git" && hermitcrab exclude add "$HOME/Git"`. The directory must exist first.

- **It exits** 0 when every folder stands where the verb wants it, 1 when one doesn't (or isn't there), and 2 when it was
  called wrongly or the OS couldn't be asked. A folder inside an excluded one counts as excluded, and a link counts as the
  folder it leads to. `add` and `remove` read the result back, so 0 means it's done. `--` goes before a
  folder whose name starts with a dash.
- **Backups on a Mac:** the exclusion is on the folder itself (`tmutil addexclusion`), so it follows the folder when it's
  moved and goes when it's deleted. Time Machine's other kind, on a fixed path, needs `sudo` and Full
  Disk Access; `check` counts one set in System Settings, but HermitCrab never makes one.
- **Search on a Mac:** it's the Search Privacy list in System Settings › Spotlight. macOS has no command for that list, so
  HermitCrab calls the functions System Settings does. Apple doesn't document them, so a macOS update could take them
  away; `exclude` then says so and exits 2. A `.metadata_never_index` file in the folder, the advice often given, does
  nothing on macOS 26.
- **Search on Windows:** it's a rule in Windows Search, the kind Indexing Options makes, set through the API Windows has
  for it. Windows Search only indexes some places to begin with (the users' folders, mostly), and a folder outside them
  counts as excluded. After `remove`, Windows Search says at once that it indexes the folder, but the running service can
  go on ignoring it, new files included, until Windows or its Windows Search service (`WSearch`) restarts. Files that were
  already in the folder come back when they next change after that. `exclude` says so, and leaves the service and your
  files alone.
- **Backups on Windows** aren't done yet. Without `--search`, `exclude` says that and does search; `--backup` exits 2.
- **`exclude list`** prints both. On Windows that's the rules a person or HermitCrab made, with Windows' own only counted;
  `--all` shows them. On a Mac, the search list is macOS's own. There's none for backups, so HermitCrab puts one together:
  what Spotlight finds with the exclusion's mark, the fixed paths in Time Machine's settings, and the folders kept out of
  search that are excluded from backups too, which Spotlight can't find. A folder excluded further inside one that's kept
  out of search is missed. Apps mark hundreds of their own files in `Library` folders, so those are only counted; `--all`
  shows them.

`tests/e2e/mac-exclusions.sh` runs the round on a real Mac, and `tests/e2e/windows-exclusions.ps1` on a real Windows, for
a VM.

## Setting up a clean machine

Start with the [editor guide](profile-editor.md) or clone a trusted source from the launch screen.
Preview the selected profile. Review [settings](profile-settings.md) and [generated files](profile-generation.md),
then [assign the profile locally](profile-provisioning.md). Saving a draft alone installs nothing.

Run `hermitcrab setup --source DIR` for the assigned local source. Review the selected scripts,
folder moves and prerequisites before approving changes. Setup stages the assets in a temporary
source, prepares toolchains before package stages and checks again after applying.
See [install stages](#install-stages-on-macos-and-windows) and [package checks](#interactive-setup-after-installation).

Use `hermitcrab 1password` to check sign-in independently of setup. On a Windows desktop,
`hermitcrab debloat` offers [optional cleanup](../site/src/docs/setup.md#optional-windows-app-cleanup).

## Removing choices

Exclude a key in one profile or remove a shared choice in its group. Review affected profiles
and regenerate. This leaves installed software in place. To start fresh, choose an empty folder.
For the risks of a destructive reset see [Starting over](../site/src/docs/removing.md#starting-over-on-this-computer).

## Library updates

HermitCrab ships a library of settings and recipes. The maintainer can also publish a
[signed library](releasing.md#library-updates) between releases.

Only `--version`, `info`, `prompt`, `1password` and `exclude` start the updater. Starting the
editor and working with an assigned source skip it. Starting the updater does not guarantee
a download. A library read can trigger a background check at most once a day when updates
are enabled and the binary trusts a signing key. Update notices go to standard error.

[Profile generation](profile-generation.md) uses the definitions in `hermitcrab.lock.json`.
Review changes with [profile-lock](profile-settings.md). A new catalog does not rewrite
the profile or its lock. Windows administrator actions remain built into HermitCrab
and require individual approval.

**What it sends.** One GET of
`https://github.com/hermitcrab-sh/hermitcrab/releases/download/library/hermitcrab-library.signed`, through the same
downloader as the package indexes (`HttpIndexDownloader`), with HermitCrab's version in the User-Agent. The file is
small and fetched at most once a day, so it's downloaded whole each time, with no ETag. Nothing about the person, the
machine or the repo.

**The file** is one line, `hermitcrab-library-signed 1 <signature>`, then the library's exact bytes. The signature is
ECDSA P-256 with SHA-256 (IEEE P1363, base64), over a fixed context string followed by those bytes, so it means only
"this is HermitCrab's library" and can't be reused for anything else the key signs. Library and signature are one file,
so a download never pairs one version's library with another's signature.

**What's checked, in order** (`SignedLibrary.Accept`), before anything inside the library is read:

1. HTTPS only, redirects included: the address the body came from after redirects (`IndexFetch.From`) must be HTTPS.
   .NET doesn't follow a redirect from HTTPS to HTTP in the first place; this is the second lock.
2. At most 4 MB: the download stops reading within one buffer past that.
3. The header line, exactly as above, and a signature that verifies with one of the public keys built into the binary.
   Each must be a P-256 key; another curve or a malformed entry verifies nothing.
4. Only then, the library's top-level `format` and `serial`: whole numbers, each named once, in a JSON object with
   nothing after it.
5. A `format` this HermitCrab reads, and a `serial` higher than both the built-in library's and the copy's, when the
   copy verifies. Nothing else is remembered. **If the copy is lost** (deleted, damaged, or the cache cleared), an older
   signed library can be accepted again. Its Windows catalogs may be older and it may lack newer entries.
   Published versions of settings and recipes remain unchanged.

**The cache.** A check holds `library-updates.lock` so only one process downloads at a time.
The updater records the check time in `library-updates.json` and replaces `library.signed`
by renaming a temporary file after verification. The cached library is verified again on
load. If the cache is missing or fails verification, HermitCrab uses its built-in library.
A rejected download cannot replace a verified copy.

## Where things live

- `hermitcrab.yaml` holds groups and profiles at the source root.
- `hermitcrab.lock.json` records reviewed library settings.
- `.hermitcrab/generated/<profile>/<os>/` holds generated native package files, mise configuration
  and script inputs. Edit the source and regenerate to keep the manifest current.
- `.hermitcrab/settings/` holds custom setting scripts. Keep fonts under `fonts/` and dotfiles
  at their chezmoi source paths.
- Local chezmoi data holds the assignment. `fleet/<hostname>.yaml` holds machine-specific progress.

## In the code

- **`ITransport`** is how the engine touches a machine, with two exceptions (`MacSpotlightPrivacy` and
  `WindowsSearch`, below). It runs everything locally today, and it's the seam where SSH goes in phase 2.
- **`ItemCatalog`** merges the spec with the Brewfile, the WinGet configuration, mise's config, `fonts/` and chezmoi's file list.
- **`Applicability`** decides "can't check here".
- **`RuntimeCatalog`** is the toolchains' data; **`ToolchainBackend`** checks them, handing mise's and WinGet's to
  those backends; **`ToolchainScripts`** writes their scripts.
- **`RepoFonts`** reads `fonts/` and writes the scripts that install it; **`FontBackend`** checks it.
- Each **`IBackend`** checks the items of one kind and returns one result per item. **`Checker`** runs them
  in parallel and streams the results.
- **`Fixer`** turns drifted and missing items into `chezmoi apply` runs.
- **`Uninstalls.For`** says how one installed package or toolchain comes off the machine; **`Uninstaller`** runs that,
  with the terminal, only when a person has confirmed it. Nothing else calls them.
- **`ProfileComposer`** resolves the selected groups, overrides and exclusions. **`ProfileGeneration`**
  builds the native files. **`ProfileProvisioning`** reviews the selected machine's inputs.
- **`FolderExclusions`** is `hermitcrab exclude` on a Mac: `tmutil` for backups, and **`MacSpotlightPrivacy`** for search.
  **`WindowsSearchExclusions`** is it on Windows, over **`WindowsSearch`**. Those two are where the engine calls the OS
  itself rather than going through `ITransport`, since neither search has a command for it.
- **`SignedLibrary`** is the signed library file: signing, and the checks a file must pass (`Accept`), against
  **`LibraryKeys.Trusted`**. **`LibraryUpdates`** is the daily download and the last good copy in the cache.
  **`LibraryUpdater`** connects the eligible commands to the cache and the background check.
  **`LibrarySigning`** validates the file before `tools/library-signing.cs` signs it.
  These classes live under `src/HermitCrab.Engine/Library/Updates/`.
- **`Workspace`** loads all of it for one machine; the CLI, and later the TUI, start there.
