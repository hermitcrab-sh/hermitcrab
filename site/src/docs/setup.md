---
title: "Setting up a clean machine"
navTitle: "Setting up a machine"
order: 6
description: "From nothing to set up: prerequisites, the repo, then one chezmoi apply."
---

Run `hermitcrab` on a machine with nothing on it, and it takes it the rest of the way: HermitCrab's own prerequisites,
the spec repo, then everything the repo describes, in one `chezmoi apply`. `hermitcrab setup REPO` does the same with no
TUI, for scripts and test VMs.

1. **Prerequisites**, in the plain terminal: the package manager, git and chezmoi.
2. **The repo**: clone it (with a profile), draft one from this machine, or point at a folder.
3. **The order**: package scripts become `before_` scripts.
4. **The shell's lines** go into the shell profile's chezmoi source.
5. **One `chezmoi apply`** of everything, with the terminal.
6. **Every item is checked again**, and the status screen opens.

## The exception: HermitCrab's prerequisites

HermitCrab can't do anything without chezmoi and git, or without the package manager its package scripts call. So, the one
exception to it never installing anything, it installs those, each with its own official installer, after showing what's
missing and the exact commands, and asking once:

| OS | Package manager | git | chezmoi |
| --- | --- | --- | --- |
| macOS | Homebrew's `install.sh` (https://brew.sh), after `sudo -v` | The Xcode Command Line Tools, which Homebrew's installer installs; `brew install git` if Homebrew is already there without them | `brew install chezmoi` |
| Windows | WinGet: can't be installed from here, so HermitCrab says how (App Installer from the Store; Microsoft's `Repair-WinGetPackageManager` PowerShell where there's no Store) | `winget install --id Git.Git -e --source winget …` | `winget install --id twpayne.chezmoi -e --source winget …` |
| Linux | The distribution's own; Homebrew only when the repo's Brewfile has something for Linux (below) | The distribution's package manager, named from `/etc/os-release` (`apt-get`, `dnf`, `pacman`, `zypper`, `apk`), with `sudo` | chezmoi's installer, `sh -c "$(curl -fsLS get.chezmoi.io)" -- -b "$HOME/.local/bin"` (or wget) |

How it's run:

- **Where:** before the TUI starts, in the plain terminal. `hermitcrab` with nothing to install says nothing and opens the
  TUI. Otherwise it waits for ↵ once it's done, so you read how it went, and why when an install failed, before the TUI
  covers it.
- **What you see**: a small banner (a crab, the name, the
  version `--version` gives and a welcome), then a checklist, one line per prerequisite with its mark, its state and why
  HermitCrab needs it, then one question naming what will be installed and saying the Mac asks for the password once.
  While they install, the checklist is drawn again in place with a live line: the latest line the current installer
  printed, cut to the terminal's width, and the log's path. At the end it says they're all ready and what happens next.
