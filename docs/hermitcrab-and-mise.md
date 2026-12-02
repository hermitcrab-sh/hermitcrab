# HermitCrab and mise

[mise](https://mise.jdx.dev) and HermitCrab overlap, but they work at different layers. mise manages the
tools on a machine: versions of Node, Python, .NET, Rust and many command-line tools, plus environment
variables and project tasks, from a global config and per-project ones. HermitCrab looks at the whole
machine: apps, dotfiles, OS settings and the manual steps no script can do, with a note on why each one
is there.

mise answers "are my tools at the right versions?" HermitCrab answers "does this whole machine match how
I want it set up?"

| | mise | HermitCrab |
| --- | --- | --- |
| Dev tools and command-line tools | ✓ | Through its backends |
| Desktop apps (Homebrew casks, WinGet apps) | ✗ | ✓ |
| Dotfiles | ✗ | ✓ (through chezmoi) |
| OS settings (`defaults`, the registry) | ✗ | ✓ |
| Manual steps and wishes, with notes on why | ✗ | ✓ |
| One status screen for the whole machine | ✗ | ✓ |
| Remote machines over SSH, several machines at once | ✗ | Planned |

## How they fit together

HermitCrab orchestrates; it doesn't rebuild what a tool already does. So mise is a backend beside Homebrew and
WinGet, not something HermitCrab copies. It works the way the Brewfile does:

- **List:** mise's global config, `~/.config/mise/config.toml`, is a dotfile in your chezmoi repo
  (`dot_config/mise/config.toml`, or a `.tmpl`). HermitCrab reads it the way chezmoi would write it here
  (`chezmoi cat`), and every tool under `[tools]` is a package item with backend `mise`, with your note on it from
  `hermitcrab.yaml`. A tool's `os = [...]` limits it to those OSes.
- **Check:** `mise ls --global --json` says, for each tool the config on disk asks for, the version and whether
  it's installed. A tool is **ok** when every version the repo's config asks for is installed, **missing** when one
  isn't (or this machine's config doesn't list it yet), and **drifted** when this machine's config asks for another
  version than the repo's. A missing or hung `mise` is **check failed**.
- **Versions:** an installed tool shows its version and the newest `mise outdated --json` offers within what the
  config asks for (`node = "22"` stops at 22.x), with **↑** when there's an update. That's information, not a state.
- **Fix:** a `run_onchange_after_` script runs `mise install` whenever the config changes. A fix writes the repo's
  config to `~/.config/mise/config.toml` (so mise reads the right tools) and re-runs that script, through
  `chezmoi apply` as always.
- **Profiles:** the config is a chezmoi template, so a tool for one kind of machine goes inside
  `{{ if eq .profile "work" }}…{{ end }}`. There's no `config.<profile>.toml`: mise would only read one with
  `MISE_ENV` set, a second place to keep the profile. A tool another profile's machines get isn't listed here at
  all, where a `Brewfile.<profile>` package shows as "can't check here".
- **Starting a repo from this machine:** when mise is installed and has a config, the draft names it among the
  dotfiles to `chezmoi add` (it can hold secrets in `[env]`, so it's never copied unasked) and writes the install
  scripts, which do nothing until the config is in the repo.

What isn't built yet:

- **One list for both platforms:** command-line tools can move from the Brewfile and WinGet list into mise, so
  they're declared once for macOS and Windows. Nothing moves them for you.
- **Choosing who installs a runtime:** mise, fnm for Node, or the official installer, per runtime.
- **mise's other config files:** `conf.d/*.toml`, `config.local.toml` and a project's `mise.toml` aren't read; only
  the global `config.toml` is.

## One owner per runtime

Whichever tool installs a runtime should be the only one that does. Homebrew's `dotnet` formula,
Microsoft's .NET installer and mise's `dotnet` all installed on one Mac will fight over `PATH` and
`DOTNET_ROOT`. The same goes for Node or Python installed by Homebrew and by a version manager. Spotting
two installs of the same runtime is a check HermitCrab can make, and it's planned next. Until then, a tool both
the Brewfile and mise's config list (`node` in each) shows as two items with the same name.
