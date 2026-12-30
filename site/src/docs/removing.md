---
title: "Removing choices from a profile"
navTitle: "Removing choices"
order: 8
description: "Exclude a choice from one profile, change a shared group or start in a fresh folder."
---

To leave a choice unmanaged in one profile, open [Spec](/docs/using/) and start a draft
with `e`. Open **Profiles** and press `x` for exceptions. Select an inherited entry
and press `x` to exclude or restore it. For example, `excludes: [toolchains.node]`
leaves all Node versions unmanaged in that profile.

To change a shared group, open it in **Groups**, select the entry and press `d`.
Review the affected profiles with `v` before saving. Regenerate the affected outputs.
Removing a choice leaves the installed software in place. For optional Windows app
removal see [Windows cleanup](/docs/setup/#optional-windows-app-cleanup).

## Starting over on this computer

To try a new profile, leave your existing source intact. Choose a fresh empty folder
with `hermitcrab --source DIR`, then choose **Blank** or **Sample**.
If you already ran a reset, the same choices are available on a fresh launch.

**Reset is destructive.** The separate `hermitcrab reset` command can remove local
source and configuration files. Creating a new profile does not require a reset.

**What it deletes**, each path shown in full before anything happens:

- chezmoi's local repo, the source folder as chezmoi itself reports it (`chezmoi dump-config`), wherever it is. Deleted
  with `chezmoi purge`, pointed only at that folder and the cache.
- chezmoi's config file (`chezmoi.toml`, or `.yaml`, `.json`, `.jsonc`) and its state (`chezmoistate.boltdb`), one file at
  a time. Their folder goes too only when nothing else is left in it.
- chezmoi's cache folder, when it's chezmoi's own: one named `chezmoi` that isn't inside, and doesn't hold, the repo,
  chezmoi's config folder or HermitCrab's folders.
- HermitCrab's cache (the package index and remembered package matches), its preferences (`preferences.json`, with the
  repo's place) and `first-run.txt` (the setup questions asked once on a computer).

| | chezmoi, by default | HermitCrab's cache | HermitCrab's preferences and first-run.txt |
| --- | --- | --- | --- |
| macOS | `~/.local/share/chezmoi`, `~/.config/chezmoi/`, `~/.cache/chezmoi` | `~/Library/Caches/hermitcrab` | `~/Library/Application Support/HermitCrab/` |
| Linux | `~/.local/share/chezmoi`, `~/.config/chezmoi/`, `~/.cache/chezmoi` | `~/.cache/hermitcrab` | `~/.config/HermitCrab/` |
| Windows | `%USERPROFILE%\.local\share\chezmoi`, `%USERPROFILE%\.config\chezmoi\`, `%USERPROFILE%\.cache\chezmoi` | `%USERPROFILE%\AppData\Local\hermitcrab\cache` | `%APPDATA%\HermitCrab\` |

**What it never touches**, and says so: installed apps and tools (chezmoi and mise included), the dotfiles chezmoi
already wrote to the home folder, git's name and email, the GitHub sign-in, what's saved for undoing settings (no setting
is undone), HermitCrab's setup logs, and anything on GitHub. In chezmoi's config folder it deletes only chezmoi's own
config file and state: a key beside them (`key.txt`), any other file and any folder stay exactly where they are. So does
a key chezmoi's config names (`age.identity`, `age.identities`), wherever it is. The confirmation lists each kept path,
never its contents, and the result lists them again. A `cacheDir` that isn't chezmoi's own (`~/.cache`, say) is kept too,
with the reason, and the rest of the reset goes ahead.

**Work that may exist nowhere else.** Before asking, it checks the local repo for what deleting it would lose, and says
each in plain words: changes not committed, files git doesn't track (ignored ones too), commits on a branch that no
remote has, stashes, a repo with no remote at all, and a key inside the repo that isn't committed and pushed. Commits
counted as pushed are checked with the remote itself (`git ls-remote --heads`, read-only, with no prompt and a short
wait), by commit, not by branch name: only when the commits its branches are at now hold every commit here is nothing
lost. A remote that moved on since the last fetch is fine: its new commits are fetched as objects only, with no ref
changed, to see that they still hold this computer's. A remote that doesn't answer (offline included), says the repo
isn't there, no longer has a branch, or was rewritten (force-pushed), counts as "this may be the only copy". So does a
check that can't run. The remote is named by its name and host only, never its
URL. This computer's own `fleet/<host>.yaml`, as HermitCrab wrote it, isn't counted (it's listed as going); one HermitCrab
can't tell it wrote is.

**The question defaults to No.** With nothing to lose, `y` goes ahead. With work that may be lost, the screen says what
and how to keep it: use your normal Git workflow for changes and commits, `git stash pop`
first for a stash, and a copy somewhere else for files git ignores and keys, which saving doesn't keep. Only typing
`reset` goes ahead.
`--yes` skips the question only when nothing would be lost; otherwise it refuses unless `--discard-changes` is given too.
Without a terminal and without `--yes`, nothing changes. Just before deleting, it looks again: anything to delete, or
work that may be lost, that wasn't on the screen stops it, with nothing changed.

**It stops and explains** when chezmoi's source folder is a link, isn't a git repo, sits inside another repo, or is the
home folder or holds it. With chezmoi not installed and nothing of HermitCrab's there, it says there's nothing to clear.
If something can't be deleted (a file in use on Windows), it says what was cleared and what's still there and exits 1;
running it again finishes the job. At the end it says that `hermitcrab` starts the first run, and that the repo on GitHub
is still there, but only when the remote confirmed it just before.
