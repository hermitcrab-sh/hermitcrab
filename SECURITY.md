# Security

## Reporting a vulnerability

Please report a vulnerability privately, through GitHub's
[private vulnerability reporting](https://github.com/hermitcrab-sh/hermitcrab/security/advisories/new) for this
repository, rather than in a public issue. Include what you found, how to reproduce it, and the version
(`hermitcrab --version`) or commit.

You should hear back within a week. Fixes go into the next release, and the advisory is published once it's out.

Only the latest release is supported.

## What a spec repo can do

HermitCrab runs what your spec repo tells it to, so **only point it at a repo you trust as much as code you'd run.**

- A fix is a `chezmoi apply`, and chezmoi runs the repo's scripts (`run_onchange_`, `run_once_`, `run_`) as you.
- A `setting` item's `check` command runs on every check, not only on a fix, and its `apply` script runs on a fix.
- A package's `setup-check` runs without asking whenever the package is installed as configured. Interactive setup
  shows the optional `setup-launch` command and asks before running it.
- Setup can read the files under `sync-first` in the configured `sync-root`, including hidden files. Check the
  selected paths and available disk space before running setup. These reads can trigger cloud downloads.
- Brewfiles, WinGet configurations and mise configs install whatever they list.
- A Windows cleanup profile can remove Appx packages and local data for the account running setup.
  With `mode=automatic-all-accounts`, administrator setup can also remove selected desktop Microsoft 365
  and OneNote products in every language for all accounts. HC downloads the Office Deployment Tool from
  Microsoft's Office CDN and checks its Microsoft Authenticode signature before running it.
  Review the repo's Windows cleanup file before running setup. Automatic mode follows the profile to new
  machines and also runs during unattended setup. Higher-risk apps are always skipped in automatic mode.

HermitCrab shows you chezmoi's plan and the diff for each dotfile, and asks before applying (unless you pass `--yes`),
but a check runs without asking. Reading an unfamiliar spec repo before you open HermitCrab on it is the same care
you'd take before running `chezmoi apply` on it.

On a clean machine, `hermitcrab setup` may install its own prerequisites (Homebrew or the Linux distribution's
package manager, git, chezmoi) through their official installers, after showing you the exact commands and asking.

## Secrets

HermitCrab redacts token-shaped strings (GitHub, GitLab, Slack and AWS keys) from the tool output it collects into
the Log and its messages, and leaves the credentials out of a repo URL in the progress `hermitcrab setup` prints. It
doesn't redact everything: a command run in the terminal pane writes straight to your terminal, a dry run's preview
shows your own files as they are, and the welcome screen shows a repo as you typed it.

When interactive setup detects a 1Password dependency or you request a check, HermitCrab runs
`op vault list` and discards the output.
Sign in directly in 1Password. HermitCrab leaves secret resolution to chezmoi. Rendered diffs can contain secrets.
