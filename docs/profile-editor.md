# Editing profiles in Spec

Run `hermitcrab` in a terminal. On a fresh launch, choose **Blank** (`b`) or **Sample** (`s`).
If an existing source has an unsupported top-level `items` list, leave it intact.
On the Welcome screen, press Enter on **Use a folder**, type a [fresh path](#choose-a-folder-or-clone) and press Enter.

## Set up Node with fnm

A group holds choices you can share. A profile selects groups to use together.
Both paths below put Node in the **development** group.

- **Blank** starts with an empty **personal** profile. Open **Groups** (`g`), press `n`,
  type `development` and press Enter. Return to **Profiles** (`p`), press Space to include
  the group, then Enter to open it. Press `a`, ↓ twice and Enter for **Toolchains**.
  In **Runtime**, press Enter for **node**. In **Installer**, press ↓ and Enter for **fnm**.
  Type `22,24` and press Enter. In **Default version**, press ↓ twice and Enter for **24**.
- **Sample** already includes **development** in **personal** and **office**. Open
  **Groups** (`g`), press ↓ and Enter for **development**, then Enter on **node**.
  In **Runtime**, press Enter to keep **node**. Press Enter at each of the next three
  prompts to keep **fnm**, versions **22, 24** and default **24**.

Press Esc once to leave the entries, then `v` to review the profiles and YAML.
Check that **personal** includes **development** and both versions appear. Press `s`
to save only `hermitcrab.yaml`. This leaves the machine unassigned and installs nothing.

```yaml
groups:
  development:
    toolchains:
      node: { via: fnm, versions: ["22", "24"], default: "24" }
profiles:
  personal:
    includes: [development]
```

This is the minimal Blank result. Sample keeps its other groups and profiles too.
Quit and run `hermitcrab` again to reopen the saved folder. If you started with an
explicit `--source DIR`, repeat that flag. In Spec, check that Node still shows 22 and 24
via fnm with default 24. To edit again, press `e`.

Sample's schema hint points to [hermitcrab.schema.json](examples/composable-profiles/hermitcrab.schema.json).
The editor does not copy that optional file. For offline YAML help see the
[example folder](examples/composable-profiles/).

## Choose a folder or clone

On the fresh **Blank** / **Sample** screen, press `w`. Esc cancels.

- **Folder**. Press Enter, type an absolute path or `~/path` and press Enter.
  A missing folder, an empty folder or one containing only `.git` works for Blank or Sample.
  Save the YAML so HermitCrab remembers the folder.
- **Clone a profile repo**. Press ↓ to select it and Enter to open it. Enter an HTTPS
  or `ssh://` URL, press Enter, check the destination and press `y` for **Clone here**.
  Cloning requires Git and a missing or completely empty destination. Even `.git` counts as occupied.

Clone is available on that fresh screen even with `--source DIR`. Opening an existing profile
or an occupied source directly skips the clone choice.

## Browse and edit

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
installers have no default picker. In a group’s **Settings** form, search the local library, enter a typed value or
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