- **The log:** the output of every installer that runs collected (all but `sudo` and Linux's `sudo sh -c '…'`, below,
  which have the terminal) goes to `~/Library/Logs/hermitcrab/setup-<time>.log` on macOS,
  `%LOCALAPPDATA%\HermitCrab\Logs\` on Windows, and `$XDG_STATE_HOME/hermitcrab/logs` (`~/.local/state`) on Linux,
  not to the screen. When one of those fails, its last 15 lines are shown, with the log's path. When the log can't be
  written (the folder can't be made), the install goes on without one, and the failure tail is still shown.
- **The terminal:** colour only when the output is a terminal and `NO_COLOR` isn't set (24-bit for `COLORTERM=truecolor`
  or `24bit`, and in Windows Terminal; xterm's 256 only when `TERM` contains `256color`; otherwise none), every colour a token from the Nocturne theme; ASCII marks and an ASCII crab without a UTF-8 locale; and with no
  terminal (piped, `TERM=dumb`) no escapes at all, each change a line of its own.
- **Passwords:** `sudo -v` runs with the terminal (nothing is redirected), so it asks for
  the password once, there. The installers after it run with their output collected, but they keep
  the terminal as their controlling terminal, so what they run through `sudo` uses the password `sudo -v` took, and a
  prompt they write to `/dev/tty` still reaches you. On a Mac Homebrew's installer runs with `NONINTERACTIVE=1`: you've
  already confirmed the plan, so it doesn't ask again, and its `sudo -n` uses that password (read in Homebrew's
  `install.sh`, 2026-11-10). It also installs the Command Line Tools headlessly, through `softwareupdate`. On Linux the
  distribution's `sudo sh -c '…'` keeps the terminal, since it asks for the password itself.
- **Git on a Mac** is checked with `xcode-select -p` before `git` is run: without the Command Line Tools, `/usr/bin/git` is
  a stub that opens Apple's install dialog.
- **Afterwards** each is detected again, and what was installed goes on this process's PATH, so chezmoi and the scripts it
  runs find it: Homebrew's prefix (`/opt/homebrew/bin` and `sbin`, what `brew shellenv` adds) and `~/.local/bin` first; on
  Windows the PATH is read back from the registry, where installers write it. A command that failed is named with what
  it said; without git and chezmoi, setup stops there.

**Homebrew on Linux** is installed only when the repo's Brewfile, or this machine's profile's, has something Linux
installs: a formula (or a `vscode` or `whalebrew` entry) that the spec doesn't keep to other OSes or profiles. Casks and
Mac App Store apps count as macOS-only, so a Brewfile of only those installs nothing (Homebrew's Cask Cookbook does allow a
cask marked `depends_on :linux`; HermitCrab doesn't look inside casks). Only the repo says this, so it's planned once the
repo is here, at the start of setting the machine up, and asked about the same way:

- **Its requirements first,** as https://docs.brew.sh/Homebrew-on-Linux#requirements lists them, each found by its
  command (`gcc`, `make`, `curl`, `file`, `git`, `ps`), installed with the docs' command for the distribution:
  `apt-get install build-essential procps curl file git` on Debian and Ubuntu, `dnf group install development-tools` and
  `dnf install procps-ng curl file` on Fedora (`'Development Tools'` on CentOS Stream and RHEL), `pacman -S base-devel
  procps-ng curl file git` on Arch; with `sudo`, unless HermitCrab runs as root. Another distribution is explained, and
  Homebrew waits for it.
- **Then Homebrew's installer**, as on a Mac (`sudo -v`, then `NONINTERACTIVE=1`): it needs sudo to create
  `/home/linuxbrew/.linuxbrew`. As root, it runs only in a container (Docker, Kubernetes, CI); elsewhere it stops with
  "Don't run this as root!" (read in its `install.sh`, 2026-11-10), so run setup as your own user.

Without Homebrew the Brewfile's packages are left, and the check says why.

Everything after this goes through chezmoi, as always.

## Where commands run

Homebrew's casks, the `.pkg` toolchain installers and uninstallers ask for a password or a question, and a TUI's own
screen can't take that prompt (the installer would wait for ever). So everything that can ask runs with a terminal of
its own: **Set up this machine** (`S`, `:setup`, or the What's next panel's first line on a machine that's never been
checked or has items not right), the Enter menu's **Fix** / **Fix (install)**, **Uninstall…**, **Undo…** and **Install mise**.

**In the terminal pane.** By default they run in a pseudo-terminal drawn in a pane over the body, its 16 colours drawn from the theme. It runs the command exactly as handing the terminal over (below) would, so the plans, their output, `stopping at the first that fails`
and the never-automatic gates are the same: an uninstall or undo runs only with the person's yes. While it runs:

- **Every key goes to it**, raw: Alt, the function keys and Esc at once, a paste as a paste, and a password typed into
  `sudo`'s prompt (nothing is drawn; `sudo` turns echo off). ⇧PgUp/⇧PgDn and the mouse wheel scroll back through its
  output.
- **`^]` stops it** (the caption's `^] stop` too). It asks first. On macOS and Linux `y` sends SIGTERM to the command and
  everything it started, then SIGKILL to whatever of them is still running after three seconds; on Windows it stops the
  command at once. Any other key keeps it running and isn't passed on.
- **When it exits** the caption shows its exit code (green for 0), and the output stays until ↵ or esc closes the pane.
  Then HermitCrab carries on as it did after a handoff: a fix checks its items again and the status line says how it went;
  the rest read the spec again and open on the outcome, an uninstall or undo then offering to take the item out of the
  spec, and Install mise on Settings.

**Handing the terminal over** is the fallback: for the Spec view's `e`, which needs the whole terminal; when the
pseudo-terminal can't start (on an OS where it isn't supported); and for everything when
`HERMITCRAB_NO_PANE=1` is set, for troubleshooting. The TUI, which runs as a child of a small host process, writes its request and exits; the host runs it in the plain terminal, showing the plan and
asking where it asks, waits for ↵ and starts the TUI again. Its keys can't be stolen by the TUI's reader: the process that
ran the TUI has exited.

The Spec view's `e` opens the file in `$VISUAL`, else `$EDITOR`, else `vi` or `nano` (Notepad on Windows), and when the
editor exits the TUI starts again on the Spec view at that file, with the spec read again. With no editor at all the TUI
stays put and says where the file is.

## The order

chezmoi runs `run_before_` scripts first, then writes the files and runs the other scripts together, in the order of their
target names, then runs `run_after_` scripts (https://www.chezmoi.io/reference/application-order/). So:

- **Package scripts are `before_`** (`run_onchange_before_install-packages`): Homebrew and WinGet install mise, fnm and the
  apps before any file is written or setting applied.
- **mise's and the toolchains' scripts are `after_`**, so mise's config is on disk when `mise install` reads it, and fnm
  is installed when its script runs.
- Dotfiles (the shell profile with its new lines among them) and settings come in between.

Repos drafted before this named the package script `run_onchange_install-packages`, among the files. Recorded with chezmoi
v2.73.3: a setting's script that sorts before it (`caps-to-escape`) ran **before** the packages were installed. Setup
finds every package script (one that runs `brew bundle` or `winget configure`) that isn't `before_` and offers to rename
it; `--yes` renames. chezmoi keys a `run_onchange_` script's state by its target name, which has no `before_` in it, so
the rename runs nothing again (also recorded with v2.73.3). A script that runs `mise install` too is left alone, since run
first it would read mise's config before chezmoi writes it.

## The shell's lines

mise and fnm need a line in the shell profile, or what they install isn't on PATH there; so does Homebrew where its prefix
isn't on PATH already (`/opt/homebrew` on Apple silicon, `/home/linuxbrew/.linuxbrew`). Setup works out which the repo
needs here (mise's tools or a toolchain through mise, a toolchain through fnm, a Brewfile), finds the login shell's
profile (`~/.zshrc`, `~/.bashrc`, or PowerShell's `Documents\PowerShell\Microsoft.PowerShell_profile.ps1`), and leaves out a
line the profile already has (`mise activate`, `fnm env`, `brew shellenv`). Each line is its tool's documented one behind a
test that the tool is there, so a profile shared with machines that lack it stays harmless:

```sh
[ -x /opt/homebrew/bin/brew ] && eval "$(/opt/homebrew/bin/brew shellenv)"
command -v mise >/dev/null 2>&1 && eval "$(mise activate zsh)"
command -v fnm >/dev/null 2>&1 && eval "$(fnm env --use-on-cd --shell zsh)"
```

Where they go depends on the profile:

| The profile | What setup does |
| --- | --- |
| chezmoi manages it | Asks, then adds the lines to the end of its source file (a template's too); the apply writes them. `--yes` adds them. |
| It's here, but chezmoi doesn't manage it | Asks whether to start managing it: `chezmoi add`, which copies it into the repo as it is (say no if it holds a token), then the lines. `--yes` alone never does that; `--manage-shell-profile` does. Otherwise the lines are shown, to add by hand. |
| There isn't one | Asks whether to start one in the repo with just the lines; every machine applying the repo gets it. As above for `--yes`. |
| Encrypted, `modify_`, `symlink_` or `create_` | Shows the lines: a line can't just be added to those. |
| Another shell (fish) | Shows the lines in zsh's form and says to set it up as the tools' docs say. |

The lines are added before the apply, so the same `chezmoi apply` writes the profile with everything else.

## Applying everything

Setup checks every item, then shows the plan: what's where, and each script it will run again (a drifted or missing item's
script has its state cleared first, as a fix does). After one confirmation, `chezmoi apply` runs over the whole source
with the terminal, which also runs every script chezmoi hasn't run yet: on a new machine, all of them. Then every item is
checked again and the fleet file records it, and the status shows what's done and what's left: manual steps, and anything
that failed, with why.

**Files changed on this machine are never replaced unasked.** Setup is offered on machines that aren't clean too, so the
apply has no `--force` (unlike `hermitcrab fix`, whose confirmation names each file it overwrites). Recorded with chezmoi
v2.73.3, a plain apply treats two kinds of file differently:

| The file | `chezmoi status` | A plain `chezmoi apply` | What setup does |
| --- | --- | --- | --- |
| chezmoi wrote it, and it was changed since | `MM` | Asks (diff, overwrite, skip…) in a terminal; without one, fails at the question and leaves it | In a terminal, lets chezmoi ask: the apply runs without `--no-tty` so it can |
| It was here before chezmoi managed it (a `~/.zshrc` from before setup) | ` M`, with no `entryState` record | Replaces it **without asking** | Names it and asks first; a no applies nothing |

With `--yes`, or without a terminal, either kind stops the setup before anything is applied, naming the files (exit 1),
since nobody is there to choose. `--overwrite-local-changes` replaces them with the repo's version (`chezmoi apply
--force`). To keep yours instead, `chezmoi add` or `chezmoi merge` them into the repo first. If `chezmoi status` itself
fails, setup applies nothing, as it can't tell what would be lost.

`hermitcrab setup` exits 0 when everything is set up apart from manual steps, items that don't apply to this machine, and
items that wait on a person this session can't stand in for: official Python on Windows in a session that isn't elevated,
whose install manager an administrator installs once (`NeedsPerson`; see Toolchains). The closing summary names each of the
last kind with what that person runs, so exit 0 never hides one. One that's also drifted by another install of its runtime
(Homebrew's Python, say) still fails setup: removing that is a different job, which setup counts as left anywhere. It exits
1 when anything else is left, a prerequisite is missing, the apply failed, a file changed here would be replaced, or you
said no, and 2 when the repo can't be got
or loaded. Without a terminal and without `--yes`, it asks nothing and changes nothing.

