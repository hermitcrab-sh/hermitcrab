---
title: "Adding packages"
navTitle: "Adding packages"
order: 3
description: "Search Homebrew, WinGet and mise for one package or a whole list, then write them into the repo's own files."
---

The **Package** kind of Add packages, toolchains or settings (`a`), the one it opens on, finds a package and writes it into the repo's file for it, so the usual fix
installs it through chezmoi. HermitCrab installs nothing itself: after adding, a package that isn't installed here shows as **missing** until
`f` (or `chezmoi apply`) runs its package script; one that's already installed shows as **ok**. Adding reloads the repo, as every add does, so the status screen lists it
straight away.

1. **Query.** Homebrew (its JSON index, cached), WinGet (`winget search`) and mise (`mise registry --json`) are searched at once.
2. **Results** go up as each source answers.
3. **Pick one** and HermitCrab shows what it will write, and where: the Brewfile (or a profile's), the WinGet configuration (or a profile's), or mise's `[tools]`, plus `hermitcrab.yaml` when you add a note or a setup stage.

**A list of packages.** Know what you want already? Press `+` on the Package kind, or just type a comma or paste a few
lines into the search, and give it a list: `chrome, vscode, ripgrep, node`, or one name a line. Names are separated by
commas or new lines (spaces are part of a name, as in `visual studio code`), and a list written as a sentence works too:
`chrome, ripgrep, node and task.` gives four names. A name on a line of its own is kept whole, `and` and all. Blank
lines, bullets and repeats are ignored. `⇥` searches every name, three at a time, and `esc` stops it.

The review shows each name with its match, source and state:

| State | What it means |
| --- | --- |
| ready | One clear match: the name is the package's id, name or alias (`rg` for `ripgrep`). When mise has a tool of the same name too, it's only ready if they're plainly the same project, such as both installing from the same GitHub repository; then Homebrew's or WinGet's is picked. |
| needs a choice | Something was found, but nothing the name clearly means (`chrome` for the `google-chrome` cask), or two packages share the name and may be different software (Homebrew's `task` is Taskwarrior, mise's is go-task). It's also never picked for you when a package manager didn't answer. `↵` lists what was found, with the highlighted one in full under them, as the search shows it: its installs, its description and its page (`^o` opens it). |
| already listed | The repo has it already, in the file chosen. |
| refused | It can't be added; the reason is shown under the rows. |
| not found | Nothing by that name. `e` edits the name and searches again. |
| same as … | An earlier name has the same match: it's added once. |
| skipped | `x` leaves it out; `x` again brings it back. |

Choose who they're for once with `←→` (the same choices as one package's For row; mise's config is always every
machine's), then `a` adds every ready row in one go. Nothing is written until every file has been worked out and checked,
so if one package can't go in, none do, and the review says why. A list has no Setup stage or note: add a package that
needs one on its own. One typed on the form before you open the list isn't used, and the list says so.

**Where it searches.** This machine's own package managers: Homebrew's formulae (and its casks on a Mac) and mise on
macOS and Linux; WinGet and mise on Windows. A backend turned off in Settings isn't searched. The sources run at once and
each one's results go up as it answers; one that's missing, offline or past its time limit says so beside the others' and
holds nothing up. A query needs two letters; a leading `-` is dropped, so it never reaches a command as an option.

| Source | Searched with | Notes |
| --- | --- | --- |
| Homebrew | https://formulae.brew.sh/api/formula.json and `cask.json`, cached | Names, descriptions, versions and homepages without running brew. Cut down to what a search needs and kept in HermitCrab's cache (`~/Library/Caches/hermitcrab/brew-index.json`, `~/.cache/hermitcrab/` on Linux): about 3 MB, from 50 MB of JSON that's 8 MB gzipped. A cache older than a day is refreshed with its ETags, so an unchanged index costs a 304. Offline, the old cache is searched and the results say how old it is; with no cache at all, `brew search --formula` / `--cask` and `brew info --json=v2` answer from Homebrew's own copy of the index. Disabled packages aren't offered; deprecated ones say so. |
| WinGet | `winget search --query <q> --count 50` | Every source winget has, the Microsoft Store's (`msstore`) too, though a Store package can't be added (below). A text table, read as `winget list`'s is. No description: the row says what matched (`Tag: ripgrep`). |
| mise | `mise registry --json`, read once and searched here | Every tool mise knows by a short name, with its description and backends. A mise without `--json` is read through its plain table (names and backends only). No mise: the results say it isn't installed. |

