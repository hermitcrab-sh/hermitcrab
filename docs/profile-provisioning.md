# Assign and set up a machine

Open `hermitcrab --source DIR` in a terminal. For a flat file, **Spec → K** reviews
any required settings pins. You can check and set up a flat source directly without
creating a group, generating shared files or assigning a machine.

Status checks saved flat files and the assigned profile when you open HermitCrab.
On macOS this includes direct reads of built-in preferences, even before you save
setting instructions. A saved definition must match the built-in one exactly.
These reads never change preferences or save pins. While pins are missing,
results stay in memory. Assigned profiles still need current generated files.
Turn off **Settings → General → Check on launch** to start with the last matching
fleet results instead. Editing, saving and browsing other profiles do not start checks.

Use **r** to check the selected item or **R** to check all matching items. Built-in
checks run directly. Settings commands, package setup checks and dotfile checks
that can evaluate templates wait for your approval. Unchecked items have no result.
If a flat file has any missing settings pins, **r** on a setting or **R** opens
a review of all missing setting instructions, even when you selected just one.
Press **i** to inspect definitions, scripts and the proposed changes to
`hermitcrab.lock.json` and, if needed, `.chezmoiignore`. Saving runs no commands
and leaves system preferences alone. **Spec → K** stops after saving.

If you started with **r** or **R** in Status, pressing **y** in the save prompt
opens a separate review of the selected checks.
Review the commands before pressing **y** again. A dotfile check can evaluate
templates for other files too. Only approve code you trust. Enter or Esc declines
either prompt. Declining the check keeps saved instructions and any built-in
results. Neither review starts setup.
A failed check appears under **Can't check here** with its reason. Only a complete
check with one result per runtime item updates the fleet snapshot. Partial results
stay in memory and update the time in Status.

Use **f** to review a fix for an eligible missing or drifted item. **S** opens
**Set up this machine** for the active configuration, including toolchains, fonts,
folders and staged items. Review commands and scripts before confirming. Applying
changes requires separate approval. In the terminal pane, **Ctrl+]** offers to stop
the command. Press Enter or Esc after it exits to return to Status. With
`HERMITCRAB_NO_PANE=1` or if the pane cannot start, setup and fixes use the plain
terminal and reopen HermitCrab afterward.

For a named profile, follow the [editor guide](profile-editor.md) to review and save YAML
and generated files together with **V** and **G**. Open **Spec → P** to manage profiles.

## Package recipes

Use a build that supports recipes on profile packages. Older builds may reject the field.
In Status, press **a** to add a package, press **/** to search and choose a result.
For an existing package, select it and press **c** to edit it. Tab to the recipe, press **i** to inspect
the commands and Esc to return. Space toggles the recipe. Enter saves the package.
Adding a pair with the recipe enabled pins both packages if the recipe covers both.

The [Tailscale example](examples/tailscale-profile.yaml) puts `recipe: tailscale@1` beside
`id: cask:tailscale-app` under `apps`. Use the same section in a flat file, profile or group.
For Windows use `id: winget:Tailscale.Tailscale`.

Saving the pin runs no commands. In Status, press **r** to review the package setup check,
then **y** to approve or Esc to decline. **S** reviews setup separately.

Signed library updates from GitHub leave the pin in place. When a newer recipe is available,
select the package in Status and press Enter then **v** to compare commands.

- If the selected profile declares the package once, **n** (the default) keeps the pin and
  **y** updates only that declaration. Every profile using that entry shares the change.
  A paired package keeps its own pin.
- If several groups in the selected profile declare the same package, the review is read-only.
  It lists the groups and compares commands. To avoid conflicts, consolidate the
  declarations or update their pins together in `hermitcrab.yaml`.

## Review a selection

Open **Spec → P** and use ←/→ on the advanced Profiles page to browse profiles.
Press **a** there to review the selected profile on this machine’s OS. The full path
is **Spec → P → a**. In ordinary Status, **a** adds an item.
Scroll through group counts, additions,
changed values, items that would stop being checked and commands. Use **x** to edit
comma-separated exclusion keys and **o** to edit a YAML override mapping. Enter updates
the review. **r** reloads the saved selection and discards pending exceptions.

- **s** then **y** saves the selection and its exceptions locally. No installation runs.
- **c** then **y** checks the active profile and records results in the machine’s fleet file.
- **a** then **y** opens setup in the same terminal pane with separate approval.
- Any other key cancels a confirmation. Esc returns from the panel. **L** opens the log.

## CLI example

For a profile with a manual login step and a wish to automate it, review the shared
outputs first. Use the real keys from your preview.

```sh
hermitcrab preview --source DIR --profile office
hermitcrab generate office --source DIR
hermitcrab generate office --source DIR --write
hermitcrab assign office --source DIR --exclude wishes.login --overrides '{manual: {login: Use the work account}}'
```

Repeat the same assignment command with `--save HASH` using the hash from the review.
Use `assign --source DIR` to inspect the active assignment. Each supplied list or mapping
replaces that part of the current exceptions. `--clear` resets both. Switching profiles
starts with no local exceptions. A removed choice stops being managed and stays installed.
Shared files never receive local exceptions.

Assignment supports one ordinary `~/.config/chezmoi/chezmoi.toml` file with simple
single-line fields. It preserves unrelated fields and stores the profile and a
source-specific assignment in `[data]`. The active assignment replaces the previous one.
A legacy `profile` value alone does not activate a composition. Changing it outside
HermitCrab deactivates the previous assignment. Review `assign NAME` again to replace
that assignment without inheriting its exceptions. An alternate config
format, ambiguous TOML, a link or an `XDG_CONFIG_HOME` pointing anywhere other than
the default `~/.config` blocks assignment. HermitCrab leaves the config untouched.
On Unix, saving writes the file with owner-only read and write permissions.

## Check and apply

Only check sources you trust. `hermitcrab status --source DIR` can run custom checks.
Use `--json --verbose` for details that may contain sensitive data. A read-only
`hermitcrab fix --all --dry-run --source DIR` lists the effective selection without
running checks. Use [tasks](profile-checklists.md) to record manual work.

Run `hermitcrab setup --source DIR` or `hermitcrab fix --all --source DIR` to review and
apply. HermitCrab stages the selected assets and scripts in a temporary source, checks
toolchains before numbered stages and checks again after applying. Repeat setup after
resolving a failure. Administrator changes require an interactive `fix ID --source DIR`
on their own. Folder moves need separate approval even with `--yes`. Manual tasks and
Dropbox moves stay manual. Direct chezmoi runs use the shared outputs without local exceptions.

If inputs, the assignment or fleet state change during review, refresh and review again.
Regenerate stale [native files](profile-generation.md) after reviewing their diff.
A local exception can resolve a shared conflict for this machine alone. In that case
setup builds its inputs from the resolved selection and ignores stale shared payloads.
