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
    C4[the item's check command] --> S[Settings]
    C5[fleet file ticks] --> M[Manual steps and wishes]
  end
  subgraph Fix["Fix: make it right"]
    A[chezmoi apply] --> F1[writes dotfiles]
    A --> F2["runs run_onchange_ scripts → brew bundle / winget configure / setting scripts"]
  end
```

## Why chezmoi can't do the checking

chezmoi knows two things:

1. **The files it manages:** whether `~/.zshrc` on disk matches its source. That's what `chezmoi status`,
   `diff` and `verify` report, and it's why dotfiles *are* checked through chezmoi.
2. **The scripts it has run:** for each `run_onchange_` script, a hash of the script's contents from the last
   time it ran (its "scriptState").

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
reinstall the hand-uninstalled Ghostty. So a fix for a drifted package or setting first clears that script's
entry in chezmoi's scriptState, then runs `chezmoi apply`. The check side knows a fix is needed; chezmoi
still carries it out.

## The item kinds

The spec (`hermitcrab.yaml`) lists five kinds of item:

| Kind | Listed in | Checked by | Fixed by |
| --- | --- | --- | --- |
| `package` | The Brewfile or the WinGet configuration; the spec only adds a note | `brew bundle check` / `winget configure test` | `chezmoi apply`, which runs the package script |
| `dotfile` | chezmoi's source; the spec only adds a note | `chezmoi status` / `diff` | `chezmoi apply` |
| `setting` | The spec, with its own `check` and `apply` | The `check` command: exit 0 means in place | The `apply` script, run through chezmoi |
| `manual` | The spec | A tick in this machine's fleet file | A person |
| `wish` | The spec | A tick in this machine's fleet file | A person, until it's automated and becomes a `setting` |

Packages and dotfiles stay in their own files, so there's never a second list to keep in sync. Anything the
Brewfile lists shows up as an item even if the spec never mentions it.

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
| A setting's `check` on Windows | Runs in PowerShell, where unquoted `echo not set` prints two lines. | Starts PowerShell with `-NonInteractive -OutputFormat Text`; quote your strings. |

## Where things live

- `hermitcrab.yaml`: what every machine should have, at the root of the chezmoi source repo.
- `fleet/<hostname>.yaml`: where one machine stands, meaning its manual-step ticks and the last check's
  states. It's committed beside the spec.

## In the code

- **`ITransport`** is the only way the engine touches a machine. It runs everything locally today, and it's
  the seam where SSH goes in phase 2.
- **`ItemCatalog`** merges the spec with the Brewfile, the WinGet configuration and chezmoi's file list.
- **`Applicability`** decides "can't check here".
- Each **`IBackend`** checks the items of one kind and returns one result per item.
- The fixer (not built yet) turns drifted and missing items into `chezmoi apply` runs.
