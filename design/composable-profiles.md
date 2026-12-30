# Composable profiles

**Design proposal.** The examples describe a proposed format. For the current behavior, see
[how HC works](../docs/how-it-works.md#the-item-kinds).

A developer wants the same editor, Git configuration, fonts and OS preferences at home and at work.
Their office computer also needs a VPN sign-in and a different Documents folder. They should be able
to add one **work** group and see everything that changes before saving.

A **group** is a reusable set of things a machine needs. A **profile** combines groups and records
exceptions. Each **machine** selects one profile in chezmoi, so several machines can share a profile
without sharing their progress. The editor and a text editor both change the same `hermitcrab.yaml`.

## One file to edit

Start fresh with a new `hermitcrab.yaml`. Its top-level keys are `groups` and `profiles`.
Create a blank configuration or start with a sample, then choose groups. There is no migration,
legacy schema or discovery of existing native files to populate this configuration. Never replace
an existing file on first run. If the path is occupied, explain how to choose a fresh location.

```yaml
groups:
  base:
    apps: [vscode, chrome]
    cli: [git]

  development:
    apps: [docker]
    cli: [ripgrep, jq]
    toolchains:
      node: { via: fnm, versions: ["24"] }
      python: { via: mise, versions: ["3.14"] }
    fonts: ["fonts/JetBrains Mono"]
    dotfiles: [.gitconfig]
    settings:
      windows:
        show-file-extensions: true
      macos:
        show-hidden-files: true

  dotnet:
    apps: [rider]
    toolchains:
      dotnet: { via: official, versions: ["10"] }

  privacy:
    settings:
      windows:
        advertising-id: false

  work:
    apps: [teams, slack]
    folders:
      documents: 'C:\Work\Documents'
    manual:
      vpn-login: Sign in to the company VPN
    wishes:
      vpn-automation: Automate VPN setup

profiles:
  personal:
    includes: [base, development, dotnet, privacy]
  office:
    includes: [base, development, dotnet, privacy, work]
    overrides:
      toolchains:
        node: { via: fnm, versions: ["22"] }
  lightweight:
    includes: [base]
    excludes: [apps.chrome]
```

On a Windows office machine, HC selects Node 22, shows extensions, offers the Documents move and
lists the VPN task. On a personal Mac, HC selects Node 24 and shows hidden files in Finder. Both
get the same Git configuration. The lightweight profile gets VS Code and Git. Removing Chrome from
the plan leaves any existing installation alone.

### Side-by-side toolchains

Give each runtime one entry per group. Choose its installer with `via` and list the versions
to install in `versions`. Use a list even for one version. Quote numeric versions so YAML keeps
`"3.10"` distinct from `"3.1"`. Each list must contain at least one version and no duplicates.

```yaml
toolchains:
  node:
    via: fnm
    versions: ["22", "24"]
    default: "24"
  python:
    via: mise
    versions: ["3.13", "3.14"]
    default: "3.14"
  dotnet:
    via: official
    versions: ["9", "10"]
```

With **fnm** and **mise**, `default` names a version in the same list. A single effective
version becomes the default automatically. For several versions, choose one explicitly.
The order of versions never chooses the default.

**Combining groups.** Merge version lists for the same runtime and installer. Count a shared
version once and keep every contributing group and source location. For example, one group
can request Node 22 and another Node 24 with `default: "24"`. Together they install both
and select 24. The implicit default for a single version applies only after combining groups.
Groups may name the same default. If installers disagree, defaults disagree or a required
default is missing, show the groups and their choices so the user can resolve the conflict.

**Profile exceptions.** Use `excludes: [toolchains.node]` to leave all Node versions unmanaged.
To keep just Node 22, use the **office** override above. An entry under `overrides.toolchains`
replaces the entire inherited runtime, including its installer, versions and default.
Apply these exceptions before checking the combined selection. Preview shows the original
requests alongside the replacement.

**Installer rules**

- **fnm** installs the requested Node versions and sets the default once.
- **mise** writes the default first in the runtime's global `[tools]` array, followed by the
  other versions in deterministic order. The example produces `python = ["3.14", "3.13"]`.
  [mise uses the first version for the unversioned command](https://mise.jdx.dev/dev-tools/versions.html#multiple-versions-of-a-tool).
- **Official installers** reject `default`. Official Go accepts one release line such as
  `"1.27"` or one exact version such as `"1.27.1"`. Official Rust accepts one version because
  the macOS and Linux installers each set the rustup default. Windows supports only `stable`
  for official Rust. Use mise for multiple Go or Rust versions.
- For official .NET on Windows, list SDK majors as strings. The sample's `"10"` selects
  `Microsoft.DotNet.SDK.10` in WinGet.

### Editor support

Ship a JSON Schema with the new format. Include descriptions, examples, known settings and allowed
installer choices. Begin sample files with a [YAML language server modeline](https://github.com/redhat-developer/vscode-yaml#using-a-modeline)
pointing at the supplied schema so VS Code with Red Hat's YAML extension can offer completion,
hover help and validation offline. Keep the schema and parser aligned with the same example cases.
HC checks references to user-defined groups, conflicting choices and target-specific dependencies.

## What belongs in a group

| In the editor | What the user chooses | What HC does |
| --- | --- | --- |
| Apps and CLI | A familiar name, or an explicit package manager and ID | Resolve the OS-specific package. For example, `vscode` maps to the Homebrew cask `visual-studio-code` or WinGet's `Microsoft.VisualStudioCode`. Preserve stages and setup instructions. |
| Toolchains | Runtime, installer, versions and optional default | Include the prerequisites and use the existing checks and installation order before numbered stages. |
| Settings | A library choice or a custom check and apply script | Resolve the choice to a pinned definition. Keep the existing drift checks, administrator approval and session restrictions. |
| Dotfiles | A destination and its chezmoi source | Use the normal chezmoi mapping by default, so `.gitconfig` selects `dot_gitconfig`. Preview the rendered diff where possible. |
| Fonts | A file or family directory under `fonts/` | Check the referenced files and install only selected fonts on supported systems. |
| Folders | A Windows known folder and absolute destination | Show the old and new paths before a move. Keep Dropbox relocation manual. |
| Manual tasks | A stable ID and instructions | Show a checklist on each applicable machine. Editing the wording preserves completion. |
| Wishes | A stable ID and the desired outcome | Keep the idea visible until someone automates it. Converting a wish to a setting requires a fresh check. |

Keep notes, OS restrictions and other item-specific options available in an expanded form.
The short names above are proposed aliases. An unknown alias needs a mapping or an explicit native ID.
Keep font binaries, dotfile contents and larger scripts in referenced files. Keep credentials out of
the spec and completion records in each machine's fleet state.

### Settings in practice

The group editor reuses the settings library. On Windows, choosing **Known file extensions → Shown**
writes `show-file-extensions: true` under the selected group's Windows settings. Expand a preset
into selected choices at save time so a future preset change cannot silently add settings.

HC maintains a committed `hermitcrab.lock.json` alongside the YAML. Each OS, setting key and
typed choice maps to a library ID (here `windows-file-extensions-shown`), version and complete
reviewed definition, including checks, apply steps and approval requirements. All profiles share
these pins. Resolution reads the lock before generating any output, even on a fresh machine.
Deleting generated files or updating the local library leaves the selected definitions unchanged.

For a hand-written choice without a pin or a missing lock, preview the proposed definition and
require review before generation. If the definition is unavailable, report the missing choice.
An explicit update shows the old and new definitions and affected profiles. Only acceptance
changes the lock. Commit it with the YAML and keep it out of the home directory via `.chezmoiignore`.

For a custom setting, allow a user to select their own scripts in the same editor. For example,
this entry belongs beside `show-hidden-files` under `settings.macos`.

```yaml
company-dock:
  check: .hermitcrab/settings/check-company-dock.sh
  apply: .hermitcrab/settings/set-company-dock.sh
  note: Keep the support tools in the Dock
```

Preview shows both scripts. Opening a profile or importing a group never executes either one.
Store custom setting scripts under `.hermitcrab/settings/` in the source repo.
[chezmoi ignores this dot-prefixed source directory](https://www.chezmoi.io/reference/special-directories/).
HC leaves `.chezmoiignore` unchanged for these scripts, so a managed `scripts/backup.sh` still
reaches `~/scripts/backup.sh`. HC runs the selected check from the source repo during a status check.
For this example HC generates `.chezmoiscripts/run_onchange_company-dock.sh.tmpl`. It renders
empty unless the effective profile selects this setting on macOS. Otherwise it includes the
reviewed apply script's contents so a change to the script changes the rendered wrapper.
During `chezmoi apply`, chezmoi executes that wrapper and propagates failures.
An administrator-only action still requires its own approval, even when the group was selected in bulk.

## How groups combine

1. Select the profile, target OS and optional machine exceptions. Start with a flat list of groups.
   Report unknown names and missing assets at their source.
2. Filter by OS, then expand aliases. Keep every contributing group and source location. Merge
   identical requests by what they control, such as a package ID, setting slot, destination path
   or task ID. Combine toolchain versions by runtime.
3. Apply profile exclusions and overrides, then machine exceptions last. An exclusion stops managing
   the item even if several groups supply it. Reject an exclusion and an override of the same item
   at the same level. Keep machine exceptions local and visible in the preview.
4. Check installer consistency and defaults per runtime. Block generation on unresolved conflicts.
   Show both sources and offer to save the choice on this
   profile or edit a group. Changing the order of groups never changes the winner. Validate required
   dependencies after exclusions and explain any missing prerequisite.

For example, if another group hides file extensions, show both choices for the Windows Explorer
setting. The user can save a Windows-only override on **office**. **Personal** keeps its own value,
and neither choice affects the Mac. If two groups request Git, removing just one group keeps Git.

## The four views

Keep **Status**, **Spec**, **Log** and **Settings** in the main tab bar. The active machine and the
profile being previewed can differ. Label both, and never change a machine by browsing other profiles.

| View | What changes |
| --- | --- |
| Status | Keep the state filters, list, board, diffs and fixes. Switch the repo pane between Groups and Files. Show the active profile, contributors, inherited value and override in item details. Jump to the declaration in Spec. |
| Spec | Add Profiles, Groups and Files as subviews. Open the relevant selection when navigating from Status. |
| Log | Keep the existing history. Include the selected profile in generation and apply summaries. |
| Settings | Keep appearance, repository, sync, profile assignment and machine exceptions here. Link to Spec for authoring. |

### Spec → Profiles

The matrix shows which profiles a group edit would affect.

| Group | Personal | Office | Lightweight |
| --- | :---: | :---: | :---: |
| Base | ✓ | ✓ | ✓ |
| Development | ✓ | ✓ | |
| .NET | ✓ | ✓ | |
| Privacy | ✓ | ✓ | |
| Work | | ✓ | |

- **Toggle a cell** to preview membership. Select a profile and OS to see the effective items,
  skipped items, conflicts, required approvals and generated file diffs. On narrow terminals show
  one profile's checklist at a time.
- **Open a group** to edit Overview, Apps & CLI, Toolchains, Settings, Dotfiles, Fonts, Folders
  or Tasks. Tasks includes wishes. Show every affected profile before saving a shared change.
- **Ask why** from a resolved item. For Node on Office, show Development's 24 and Office's override
  of 22. Offer **Edit group**, **Override in profile** and **Only on this machine**.
- **Save** writes the reviewed configuration and generated files, preserving comments and unrelated
  edits. **Apply** is separate. Switching profiles changes what HC checks. It never implicitly
  uninstalls software, reverses a setting, moves a folder back or deletes a user's files.

### Spec → Groups

Select a group on the left. Show the profiles that use it above the item list, with OS availability
beside each item. Reuse package search, the toolchain editor, the settings library and presets, and
the existing item forms. Add and Edit target a group or an explicit exception. HC picks the output
file. On narrow terminals, open the selected group in place of the group list and return with Esc.

In **Toolchains**, show one row per runtime with its installer, versions and default. The editor
offers a default picker populated from the selected versions for fnm and mise. Hide the picker
for official installers. Preview shows which groups contributed to the runtime.

### Spec → Files

Keep the file tree, line selection, syntax highlighting and change markers. Label configuration,
referenced assets and generated outputs. On generated lines, Edit takes the user to the source
choice in Groups or Profiles. Preserve direct editing for the YAML and user-owned assets.

### First run

Pick a profile, see included groups with item counts and customize the selection for this machine.
Preview the deduplicated totals, stages, manual steps and approvals before choosing **Set up**.
For a new repo, offer an empty profile or a sample to edit. Customizing a single machine does
not change the shared profile.

## Generating files safely

```mermaid
graph TD
    A[Group editor] --> B[hermitcrab.yaml]
    B --> C[Resolve profile and OS]
    L[Committed settings lock] --> C
    D[Machine exceptions] --> C
    C --> E[Preview items, origins and conflicts]
    E --> F[Generate reviewed outputs]
    F --> G[Brewfile, WinGet and mise]
    F --> H[chezmoi templates and scripts]
    E --> I[Manual tasks and wishes]
```

Use the same resolution rules for the UI, CLI, status checks and generation. Generate deterministic
outputs for each profile and OS in the repo, with chezmoi selecting the right outputs on each machine.
Render machine exceptions locally so one laptop's choices cannot leak into another machine's files.
Keep the generated files usable by the native tools and chezmoi without HC installed.

HC owns only outputs it created. Record their paths and content hashes. If someone edits an output,
stop before overwriting it and show a diff. Let them update the source or regenerate after review.
Report a collision with an existing hand-written file before writing anything. Keep assets under
user control and ensure unselected dotfiles and fonts stay out of the apply.

## Sharing groups

Later, let users export a group with its referenced assets and pinned definitions. Import a local
copy after reviewing contents, scripts, permissions and name collisions. Let the recipient rename
or customize it. Updates go through the same review and never run imported commands automatically.

## First implementation and acceptance checks

Start with a read-only resolver and profile preview. Add generation and editing after the preview
can explain every item. Ship group exchange separately.

- Resolve the example on Windows and macOS and compare it with the outcomes above. Reorder groups
  and verify identical results and generated files.
- Add a conflicting setting, choose a profile override, then confirm only the selected profile changes.
- Combine Node 22 and 24 from separate groups. Check repeated versions across groups, a shared
  default, missing and competing defaults, and a default outside its list. Override Node with
  just 22 and verify the implicit default. Exclude `toolchains.node` and verify both versions disappear.
- Select Node through both fnm and mise. Verify the conflict names both origins and disappears
  after a profile override. Reverse the order of groups and Python versions and verify mise still
  selects the explicit default. Verify the Windows SDK ID from the sample.
- Combine two official Go or Rust versions across groups. Expect the same conflict in either
  group order. Override the runtime with one supported version and verify the conflict clears.
- Change the local settings library and regenerate from the same YAML and lock on another machine.
  Expect identical checks and scripts. Remove a pin and verify generation waits for review.
- Manage `scripts/backup.sh` in two profiles and select the Dock setting in just one. Both receive
  the backup script, only the selected Mac runs the wrapper, and neither receives the setting scripts.
- Mark the VPN task complete on one of two office machines. Verify the other still needs sign-in.
- Preview and cancel a group edit. Verify no writes, installs, folder moves or custom commands.
- Save twice without changes. Expect an empty second diff. Edit a generated file and verify the
  next save protects it.
- Start with an empty repo and create a profile from scratch. If a config or native file already
  occupies a proposed destination, leave it untouched and name the collision.
- Browse Office from a Personal machine, inspect Node's override and return to Status. Confirm
  that the active profile is still Personal. Repeat on a narrow terminal.
