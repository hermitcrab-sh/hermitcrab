# Homebrew fixtures

Captured on 2026-10-25 on macOS with Homebrew 7.0.10, running
`HOMEBREW_NO_AUTO_UPDATE=1 brew bundle check --verbose --no-upgrade --file=<Brewfile>`.

- `Brewfile`: asciiquarium and the claude-code cask are installed; cowsay and hermitcrab-no-such-cask aren't.
- `check-missing.stderr.txt`: exit code 1. **Everything goes to stderr**, and the captured machine's own
  "circular dependency" warning comes first, so a parser must read only the `→` lines.
- `check-ok.stdout.txt`: a Brewfile listing only asciiquarium. Exit code 0, with the verdict on stdout.
- `check-invalid.stderr.txt`: a Brewfile with a Ruby syntax error (scratch path replaced with `/repo`).
  Exit code 1 with **no** `→` lines, so nothing was checked.

What the capture showed:

- `--no-upgrade` reports only missing packages. Without it, the outdated claude-code cask got the same
  "needs to be installed or updated" line as the missing ones, so outdated and missing can't be told apart.
- An exit code of 1 means "something is missing" only when there are `→` lines. Otherwise brew itself failed.

## Versions

Captured on 2026-11-09 on macOS with Homebrew 7.0.12, running
`HOMEBREW_NO_AUTO_UPDATE=1 brew info --json=v2 --installed` (1.2 seconds for 186 formulae and 11 casks).

- `info-installed.json`: the full output cut down to 5 of the formulae and 3 of the casks, each entry whole:
  asciiquarium (installed with a revision, `1.1_7`), aws-c-auth (an outdated dependency no Brewfile lists),
  depot (a tap formula, `depot/tap/depot`, outdated), gh (up to date), glib (three kegs installed, the newest
  linked, and an old name `glib-utils`), the claude-code cask (outdated), the antigravity-cli cask
  (`auto_updates`: Homebrew's record is behind and it isn't counted outdated) and the rigsmith/tap/clauderig-ui
  cask (a tap cask, outdated).

What the capture showed:

- Each entry's `outdated` agrees with `brew outdated --json=v2` run beside it: 96 formulae and 7 casks, the
  same set (`brew outdated` names tap formulae in full and casks short; `brew info` gives both names).
- A formula's installed version includes its revision (`1.1_7`) and `versions.stable` doesn't (`1.1`, with
  `revision: 7`); `brew outdated` writes the newest as `stable_revision` (aws-c-auth's `1.0.3_1`).
- `brew update` touches `$(brew --repository)/.git/FETCH_HEAD` and rewrites the API files under
  `$(brew --cache)/api/` (here `api/internal/packages.arm64_golden_gate.jws.json`); both had the same time.
