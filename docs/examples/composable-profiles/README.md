# Edit a composable profile offline

Open [hermitcrab.yaml](hermitcrab.yaml) in VS Code with Red Hat’s YAML extension
already installed. Its first line points to [hermitcrab.schema.json](hermitcrab.schema.json)
in this folder. Keep the files together when copying them to a fresh directory.
The schema needs no network connection.

Press Ctrl+Space inside a group or after `via:` to see suggestions. Hover over a key
for help. To check validation, remove the quotes around `"10"` in a copy.
The editor should flag the number. Undo the edit to restore the string.
A version like `3.14.1` is already a YAML string and can stay unquoted.

From this directory, preview the office profile for Windows with
`hermitcrab preview --profile office --os windows`. The output shows the Node 22
override and the group that requested Node 24. Preview leaves the machine unchanged.

For side-by-side installs, give each toolchain a stable ID and specify its runtime.
HC checks for one installer per runtime after exclusions and overrides. With mise
or fnm, a single version is the default. For multiple versions of the same runtime,
mark exactly one `default: true`. Omit `default` entirely for `official`.

HC checks the combined profile after exclusions and overrides. The system Go
installation takes a single release line (`"1.27"`) or exact version (`1.27.1`).
Use mise to select several Go versions. On macOS and Linux,
choose at most one official Rust version across all groups. Windows supports only
`stable` with the official installer. Use mise for multiple Rust versions.

```yaml
toolchains:
  node-22: { runtime: node, version: "22", via: fnm }
  node-24: { runtime: node, version: "24", via: fnm, default: true }
  python-313: { runtime: python, version: "3.13", via: mise }
  python-314: { runtime: python, version: "3.14", via: mise, default: true }
```

For a custom setting under `settings.macos`, keep HC scripts separate from personal scripts.

```yaml
company-dock:
  check: .hermitcrab/settings/check-company-dock.sh
  apply: .hermitcrab/settings/set-company-dock.sh
  note: Keep the support tools in the Dock
```

The schema checks structure and installer names. HC’s preview checks group references,
conflicts and installer availability on the target OS. Opening the example selects
no active profile and runs no scripts.