Each result shows its name and id, the newest version its index knows, the source, and whether the repo lists it already
(and in which file) or it's installed here (`brew list`, `winget list`, `mise ls --installed`). A query matches when every
word appears in the name, another name (aliases, old names, a cask's own name, a mise tool's backends) or the description,
and the best come first: the name itself, then another name, then names starting with it, then containing it, then
descriptions. Homebrew's formulae and casks are ranked together, so `firefox` finds the cask before the formulae that only
mention Firefox.

**What it writes.** Picking a result shows the line and the file before anything is written:

- a formula or cask: `brew "ripgrep"` or `cask "firefox"` at the end of the Brewfile;
- a WinGet package: a `WinGetPackage` resource in `configuration.dsc.yaml`, from the `winget` source, indented
  as the others are;
- a mise tool: `ripgrep = "latest"` (or the version typed) under `[tools]` in mise's config, in its source as chezmoi names
  it, with the `mise install` scripts and mise itself in the package file, as a mise toolchain has. A config on this machine
  that isn't in the repo is refused, since chezmoi would replace it.
- a note or a setup stage, when one is typed: a `kind: package` item in `hermitcrab.yaml` with its `backend:`.

**Setup stage** is an optional whole number, for a Homebrew or WinGet package; mise's tools have none. **Set up this
machine** and `hermitcrab setup` install lower stages first, each finished before the next, and everything without a stage
after them. Type a number, or press `/` in the box to pick from a list that also shows what your repo has in each stage:

| Stage | Suggested for |
| --- | --- |
| 10 | Install essential tools |
| 20 | Set up passwords and sign-ins |
| 30 | Install cloud sync |
| 40 | Install apps that need synced files |
| 50 | Install developer tools |
| 60 | Install remaining apps |
| 70 | Sign in to other apps |
| Final | Everything else: no stage |

Only the order matters to setup, so any number works for anything.

A staged cask is written with `os: macos`, since casks don't install on Linux and setup would stop there.

In a repo with profiles, the For row lists every machine (the shared file), then this machine's profile's file
(`Brewfile.work`, `configuration.work.dsc.yaml`), marked as this one and chosen, then each of the repo's other profiles'. A
profile's file is created with its `.chezmoiignore` pattern when the repo has none, and is offered only when the repo has the
shared file, which the install script runs first. Another profile's file installs nothing here: its package shows as "can't
check here", and the confirmation says so. mise's config has no profile files. A repo with no
Brewfile or WinGet configuration yet gets one, with its `.chezmoiignore` line and the
`run_onchange_before_install-packages` script, so packages install before the rest of an apply.

Every file is worked out and read back before any is written, as the other adds are. Refused, with nothing written:

- a package any of the repo's files lists already, by its name or another of its names (a tap's `homebrew/core/git` is
  `git`), saying which file;
- a cask whose name a listed formula has (or the other way round): HermitCrab keeps one item per name in a Brewfile;
- a name that isn't written like one of its package manager's (a quote, a space, a line break), since a Brewfile is Ruby
  and the WinGet configuration YAML;
- a stage when the package file can't be split into stages, such as a Brewfile with an `if`, or when `hermitcrab.yaml`
  already has an item for the package with another stage or none: set it there;
- a mise version with anything but letters, digits and `. _ : + @ / -`;
- a WinGet package known to fail inside `winget configure`, where one failing unit stops the whole configure on every
  machine: `jdx.mise` (add a tool from mise's results, and mise's own script installs it with a plain `winget install`),
  Python's install manager (an MSIX package: add Python as a toolchain instead), and anything from the Microsoft Store,
  whose apps are mostly MSIX and install only while someone is signed in at the desktop, or from any source but
  `winget`'s, which the configuration installs from. Each says so as soon as it's picked.

A result is one package for one package manager. Adding the same app for several OSes at once (the cask `firefox` with
WinGet's `Mozilla.Firefox`) isn't built yet.
