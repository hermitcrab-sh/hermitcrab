# Generate native files from profiles

In a local chezmoi source containing a groups-and-profiles `hermitcrab.yaml`, use
`hermitcrab generate office --source . --os windows` to review a single target.
The source defaults to the current directory and the OS defaults to this machine.
`--profile office` also works. Review the file diffs, prerequisites and approvals.
Repeat with `--write` to save. Generation never runs checks, installs software, moves
folders, selects a machine profile or runs chezmoi apply.

```yaml
groups:
  base:
    apps: [vscode, "cask:ghostty", "winget:Microsoft.PowerToys"]
    cli: [git, {id: jq, stage: 10}]
    toolchains:
      node: {via: fnm, versions: ["22", "24"], default: "24"}
      python: {via: mise, versions: ["3.13", "3.14"], default: "3.14"}
profiles:
  office: {includes: [base]}
```

Use a known alias or an explicit `brew:`, `cask:` or `winget:` ID. Casks apply on macOS,
formulae on macOS and Linux, and WinGet packages on Windows. A package mapping accepts
`id`, `os`, `note`, a positive `stage`, [`recipe`](profile-provisioning.md#package-recipes),
`setup-check`, `setup-launch` and `setup-wait`.
If you specify `setup-launch` or set `setup-wait: true`, include `setup-check` or a version-pinned `recipe`.
Review setup commands before provisioning. Keep credentials out of YAML and scripts.
A dotfile such as `.config/.sample` needs `dot_config/dot_sample` or its `.tmpl` variant.
Supply fonts under `fonts/` as a file or a family directory. Review and pin settings
before generation. Move Dropbox manually.

## Using the outputs

Commit the generated files alongside the YAML, assets and settings lock. Generate
each profile and OS combination you use. Under `.hermitcrab/generated/<profile>/<os>/`
you can inspect the Brewfile or WinGet `configuration.dsc.yaml`, mise `config.toml`,
and script inputs. Native package files are also split into prerequisites, ascending
numbered stages and final packages for staged installs. Install the managers and
toolchains before numbered stages. The full package file is for a single native run.

Use the [provisioning guide](profile-provisioning.md) to review and assign a profile
in chezmoi's local data. The shared selectors use that value and the OS
to load the matching scripts and mise configuration. An unknown or missing selection
activates no generated scripts. Check the chezmoi diff before applying. Native tools
and chezmoi can use these files without HermitCrab. Machine exceptions are only
rendered for isolated local use.

## Protecting edits

The manifest at `.hermitcrab/generated/manifest.tsv` records owned paths and SHA-256
hashes. Git checkouts with LF or CRLF work. In `.chezmoiignore`, only the marked
selection block belongs to HermitCrab. Add your rules above or below that block.
Generation refuses links, missing assets, collisions and edited outputs. Preserve your edits
outside the generated path and update the source before regenerating. Review removed
payloads in the diff. Removing a choice never uninstalls anything. A reviewed save
checks source and assets again, stages each file beside its destination and restores
previous files on publication failure. Close concurrent editors during a save.
