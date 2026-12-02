# How HermitCrab works

The short version: **chezmoi does all the fixing; each tool does its own checking.** HermitCrab never
installs a package or writes a dotfile itself. It asks each tool whether the machine is right, and when
something isn't, it asks chezmoi to put it right.

```mermaid
graph LR
  subgraph Check["Check: is the machine right?"]
    C1[chezmoi status / diff] --> D[Dotfiles]
    C2[brew bundle check] --> P1[Mac packages]
    C3[winget configure test + export] --> P2[Windows packages]
    C6[mise ls] --> P3[Dev tools in mise's config]
    C7["the chosen installer (mise / fnm list / WinGet / its probe), then every other install"] --> T[Toolchains]
    C4[the item's check command] --> S[Settings]
    C5[fleet file ticks] --> M[Manual steps and wishes]
  end
  subgraph Fix["Fix: make it right"]
    A[chezmoi apply] --> F1[writes dotfiles]
    A --> F2["runs run_onchange_ scripts → brew bundle / winget configure / mise install / fnm install / dotnet-install / setting scripts"]
  end
```

## Why chezmoi can't do the checking

chezmoi knows two things:

1. **The files it manages:** whether `~/.zshrc` on disk matches its source. That's what `chezmoi status`,
   `diff` and `verify` report, and it's why dotfiles *are* checked through chezmoi.
2. **The scripts it has run:** for each `run_onchange_` script, a hash of the script's contents from the last
   time it ran (in its `entryState` bucket; `run_once_` scripts are tracked in `scriptState`).

It has no idea whether a package is actually installed, or whether a setting is still set. For example:

- Your Brewfile lists `ghostty`, and a `run_onchange_install-packages.sh` runs `brew bundle`.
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

Which script fixes what:

- **A setting:** the one its `apply:` names, by its path in the source repo
  (`.chezmoiscripts/run_onchange_caps-to-escape.sh`).
