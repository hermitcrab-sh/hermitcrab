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
