---
title: "Setting up a clean machine"
navTitle: "Setting up a machine"
order: 6
description: "How HermitCrab prepares toolchains, runs numbered stages and applies your repo."
---

Start with a [saved profile](/docs/using/) in a local folder. To clone a trusted source,
use [Clone a profile repo](/docs/using/#choose-a-folder-or-clone) on the fresh launch screen. Setup uses a local assignment.
Only proceed after you have read the source, including scripts and package checks.

## Review and assign

Use the source folder in place of `DIR` and a profile it contains in place of `personal`.

1. Run `hermitcrab preview --source DIR --profile personal` to inspect the selection.
   For library settings, review `hermitcrab profile-lock --source DIR` and accept the reviewed
   hash before generation. Make sure referenced fonts, dotfiles and custom scripts are present.
2. Run `hermitcrab generate personal --source DIR`. Review the generated files for this OS,
   then repeat with `--write` to save them. Generation doesn't run installers.
3. Run `hermitcrab assign personal --source DIR`. Review the local selection, then repeat with
   `--save HASH` using the hash shown. Assignment saves the selection in local chezmoi data.
4. Run `hermitcrab setup --source DIR` and review the changes before applying.
   Setup uses the assigned profile. Regenerate stale outputs after changes to the source.

## The order

HermitCrab stages the selected assets and scripts in a temporary source. It prepares
toolchains and their prerequisites before [numbered package stages](/docs/adding-packages/#install-stages).
A required package check can pause setup for you to sign in. The remaining items follow,
then HermitCrab checks the result. Resolve any problems before repeating setup.

Manual steps and Dropbox moves remain yours to do. Folder moves need separate approval
even with `--yes`. Administrator changes require individual review on the target machine.

## Optional Windows app cleanup

On a Windows desktop, use `hermitcrab debloat` to review apps by category.
The command accepts an optional `--source DIR` and asks before each removal.
**Removing an app can delete its local data.**

HC uses the [Win11Debloat catalog by Raphire](https://github.com/Raphire/Win11Debloat) and Windows PowerShell's
Appx commands. It checks for exact package names and removes only the selected package family for the current
account. Other accounts and apps provisioned for new users stay unchanged. HC skips packages Windows marks
as non-removable. Some upstream names are partial and won't match. Edge and OneDrive are excluded.
Higher-risk entries such as Microsoft Store and Terminal require manual confirmation.

### Microsoft 365, OneNote and Copilot

- **Copilot (standalone)** removes only [Microsoft.Copilot](https://learn.microsoft.com/en-us/windows/client-management/manage-windows-copilot)
  for the current account. Microsoft 365 Copilot (the hub) and OneNote for Windows 10 are separate Appx choices.
- **Microsoft 365 suite** removes the entire Click-to-Run suite, including Word, Excel, Outlook and bundled
  OneNote where installed. HC matches the consumer/OEM product `O365HomePremRetail`, `O365BusinessRetail`,
  `O365ProPlusRetail` and the Business and ProPlus `EEANoTeamsRetail` variants.
- **OneNote desktop** targets [standalone OneNote](https://learn.microsoft.com/en-us/microsoft-365-apps/deploy/deployment-guide-onenote)
  (`OneNoteFreeRetail`). If OneNote is bundled only, removing the suite covers it.

**Both desktop choices affect all accounts and all installed languages, including English.** One choice covers
the language entries in Installed Apps. Sync notebooks and close Office apps first. HC never forces them closed.
Run HC as administrator for desktop removal. It does not request elevation. Discovery reads Click-to-Run product
IDs locally. Only at removal does HC download the Office Deployment Tool from Microsoft's Office CDN, verify its
Microsoft signature, recheck the IDs and [remove just those products](https://learn.microsoft.com/en-us/microsoft-365-apps/deploy/office-deployment-tool-configuration-options#remove-element).
Visio, Project, perpetual Office and unknown products are excluded. If the IDs change, refresh and preview again.
If inventory is unavailable, HC skips desktop products and can still clean up Appx apps.

## Using 1Password

Run `hermitcrab 1password` to check access or sign in, even without a source.
If your templates or scripts depend on 1Password, check access before setup.

HermitCrab checks the current CLI account first with `op vault list` and discards the output. If that succeeds,
HermitCrab skips its sign-in questions. When `op account list` says the CLI has no account at all (a new Mac, before
the desktop app's CLI integration is on), the vault check is skipped: `op` would stop to ask whether to add one, and
HermitCrab's check can't answer it. 1Password itself may ask for system authentication during the check.
If access isn't available, follow the prompts.

1. Review the installation plan for any missing tools. HermitCrab asks before installing the app and CLI through
   Homebrew or WinGet. It checks the standard app locations and looks for version 2 of `op` on PATH.
   On Windows it also recognizes the 1Password MSIX package registered for your user account.
2. Open 1Password when prompted, sign in or unlock it, and enable **Integrate with 1Password CLI** in
   **Settings > Developer**. Follow [1Password's setup instructions](https://developer.1password.com/docs/cli/get-started/)
   for system authentication and choosing an account.
3. Confirm the retry and approve the request in 1Password if prompted.

You can retry or stop. The check doesn't verify access to individual secrets. [chezmoi](https://www.chezmoi.io/user-guide/password-managers/1password/) resolves
the secrets in your templates and may ask for approval again. Only use a trusted repo. Rendered diffs can contain secrets.