- **A package:** the scripts in the source repo that mention `brew bundle` (Homebrew), `winget configure`
  (WinGet) or `mise install` (mise; only this OS's script, `.ps1` on Windows and the other elsewhere). If there's
  none, HermitCrab says so instead of guessing. A mise tool also applies `~/.config/mise/config.toml`, because
  `mise install` installs what the config on disk lists; its install script is an `after_` one, so chezmoi writes the
  config first, and the fix's preview shows what writing it would change.
- **A toolchain:** as a package when its choice is mise's config or the WinGet configuration; otherwise its installer's
  own script (`.chezmoiscripts/run_onchange_after_install-<runtime>-<installer>.sh.tmpl`). An installer that needs an
  administrator password, and a toolchain whose only drift is another install, aren't run: see [Toolchains](#toolchains-who-installs-a-runtime).
- **A dotfile:** `chezmoi apply ~/<path>` for that file alone.

## The item kinds

The spec (`hermitcrab.yaml`) lists six kinds of item:

| Kind | Listed in | Checked by | Fixed by |
| --- | --- | --- | --- |
| `package` | The Brewfile, the WinGet configuration or mise's config; the spec only adds a note | `brew bundle check` / `winget configure test` / `mise ls` | `chezmoi apply`, which runs the package script |
| `dotfile` | chezmoi's source; the spec only adds a note | `chezmoi status` / `diff` | `chezmoi apply` |
| `setting` | The spec, with its own `check` and `apply` | The `check` command: exit 0 means in place | The `apply` script, run through chezmoi |
| `manual` | The spec | A tick in this machine's fleet file | A person |
| `wish` | The spec | A tick in this machine's fleet file | A person, until it's automated and becomes a `setting` |
| `toolchain` | The spec, plus mise's config or the WinGet configuration when that's who installs it | The installer's own tool, then a search for other installs | `chezmoi apply`, which runs the installer's script |

Packages and dotfiles stay in their own files, so there's never a second list to keep in sync. Anything the
Brewfile lists shows up as an item even if the spec never mentions it.

mise's config, `~/.config/mise/config.toml`, is different: it's itself a dotfile chezmoi manages
(`dot_config/mise/config.toml` in the repo, or a `.tmpl`). So it's both a dotfile item, checked by chezmoi like any
other, and the list of mise's tools: when chezmoi manages it, HermitCrab reads it as chezmoi would write it here
(`chezmoi cat`) and every key of its `[tools]` table is a package with `backend: mise`. A tool's `os = [...]` limits
its item to those OSes, as a spec item's `os:` does. See [HermitCrab and mise](hermitcrab-and-mise.md).

A setting's `check` has to *compare*: `hidutil property --get UserKeyMapping` exits 0 whatever the mapping
is, so it would always say ok. Something like `hidutil property --get UserKeyMapping | grep -q 0x700000029`
does the job.

## Toolchains: who installs a runtime

A toolchain says which tool owns a dev runtime on every machine:

```yaml
- id: node
  kind: toolchain
  runtime: node        # node, python, dotnet or rust
  via: fnm             # mise, fnm (Node only) or official
  version: "24"        # quoted: unquoted, YAML turns 3.10 into 3.1
  default: true        # fnm only: the one fnm defaults to, where a machine has several
  note: Node through fnm, so each project's .nvmrc picks its version.

- id: dotnet
  kind: toolchain
  runtime: dotnet
  via: official
  installer: user      # where the choice has more than one installer; leave it out for the OS's default
  version: "10"
```

`os:` and `profiles:` work as on any item; an `os:` the choice isn't offered on is an error that says what is
(`Node.js through the official installer isn't offered on Windows; there it's mise or fnm`). Which installers a runtime has, and what each means on each OS, is data:
`src/HermitCrab.Engine/Toolchains/runtimes.json`, embedded like the tweaks. A runtime mise or WinGet installs is a new
entry there; one with its own installer also gets its script's lines there. The loader refuses a runtime or installer
the catalog doesn't have, an installer the runtime isn't offered with (`fnm doesn't install Python; choose mise or
official`), and a version written with anything but letters, digits, dots, dashes and underscores, since it ends up in a
shell command.

| Runtime | mise | fnm | official on Windows | official on macOS |
| --- | --- | --- | --- | --- |
| Node | `node` in `[tools]` | `fnm install`, and `fnm default` for the default | not offered: mise or fnm | nodejs.org's `.pkg` (needs a password) |
| Python | `python` | | python.org's install manager, from its MSI (an administrator, once): `pymanager install --update` | python.org's `.pkg` (needs a password) |
| .NET | `dotnet` | | WinGet `Microsoft.DotNet.SDK.<major>` | Microsoft's `.pkg` into `/usr/local/share/dotnet` (needs a password); `installer: user` for its `dotnet-install.sh`, per user into `~/.dotnet` |
| Rust | `rust` | | WinGet `Rustlang.Rustup` (stable) | `rustup-init`, per user into `~/.cargo` |

Official isn't offered on Linux yet, except the per-user .NET and Rust scripts, which run there as on a Mac.

**Where the choice lives.** Through mise, the toolchain *is* mise's `[tools]` entry: the catalog joins them, the mise
backend checks it, and a fix writes mise's config and runs `mise install`, as for any mise tool. A different version in the
spec and in mise's config is a load warning, since mise installs what its config says. Official on Windows is a
`WinGetPackage` resource in the WinGet configuration, checked by `winget configure test`. fnm and the macOS installers are
scripts that don't hold a version: they read `hermitcrab.yaml` when chezmoi renders them (`include "hermitcrab.yaml" |
fromYaml`) and install every toolchain there for their runtime and installer that applies to this OS and profile. So the
spec stays the one place a version is written, and a new version changes what the script renders, which runs it again.
Rendered with chezmoi v2.73.3; with no toolchain for it on a machine, a script renders empty and chezmoi skips it.

**The check.** First the chosen installer, through its own tool:

| Installer | Checked with | ok · drifted · missing |
| --- | --- | --- |
| mise | `mise ls --global --json` (the mise backend) | as any mise tool |
| fnm | `fnm list`, which needs no `fnm env` (`fnm current` does) | the version is there (and, for the default, is fnm's `default`) · the default's there but isn't fnm's default · not there |
| WinGet | `winget configure test` (the WinGet backend) | as any WinGet package |
| Microsoft's `.pkg` | `/usr/local/share/dotnet/dotnet --list-sdks` | an SDK within the version · only other SDKs · no `dotnet` there |
| dotnet-install | `~/.dotnet/dotnet --list-sdks` | an SDK within the version · only other SDKs · no `~/.dotnet/dotnet` |
| rustup | `~/.cargo/bin/rustup toolchain list` | a `stable-…` toolchain for `stable` · others only · no rustup |
| nodejs.org `.pkg` | `pkgutil --pkg-info org.nodejs.node.pkg` | its version within the major · another major · no receipt |
| python.org `.pkg` | `pkgutil --pkgs` (`org.python.Python.PythonFramework-3.14`) | that version's receipt · · none |
| Python install manager | `pymanager list --only-managed --format=jsonl` (`"tag": "3.14-64"`), or `C:\Program Files\PyManager\pymanager.exe` when it isn't on PATH | that version · only others · none, or no `pymanager` |

A version matches what asks for it or anything within it: `24` takes `24.16.0`, `stable` takes
`stable-aarch64-apple-darwin`, and `24` doesn't take `240.1`.

**Other installs.** Then every other install of the runtime, whoever the choice is:

- Homebrew's formulae and casks (`node`, `node@*`, `python@*`, `dotnet`, `dotnet@*`, cask `dotnet-sdk`, `rust`), from one
  `brew list --formula --versions` and one `--cask` for every toolchain;
- mise's copies (`mise ls --installed --json`), and fnm's (`fnm list`), when they aren't the choice;
- the catalog's other installs' probes: Microsoft's `.pkg` in `/usr/local/share/dotnet` beside `~/.dotnet`, rustup,
  the `.pkg` receipts, `C:\Program Files\nodejs`. SDKs in `/usr/local/share/dotnet` are Microsoft's `.pkg`'s only when
  pkgutil has a `com.microsoft.dotnet` receipt; with none they're named as something else's, with no removal guessed;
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

Any other install makes a toolchain whose own installer is fine **drifted**, and each is named with who owns it and how
to remove it, in the summary and the detail pane (`also` and `remove`). **Nothing is ever removed**: only a person knows
whether something else depends on it (`brew` refuses to uninstall a Python other formulae need). A fix of a toolchain
drifted only by other installs is refused for that reason; one that's missing or at the wrong version still installs
the chosen one, and the other installs stay listed.

**fnm's default.** fnm has one default Node, so where two or more fnm toolchains apply to one machine, one is marked
`default: true`. The loader works this out for every kind of machine the spec describes, each OS with each profile its
items name and none, and refuses a spec where such a machine has none marked, or more than one; the only fnm toolchain a
machine has is its default without the field. The fnm script installs every one, then sets the default once.

**Passwords.** nodejs.org's, python.org's and Microsoft's `.pkg` installers need an administrator password. A fix from HermitCrab runs
`chezmoi apply` with no terminal, where a password prompt would wait for ever, so:

- the Fixer doesn't run them: it refuses with the command to run in a terminal, the same state deletion and
  `chezmoi apply` a fix would have run (`chezmoi --source … state delete --bucket=entryState --key=… && chezmoi --source … apply …`);
- and the script itself never waits: it calls `sudo` only when it has a terminal, and `sudo -n` otherwise, which fails
  at once. So a plain `chezmoi apply` from a script or a CI job fails rather than hangs, and one in a terminal asks.

The per-user installers need no password, which is why they're the official choice where the vendor has one.

**.NET on a Mac defaults to Microsoft's `.pkg`**, system-wide in `/usr/local/share/dotnet`, where IDEs
like Rider look, and on PATH through `/etc/paths.d/dotnet`. Its script asks `builds.dotnet.microsoft.com/dotnet/Sdk/<channel>/latest.version`
for the newest SDK, downloads `dotnet-sdk-<version>-osx-<arm64|x64>.pkg` and checks it against the `.sha512` Microsoft
publishes beside it before `installer` runs. That file is `<hash>  <file>`, so the check takes its first field. It needs a password, so its fix is run in a terminal, as the other `.pkg`s
are. `installer: user` chooses Microsoft's `dotnet-install.sh` instead: per user into `~/.dotnet`, no password, but it
doesn't put itself on PATH or set `DOTNET_ROOT` (Microsoft's docs say to add `export DOTNET_ROOT=$HOME/.dotnet` and
`export PATH=$PATH:$DOTNET_ROOT:$DOTNET_ROOT/tools` to `~/.zshrc`), and IDEs have to be pointed at `~/.dotnet`.
Whichever isn't chosen is another install when it's there. On Linux `dotnet-install.sh` is the only official one.

**Python on Windows is python.org's install manager**, which replaces the full installer python.org deprecated in 3.14.
Its script runs `pymanager install -y --update <version>`: `pymanager` rather than `py`, as python.org advises for
scripts, since the old launcher's `py` may come first on PATH; `-y` so it never asks; `--update` because without it an
older 3.14.x already there stays ("already installed"). Runtimes go per user into `%LocalAppData%\Python`.

**The install manager comes from python.org's MSI**, the docs' "advanced install": `python-manager-26.4.msi`, whose URL
and SHA-256 are in the catalog. It installs per machine, into `C:\Program Files\PyManager` (`pymanager.exe`, `py.exe`,
and `python.exe` and `python3.exe` shims), and puts that folder on the machine PATH, so it needs an administrator, once; after that any user installs
runtimes with `pymanager install`, with no prompt, in any session, over SSH too. On a clean Windows Server 2025 VM,
`msiexec /i … /qn /l*v …` exited 0 as an administrator and 1601 as a standard user. When `pymanager` isn't there, the
script downloads the MSI into `%TEMP%`, checks its SHA-256 before anything runs it, and then:

- elevated, runs `msiexec /i … /qn /l*v …` and waits for it;
- not elevated but at a console of its own (not SSH, not session 0, a window station, an interactive logon, and its
  input not redirected), runs it through UAC (`Start-Process -Verb RunAs`), which asks whoever is there;
- anywhere else prints what an administrator runs and exits 0, so the rest of `chezmoi apply` goes on.

A fix from HermitCrab runs chezmoi with its input redirected, so the script never puts up a UAC prompt under it. And
the check already knows: with no `pymanager`, in a session that isn't elevated, the toolchain is **missing** and waits on
an administrator (`ItemResult.NeedsPerson` is `Administrator`). The detail says what one runs in PowerShell (download,
hash check, `msiexec`), and a fix doesn't run the script but gives those commands and then the user's own, the same
state deletion and `chezmoi apply` a fix would have run. Once the manager is there, nothing waits on anyone: a fix runs
`pymanager install` as the user. A HermitCrab started before the MSI put Program Files on PATH asks
`C:\Program Files\PyManager\pymanager.exe` directly.

The MSI doesn't put `%LocalAppData%\Python\bin`, where `pymanager` puts `python3` and `python3.<minor>`, on PATH; `py`
works without it. Adding the toolchain says what to add to your user PATH, and the detail keeps saying it (`shell`).
Nothing of the install manager goes in a WinGet configuration.

**python.org's `.pkg` and your shell profile.** By default it edits the shell profile (its `PythonProfileChanges`
choice), a file chezmoi probably manages, which would then show as drifted. The script turns that choice off
(`installer -applyChoiceChangesXML`); its `/usr/local/bin` links put `python3` on PATH without it. The choice's id was
read from python-3.14.10-macos11.pkg with `installer -showChoicesXML`.

**The shell.** fnm needs `eval "$(fnm env --use-on-cd --shell zsh)"` in `~/.zshrc`, dotnet-install the two lines above,
rustup (run with `--no-modify-path`, so it leaves the profile alone) `. "$HOME/.cargo/env"`, and the Python install
manager `%LocalAppData%\Python\bin` on your user PATH. HermitCrab doesn't write
your shell profile: it's your dotfile, in chezmoi. Adding the toolchain says what to add, and the detail pane keeps
saying it (`shell`).

**Adding one.** The Add item screen's Toolchain kind offers this OS's runtimes, who can install each here, and the
versions to start from. Adding writes everything the choice needs, worked out and checked before anything is written:

- the spec item (official is for this OS only, since it means something different on each);
- mise's `[tools]` entry in its source (a template's too) and the `mise install` scripts; a config on this machine that
  isn't in the repo is refused, since chezmoi would replace it;
- or the WinGet resource, indented as the others are;
- or the installer's scripts, never overwriting one the repo has;
- and fnm or mise themselves in the Brewfile (`brew "fnm"`) or the WinGet configuration (`Schniz.fnm`, `jdx.mise`): this
  OS's file, created with its install script and `.chezmoiignore` line when the repo has none, and the other OS's when
  the repo has it.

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

## Item states

Every item ends in one of six states, listed here in the order a status list shows them:

| State | Meaning |
| --- | --- |
| **drifted** | Present, but different from the spec: a dotfile edited by hand, a setting changed back, the wrong version. |
| **missing** | Should be there and isn't. |
| **check failed** | The check couldn't produce an answer: the tool isn't installed, it timed out, or its file is broken. |
| **manual** | A manual step or wish nobody has ticked on this machine yet. |
| **can't check here** | Doesn't apply to this OS, or needs a desktop session and this is SSH. |
| **ok** | Matches the spec. |

"Can't check here" is decided **before** any command runs, from the item's `os` list, which platforms its
package manager runs on, and `session: local`. So it always says why, and it's never a failing command in
disguise.

"Check failed" is the one state the original spec didn't have. A broken check is neither drift nor
"not applicable", and calling it either would be dishonest.

## Each tool's quirks

These came from recording real output (see `tests/HermitCrab.Engine.Tests/Fixtures/`):

| Tool | Quirk | What HermitCrab does |
| --- | --- | --- |
| `brew bundle check` | Without `--no-upgrade`, an outdated package reads the same as a missing one. | Passes `--no-upgrade`, so outdated counts as ok: a Brewfile doesn't pin versions. |
| `brew bundle check` | Everything goes to stderr, mixed with warnings about the machine's own packages. | Reads only the `→ … needs to be installed` lines. Exit 1 with none of those means brew itself failed. |
| `winget configure test` | Says only "in" or "not in" the described state, so it can't tell missing from wrong-version. | When something isn't in state, also runs `winget export --include-versions` to see what's actually installed. |
| `chezmoi status` | Exits 0 even when files have drifted; `chezmoi verify` exits 1 but names no file. | Reads each line's second letter (what `chezmoi apply` would do): `A` is missing, `M` or `D` is drifted, and a file not listed is ok. Scripts are excluded. |
| `fnm list` | Every line starts with `*`; which version is current is only colour, on a terminal. `fnm current` fails without `fnm env` in the process. | Reads `fnm list`, whose `default` alias says the default. |
| `which -a` | Lists every copy, including one per shell's `fnm_multishells` directory. | Groups copies by who owns them. |
| `pkgutil --pkg-info` | Exits 1 with "No receipt for … found" when the `.pkg` was never installed. | Not there, not a failed check. |
| `mise ls --global --json` | Answers for the config on **disk**, which may differ from the repo's. A requested version that isn't installed is listed with `installed: false`; a tool the config doesn't ask for isn't listed at all. | Compares each tool's `requested_version` with what the repo's config asks for: same and installed is ok, not installed or not listed is missing, another version is drifted. Runs from the home directory, so a project's `mise.toml` doesn't count. |
| A setting's `check` on Windows | Runs in PowerShell, where unquoted `echo not set` prints two lines. | Starts PowerShell with `-NonInteractive -OutputFormat Text`; quote your strings. |

## Package versions

For each installed Homebrew formula or cask, each WinGet package and each mise tool, HermitCrab also shows the version installed
and the newest its package manager knows of, and marks it **↑** when there's an update. Other Brewfile entries
(`mas`, `vscode`, `whalebrew`) get no versions. An available update is information, not a state: the Brewfile
doesn't pin versions, so an outdated package stays **ok**. A WinGet resource that pins `settings.version` is
different: installed at another version, it is **drifted**, as before. So is a mise tool whose config on this
machine asks for another version than the repo's. Nothing is installed or upgraded.

| Tool | Read with | Notes |
| --- | --- | --- |
| Homebrew | `brew info --json=v2 --installed`, beside `brew bundle check` | Its per-package `outdated` is what `brew outdated` says. Only the Brewfile's entries are shown, not their outdated dependencies. A cask that updates itself (`auto_updates`) isn't counted outdated. |
| WinGet | `winget list`, beside `winget configure test` | Read as text (there's no structured output): columns from the header, which must be in English. |
| mise | `mise outdated --json`, beside `mise ls` | Lists only tools with a newer version **within what the config asks for** (`node = "22"` stops at 22.x), as `mise upgrade` would install; a tool it leaves out is up to date. It asks each tool's source, through mise's cache, so offline the newest is unknown and the check stands. |

"Newest" is only as fresh as the package manager's index. For Homebrew that's its last `brew update`, which the
detail pane shows as a date (the newest of `.git/FETCH_HEAD` and the API files in its cache); HermitCrab never
runs `brew update` itself. For winget the time of its last source refresh isn't known, and the detail pane says so.

## Profiles: one repo, different kinds of machine

A repo can hold, say, a `standard` Mac and a `minimal-dev` Mac. The machine's profile lives in **chezmoi's data**,
not in HermitCrab: the repo's `.chezmoi.toml.tmpl` asks once, at `chezmoi init`, and chezmoi keeps the answer in the
machine's own config.

```text
{{- $profile := promptChoiceOnce . "profile" "Which profile is this machine" (list "standard" "minimal-dev") -}}
[data]
    profile = {{ $profile | quote }}
```

- **The repo's profiles** are that question's list. HermitCrab reads it from whichever `.chezmoi.*.tmpl` the repo has
  (the list may also be a variable set with `list`).
- **This machine's profile** is `.profile` in `chezmoi data --format=json`. A repo with no question and no
  `profiles:` in its spec never runs that, so it behaves exactly as it did before profiles.
- **Packages:** the shared `Brewfile` plus `Brewfile.<profile>`, and `configuration.dsc.yaml` plus
  `configuration.<profile>.dsc.yaml`. Each file is checked with its own `brew bundle check` (or `winget configure
  test`). A profile file's packages are only for that profile: on another machine they show as "can't check here".
  Versions are the machine's, read once, so a profile's packages show theirs like the shared file's.
- **mise's tools** have no profile file: the config is a dotfile, so make it a template and put a profile's tools
  inside `{{ if eq .profile "work" }}…{{ end }}`. HermitCrab reads it as rendered for this machine, so another
  profile's tools aren't listed here at all, rather than showing as "can't check here". (mise's own
  `config.<env>.toml` would need `MISE_ENV` set on every machine, a second place to keep the profile.)
- **Spec items** take `profiles: [standard, …]`, which works like `os:`: an item for another profile is "can't check
  here", and no `profiles:` means every profile. A machine with no profile yet checks only what every profile shares,
  and HermitCrab warns that the repo has profiles.
- **The install script** a draft writes runs `brew bundle` on the shared Brewfile, then on this machine's profile's
  when it has one; both files' hashes are in it, so a change to either runs it again.

How chezmoi's questions behave, as tested with chezmoi v2.73.3 and `--no-tty`:

| What | What chezmoi does |
| --- | --- |
| `chezmoi init <repo>` with no answer | Clones, then fails at the question (`error calling promptChoiceOnce: EOF`). The clone stays. |
| `--promptChoice profile=standard` | Ignored: the flag is keyed by the question's **text**, not the data key. |
| `--promptChoice "Which profile is this machine=standard"` | Answers it. A comma or `=` in the question can't be passed this way. |
| An answer that isn't in the list | Saved anyway: chezmoi doesn't check it, so HermitCrab does. |
| `init` again, with a value already saved | Keeps the saved value (`Once`); `--prompt` asks again. |
| `--promptDefaults` with no default | Fails with EOF, like no answer. |

So the welcome screen clones, and when chezmoi stops at the profile question, offers the repo's profiles and answers
with `--promptChoice` keyed by the question it read from the template. "Start a new repo from this machine" names
this machine's profile (`standard` unless changed), writes the template with that one profile, and answers it the same
way. The status bar and Settings show the profile; it's changed with `chezmoi init --prompt`, not from HermitCrab.

## Running it

```text
hermitcrab status [--source DIR] [--json]
hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
```

- **`status`** checks every item and lists them grouped by state, with notes on anything that needs
  attention. It exits 0 when nothing needs fixing, 1 when something is drifted, missing or couldn't be
  checked, and 2 when the spec repo can't be loaded. `--json` puts the warnings and items on stdout.
- **`fix`** checks, then shows what `chezmoi apply` will do and the diff for each dotfile, then asks before
  applying, then checks the fixed items again. `--dry-run` stops after showing the plan; `--yes` skips the
  question. Without a terminal and without `--yes`, it changes nothing.
- The spec repo is chezmoi's source directory (`chezmoi source-path`), unless `--source` names another.

chezmoi asks before overwriting a file that was edited by hand, and with no terminal that question fails the
whole apply. So `fix` passes `--force` to chezmoi: you've already confirmed HermitCrab's plan, which says
"Overwrite ~/.zshrc with the source version, replacing the edits made on disk" for exactly those files.

`tests/e2e/mac-smoke.sh` runs `status` and `fix` end to end against real chezmoi and Homebrew in a
throwaway home directory, and `tests/e2e/windows-smoke.ps1` does the same on Windows against real chezmoi,
WinGet and PowerShell.

HermitCrab uses the same home directory chezmoi does: `%USERPROFILE%` on Windows, `$HOME` elsewhere. (.NET's
own answer on Windows ignores `USERPROFILE`, so with it pointed elsewhere a fix would have aimed at a
different home than the one checked.)

On Windows, WinGet's configuration feature has to be on, or every WinGet package reports "check failed" with
winget's own message, "Extended features are not enabled". Turn it on once per machine with
`winget configure --enable`. It updates App Installer from the Microsoft Store, which can take several
minutes and may end with an "operation aborted" error (`0x80004004`) when the update closes winget itself;
the feature is on all the same.

## Where things live

- `hermitcrab.yaml`: what every machine should have, at the root of the chezmoi source repo.
- `Brewfile` and `configuration.dsc.yaml`: the package lists, beside it, with `Brewfile.<profile>` and
  `configuration.<profile>.dsc.yaml` for packages only one profile has.
- `.chezmoi.toml.tmpl`: chezmoi's config template, which asks which profile a machine is.
- `dot_config/mise/config.toml` (or `.tmpl`): mise's config. It's a real dotfile, so it is **not** in
  `.chezmoiignore`; `.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl` and `.ps1.tmpl` run
  `mise install` when it changes.
- `.chezmoiscripts/run_onchange_after_install-<runtime>-<installer>.sh.tmpl` (and `.ps1.tmpl` for fnm): the toolchain
  scripts, which read their versions from `hermitcrab.yaml`.
- `fleet/<hostname>.yaml`: where one machine stands, meaning its manual-step ticks and the last check's
  states. It's committed beside the spec, and rewritten only when a state or tick changes.

All of these are in chezmoi's source directory, so **list them in `.chezmoiignore`**, or chezmoi copies them
into your home directory as if they were dotfiles:

```text
hermitcrab.yaml
Brewfile
configuration.dsc.yaml
Brewfile.*
configuration.*.dsc.yaml
fleet/**
```

HermitCrab warns when they aren't ignored, and leaves them out of the item list.

## In the code

- **`ITransport`** is the only way the engine touches a machine. It runs everything locally today, and it's
  the seam where SSH goes in phase 2.
- **`ItemCatalog`** merges the spec with the Brewfile, the WinGet configuration, mise's config and chezmoi's file list.
- **`Applicability`** decides "can't check here".
- **`RuntimeCatalog`** is the toolchains' data; **`ToolchainBackend`** checks them, handing mise's and WinGet's to
  those backends; **`ToolchainScripts`** writes their scripts.
- Each **`IBackend`** checks the items of one kind and returns one result per item. **`Checker`** runs them
  in parallel and streams the results.
- **`Fixer`** turns drifted and missing items into `chezmoi apply` runs.
- **`Workspace`** loads all of it for one machine; the CLI, and later the TUI, start there.
