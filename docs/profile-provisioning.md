# Assign and set up a machine

Run `hermitcrab` and choose **Blank** or **Sample** on a fresh launch. Follow the
[editor guide](profile-editor.md) to review and save your groups and profiles.
Run `hermitcrab` again to reopen the saved folder. If you launched with `--source DIR`,
repeat that flag. Before assignment, review and
[generate native files](profile-generation.md) for the selected profile and OS.
Saving YAML alone leaves assignment and installation for later.

## Review a selection

Use ←/→ in Spec to browse profiles. Status shows the active machine separately from the
preview, even when you preview another OS. In Status press **a** to review
the selected profile on this machine’s OS. Scroll through group counts, additions,
changed values, items that would stop being checked and commands. Use **x** to edit
comma-separated exclusion keys and **o** to edit a YAML override mapping. Enter updates
the review. **r** reloads the saved selection and discards pending exceptions.

- **s** then **y** saves the selection and its exceptions locally. No installation runs.
- **c** then **y** checks the active profile and records results in the machine’s fleet file.
- **a** then **y** opens setup for a separate terminal review and approval.
- Any other key cancels a confirmation. Esc returns from the panel.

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
A `profile` value alone cannot activate an assignment. Changing it outside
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
