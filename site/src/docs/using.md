---
title: "Using HermitCrab"
navTitle: "Using HermitCrab"
order: 1
description: "Start with Blank or Sample, add Node via fnm, review your YAML and reopen the saved profile."
---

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

## Explore a saved profile

Spec opens read-only. Choose **Profiles** (`p`), **Groups** (`g`) or **Files** (`f`).
Use ← and → to preview a profile, `o` to change the target OS and Tab to see where each
choice came from. Press `e` in Profiles or Groups to begin a draft.

In a draft, Space toggles group membership. Enter opens a group or edits an entry.
Press `a` to add an entry. Back at the group list, `u` undoes a change and `v` opens
review. Resolve errors before saving. A change to a group affects every profile that includes it.

## The command line

```text
hermitcrab preview --source DIR --profile NAME
hermitcrab generate NAME --source DIR
hermitcrab assign NAME --source DIR
hermitcrab status [--source DIR] [--json [--verbose]]
hermitcrab setup [--profile NAME] [--source DIR] [--yes] [--overwrite-local-changes]
hermitcrab fix (ID... | --all) [--source DIR] [--dry-run]
```

Use `preview` to inspect a [profile](/docs/spec-repo/). The `generate` and `assign` commands above
show reviews. See [setup](/docs/setup/) for saving the results and applying the local assignment.
Use `fix --all --dry-run` to inspect the selection without running checks.

Only check a source you trust. Status can run custom commands. Its verbose report may contain
sensitive command output, check scripts and dotfile diffs. Review it before sharing.
`hermitcrab prompt --verbose` prints instructions for auditing the report without running checks.
