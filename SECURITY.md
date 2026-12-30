# Security

## Reporting a vulnerability

Please report a vulnerability privately, through GitHub's
[private vulnerability reporting](https://github.com/hermitcrab-sh/hermitcrab/security/advisories/new) for this
repository, rather than in a public issue. Include what you found, how to reproduce it, and the version
(`hermitcrab --version`) or commit.

You should hear back within a week. Fixes go into the next release, and the advisory is published once it's out.

Only the latest release is supported.

## Trust the source before running checks

**Treat a profile source as executable code.** Review `hermitcrab.yaml`, imported groups, dotfiles,
templates, scripts and `hermitcrab.lock.json` before running checks or setup. A clone or a shared
group can contain commands written by someone else. Previewing a profile with `hermitcrab preview`
does not run its checks.

- **Status can run code without a prompt.** Settings can run check scripts, and installed packages
  can run `setup-check`. Review any `setup-launch` command before allowing setup to open an app.
  Commands can read files, including private data, and contact external services.
- **Review the settings lock as code.** [Profile lock review](docs/profile-settings.md) shows missing
  definitions and custom scripts. Inspect existing pins too. A review hash identifies the reviewed
  inputs and changes. It does not authenticate the author. Custom scripts under `.hermitcrab/settings/`
  remain separate from library pins.
- **Review generated outputs.** Inspect the [generation diff](docs/profile-generation.md), including
  scripts and native package files under `.hermitcrab/generated/<profile>/<os>/`. Brewfiles, WinGet
  configurations and mise configs can install software. A generated file manifest helps detect edits.
  It cannot establish trust in the source that supplied it.

`hermitcrab setup --source DIR` uses the [profile assigned locally](docs/profile-provisioning.md).
Review the assignment and its local exceptions before applying. Setup and fixes can overwrite dotfiles
and run scripts through chezmoi as your account. Running chezmoi directly uses shared outputs without
machine-specific exceptions. Review the plan before using `--yes` or `--overwrite-local-changes`.
Folder moves require separate approval even with `--yes`. Administrator settings need individual approval.

## Separate commands

- Use `hermitcrab 1password` explicitly to check access or sign in. Sign in directly in 1Password.
  HermitCrab discards the output of its `op vault list` access check. Templates can still ask
  chezmoi to resolve secrets.
- Use `hermitcrab debloat` separately to review [Windows app removal](site/src/docs/setup.md#optional-windows-app-cleanup).
  Removing Appx packages can delete local data for the current account. Removing desktop Microsoft 365
  or OneNote requires administrator privileges and affects **all accounts and all installed languages**.
  Sync notebooks and close Office apps first. HermitCrab downloads the Office Deployment Tool from
  Microsoft's Office CDN and checks its Microsoft Authenticode signature before running it.

## Library updates

The library includes executable settings and recipe commands. Only `--version`, `info`, `prompt`,
`1password` and `exclude` start the [library updater](docs/how-it-works.md#library-updates).
Editor startup and assigned-source operations skip it. Update notices go to standard error.

A signed download from this repository's `library` release must meet all three conditions.

- The signature must match a public key built into HermitCrab. The maintainer keeps the private
  key off GitHub and the website and never gives it to CI.
- The library must be newer than both the built-in version and the verified cached copy.
- The download must use HTTPS, including redirects, and be at most 4 MB.

HermitCrab verifies the cached copy each time it loads it. A refused download leaves the
previous verified copy intact.

The copy is kept in HermitCrab's cache folder, which any program running as you can change. Such a program can't make
HermitCrab use a library that isn't signed. If the copy is lost (that program deletes it, the cache is cleared, or
`hermitcrab reset` deletes it), the machine is like a fresh install: it accepts any signed library newer than the one it
was built with, an older published one included. That can restore older Windows catalog data or leave newer entries
unavailable. Published versions of settings and recipes stay unchanged. Generation uses the definitions
in the source's settings lock. Review any proposed changes with `hermitcrab profile-lock --update`
before accepting them. The library signature covers the downloaded library only. It does not cover a
source repository, its lock file or its generated scripts.

Signed Windows catalogs can change what appears in the picker. Administrator choices reference actions built into
HermitCrab. The application fixes the registry location, value and account scope and asks for individual approval.
Updating the catalog does not select apps for removal.

The download sends a GET request with HermitCrab's version in the User-Agent. It sends no profile
contents or machine details. With library updates disabled, HermitCrab uses its built-in catalog.
Existing settings pins remain in the source.

If a signing key leaks, installed binaries still trust it. The maintainer would publish an advisory
here. Follow the advisory and update to a release that no longer trusts the compromised key.

## Secrets

HermitCrab redacts some token-shaped strings (including GitHub, GitLab, Slack and AWS keys) in
collected tool output. Terminal output, reviews, rendered diffs, logs and verbose status reports
can still expose credentials. Inspect them before sharing. Keep credentials out of clone URLs,
YAML, scripts and generated files. [Exported groups](docs/profile-sharing.md) can include private
dotfiles and scripts. Their base64 encoding provides no confidentiality.
