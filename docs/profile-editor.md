# Editing profiles in Spec

Open `hermitcrab --source DIR` in a terminal. For a new configuration use an empty directory
(a `.git` entry is fine). Choose **b** for an empty personal profile or **s** for an editable sample.
The sample's schema hint refers to a local copy of `docs/examples/composable-profiles/hermitcrab.schema.json`.
The editor doesn't copy the schema or migrate existing files.

An existing composition opens read-only. Select **p** Profiles, **g** Groups or **f** Files.
Use ←/→ to preview another profile, **o** to cycle target OS and Tab to read item origins,
overrides and diagnostics. A narrow terminal shows one profile's checklist. Browsing doesn't
assign a profile, run checks or start setup. Press **e** in Profiles or Groups to start a draft.

| In a draft | Keys |
| --- | --- |
| Profiles or Groups | **n** create, **r** rename, **d** confirm removal of the selected profile or group |
| Profiles | ↑/↓ choose group, Space toggle membership, **x** view profile exceptions |
| Group | Enter open entries, **a** add, Enter edit, **d** delete |
| Exceptions | Enter override an inherited value, **a** add, **d** remove an override, **x** exclude or restore |
| Form | ↑/↓ choose, Enter accept, Esc return without submitting |
| Matrix or group list | **u** undo a change, **v** review, Esc discard the draft |

Renaming or removing a group updates all includes. A profile override replaces a whole runtime.
Enter comma-separated versions and choose a default from that list for fnm or mise. Official
installers have no default picker. In Settings, search the local library, enter a typed value or
choose custom check and apply paths under `.hermitcrab/settings/`. To use the Windows preset,
add a Windows setting, choose **Windows recommendations**, toggle individual choices with Space
and press Enter. Only those choices enter the draft. Rows marked **[set]** already have a choice
in this group or override. Administrator actions still require individual approval during setup.
Keep a manual task's ID when rewording it. In Apps or CLI, enter a name or ID, or type
`/query` to search the local recipe catalog. The search never contacts a registry.

## Files

Press **f**, choose a file and press Enter. ↑/↓ selects a line. **E** opens that line for
editing. A YAML edit starts or updates the draft. In a draft, **i** inserts a line above
the selection, **d** deletes it and **e** replaces it. Each change must leave valid YAML.
Expand anchors and tags in a text editor before editing. Return to Profiles with **p**.

Files also lists recognized UTF-8 text assets referenced by the saved configuration,
including standard chezmoi dotfile names and custom settings scripts. Finish YAML changes
before editing an asset. Review the line change and press **s** to save only the asset or
Esc to cancel. The editor rejects links and checks the file and YAML again before writing.
Fonts and binary formats stay out of the editor.

Generated files belong to the selected profile and OS. **E** on a generated line navigates to
a contributing declaration. Choose a source when there are several candidates. If connected,
**P** also previews planned outputs. Editing generated text directly is disabled.

## Review and save

Review shows affected profiles, effective changes by OS, conflicts and the before/after YAML.
Esc returns to the draft. Resolve errors before saving. **s** saves only the YAML, leaving any
generated files potentially stale. Where generation is connected, **V** opens the combined review
and **G** explicitly saves the YAML and reviewed outputs, including any listed removals.
Reopen if the file changed elsewhere.
Saving never applies, installs, runs scripts, moves folders or approves administrator actions.

For local exceptions, explicit checks and setup, see [Assign and set up a machine](profile-provisioning.md).
