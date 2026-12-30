# Editing your configuration

With no saved source and an empty default directory, choose **Start empty** on Welcome.
You can also open a directory with `hermitcrab --source DIR`. That path takes precedence
over **Spec repo** in Settings, which takes precedence over chezmoi's source directory.
A missing or empty destination stays untouched until you save. Existing `items:` files
continue to use the original workflow.

## Status and Spec

Use **a** to add an item, **c** to edit the selection and Delete to review removal.
In the package form **/** opens package search. In the setting form **/** searches the
settings library. Saving rereads the source and returns to Status. **v** switches between
the list and board where space permits. **]** cycles through Spec, Log and Settings.
In Spec, **r** rereads the file and **K** reviews settings pins and the ignore rule.
Accepting pins saves those files separately, without running a setting's scripts.

A bare app list such as `- vscode` works on its own. For more kinds of items, use
sections at the top level.

```yaml
apps: [vscode]
cli: [git]
settings:
  macos: {show-hidden-files: true}
toolchains:
  node: {via: fnm, versions: ["22", "24"], default: "24"}
```

To give a list a name, open **Spec → P**, enter a profile name and leave the group
name blank. Review the original and proposed YAML. **Esc** cancels and **s** saves.
Enter a group name too if you want a reusable group. This also works before the first
save. Ordinary item edits keep the current format.

Profiles can contain these same sections directly. Neither groups nor includes are required.

```yaml
profiles:
  personal: {apps: [vscode]}
  work: {cli: [git]}
```

Use **P** in Status to switch previews. This leaves the machine's assignment alone.
Adding to a profile without includes saves directly in that profile. With included groups,
choose a destination before adding. Check the names of other profiles using the group
before changing or removing shared entries. Their exclusions and overrides still apply.

## Profiles and groups

With a named profile, open **Spec → P** for the advanced editor. Esc from its Profiles
page returns to Spec. Select **p** Profiles, **g** Groups or **f** Files.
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
