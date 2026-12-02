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
    C4[the item's check command] --> S[Settings]
    C5[fleet file ticks] --> M[Manual steps and wishes]
  end
  subgraph Fix["Fix: make it right"]
    A[chezmoi apply] --> F1[writes dotfiles]
    A --> F2["runs run_onchange_ scripts → brew bundle / winget configure / mise install / setting scripts"]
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
- **A dotfile:** `chezmoi apply ~/<path>` for that file alone.

## The item kinds

The spec (`hermitcrab.yaml`) lists five kinds of item:

| Kind | Listed in | Checked by | Fixed by |
| --- | --- | --- | --- |
| `package` | The Brewfile, the WinGet configuration or mise's config; the spec only adds a note | `brew bundle check` / `winget configure test` / `mise ls` | `chezmoi apply`, which runs the package script |
| `dotfile` | chezmoi's source; the spec only adds a note | `chezmoi status` / `diff` | `chezmoi apply` |
| `setting` | The spec, with its own `check` and `apply` | The `check` command: exit 0 means in place | The `apply` script, run through chezmoi |
| `manual` | The spec | A tick in this machine's fleet file | A person |
| `wish` | The spec | A tick in this machine's fleet file | A person, until it's automated and becomes a `setting` |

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
- Each **`IBackend`** checks the items of one kind and returns one result per item. **`Checker`** runs them
  in parallel and streams the results.
- **`Fixer`** turns drifted and missing items into `chezmoi apply` runs.
- **`Workspace`** loads all of it for one machine; the CLI, and later the TUI, start there.
