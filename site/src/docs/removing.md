---
title: "Removing and uninstalling"
navTitle: "Removing and undoing"
order: 8
description: "Removing items from the spec, uninstalling packages, undoing settings and opting in to Windows app cleanup."
---

**Removing a spec item never uninstalls it.** Taking an item out of the spec and taking it off the machine are two different
things, and HermitCrab keeps them apart:

- **Removing from the spec** stops HermitCrab managing it: its line goes from `hermitcrab.yaml` and its native file (the
  Brewfile, the WinGet configuration, mise's config). That never uninstalls software or deletes a file from the machine:
  the package stays installed and the dotfile stays on disk; HermitCrab just stops checking them. In the repo, removing
  the last toolchain a chezmoi install script serves also deletes that script, since nothing uses it any more; a script
  another item still needs stays, and so does a package a remaining toolchain installs with (fnm or mise in the
  Brewfile), whose removal is refused, naming the toolchain. An item disappearing from the spec, by this or by an edit to
  the repo, never leads to an uninstall.
- **A package linked to another OS's** ([one item for both](/docs/adding-packages/#linked-packages-one-item-for-both-oses))
  asks which to remove: `y` only this OS's, `b` both, and no is still the default. The question names the one that would
  stay. Removing only this OS's takes the link off too, so the other is an item of its own again: on Windows the
  Brewfile line stays without its `# winget:` link, and on a Mac the Brewfile line goes and the WinGet package stays in
  the configuration. Both files change together or not at all.
- **Uninstalling** is a person's explicit choice, for one item at a time, from the TUI's Enter menu on a package or
  toolchain HermitCrab has seen installed. Apply, fix, setup and sync never uninstall these items automatically.
- **Windows app cleanup** uses a separate, opt-in list for the current account. Open the **Cleanup** tab or run
  `hermitcrab debloat` to preview it. The picker asks before each removal. Setup can apply an approved profile
  automatically, including with `--yes`. The app list and automatic mode follow the repo profile to new machines.
  Higher-risk apps always need a person to confirm.

Before a package or toolchain uninstall, the TUI shows exactly what will run: the command for each place the item came from, as the package
manager's own documentation gives it. For a toolchain that's its chosen installer's command only: other copies of the
runtime (another installer's, one on PATH) stay where they are, and the confirmation names each HermitCrab found, with
how to remove it, as the detail pane does.

| Installed by | What runs |
| --- | --- |
| Homebrew, a formula / a cask | `brew uninstall <formula>` / `brew uninstall --cask <cask>` |
| WinGet (a package, or .NET or a toolchain the official installer put there through WinGet) | `winget uninstall --id <id> --exact` |
| mise (a tool, or a toolchain through mise) | `mise uninstall <tool>@<version>`, the version its check saw installed |
| fnm | `fnm uninstall <version>` |
| rustup | `rustup toolchain uninstall <name>` (rustup itself stays) |
| The Python install manager | `pymanager uninstall <tag>`, which asks you to confirm itself (https://docs.python.org/3/using/windows.html: "The `--yes` option bypasses the confirmation prompt", so it isn't passed) |

Where there's no single safe command, nothing runs, and the TUI says so and shows the steps instead: Microsoft's `.pkg`
for .NET on a Mac (Microsoft's documented `sudo rm -rf /usr/local/share/dotnet/…/<version>` per version and `sudo pkgutil
--forget` for its receipts, linked to https://learn.microsoft.com/dotnet/core/install/remove-runtime-sdk-versions?pivots=os-macos),
nodejs.org's and python.org's `.pkg`s, the dotnet-install script's `~/.dotnet`, and Mac App Store apps. Dotfiles,
settings, manual steps and wishes have no uninstall at all.

The question is short so it reads at a glance, the same for uninstall, undo and remove from the spec: what it removes in
one line ("Homebrew formula ripgrep 14.1.1"), each command on one line (the middle of a long one cut to `…`), one line on
how it runs, and the answers. Everything else is behind `i` (more), never shown by default: the other installs left in
place and how to remove each, the notes, the commands in full, a link. The box is as wide as that needs, up to 76
columns. After the uninstall runs, the terminal prints those notes again under the outcome.

The confirmation defaults to **No**. A yes runs it with a terminal, as [Set up this machine](/docs/setup/#where-commands-run)
does, because an uninstaller can ask a question or for a password (`sudo` in a cask's uninstall): in the terminal pane,
or handed over to the plain terminal when the pane can't be used. The commands are printed and run, stopping at the first
that fails, with how it went. When the pane is closed (or the TUI starts again) the screen opens with the outcome and,
when the uninstall worked, offers to remove the item from the spec too: kept there, the next apply would install it again.

## Undoing a setting

A setting picked from the settings library (generated from yannbertrand/macos-defaults and
ChrisTitusTech/winutil) can be undone, and only as a person's choice, the way an
uninstall is: **Undo…** (`u`) in the Enter menu of that setting. Nothing else undoes one: apply, fix, setup, saving and
taking it out of the spec never do, nothing in a pulled change to the spec leads to it, and there's no `hermitcrab` verb
or flag for it. A setting written by hand has no Undo, since HermitCrab can't know what it changed.

Each tweak carries, as data beside its `check` and `set`, what it writes: on macOS the `defaults` domain and key and the
app its `set` restarts (`killall Finder`); on Windows each registry value, with WinUtil's `OriginalValue`, Windows' own
value (or none, where WinUtil removes it). Each slot, the name a saved value's file takes, is one plain file name (letters,
digits, `.`, `-`, `_`, never `..`), so a saved value can't land outside HermitCrab's undo folder.

HermitCrab knows a setting came from the library because the add screen records it: picking a tweak and adding it writes
`tweak: <its id>` on the item. Only a setting that records a tweak, with that tweak's `check` still, offers Undo; one
written by hand doesn't, even with a check copied from the library, and neither does a library setting whose check was
changed, since it may no longer be the same setting.

**Saved before it's set.** The chezmoi script a library setting gets first saves what's there, once, on this machine:
`~/Library/Application Support/HermitCrab/undo/<domain>.<key>` holds `defaults read-type`'s type and `defaults read`'s
value, or `absent` when the key wasn't set; on Windows `%LOCALAPPDATA%\HermitCrab\undo\<tweak>.json` holds each registry
value's kind and value, or that it wasn't there. Never in the spec repo: it's this machine's. Only the first set saves, so
running the script again, or a second tweak on the same key (the Dock on the left, then on the right), keeps what was
there before HermitCrab.

**What Undo runs:**

| Saved | macOS | Windows |
| --- | --- | --- |
| A value | `defaults write <domain> <key>` with `-bool`, `-int`, `-float` or `-string` and the value, by its saved type | `Set-ItemProperty` with its own kind (DWord, QWord, String, ExpandString) |
| A value it can't write back exactly | Nothing: a dictionary, array, data or date | Nothing: Binary, MultiString or another kind |
| Not set before | `defaults delete <domain> <key>` | `Remove-ItemProperty`, if it's there |
| Nothing (set before HermitCrab saved values, or on another machine) | `defaults delete <domain> <key>`: macOS's own default | WinUtil's `OriginalValue`, or `Remove-ItemProperty` where it has none |

**A saved value is never lost.** One HermitCrab can't write back exactly refuses the undo: nothing runs, and the question
says where the saved value is, to put back by hand. A saved file that can't be read is refused the same way. On Windows
the restore stops at the first error, and removes a value only if it's there. A restore that fails keeps the saved value,
so it can be tried again. Then the app the `set` restarted is restarted the same way (`killall Finder`), so the value takes effect; an app
that isn't running doesn't make the undo fail, it picks the value up when it starts. Once the value is back, the saved
file is deleted, so a later set saves afresh.

The question shows the exact commands and defaults to **No**. A yes runs them with a terminal, as an uninstall does (the
terminal pane, or the plain terminal as the fallback); afterwards the screen offers to take the setting out of the spec as
a separate question: kept there, the next apply sets it again.
