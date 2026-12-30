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
override and the development group that requested both versions. Preview leaves the machine unchanged.

List each runtime once per group. Choose an installer with `via` and list one or
more distinct version strings in `versions`. For example, this group requests
two versions each of Node, Python and the .NET SDK.

```yaml
toolchains:
  node: { via: fnm, versions: ["22", "24"], default: "24" }
  python: { via: mise, versions: ["3.13", "3.14"], default: "3.14" }
  dotnet: { via: official, versions: ["9", "10"] }
```

HC combines versions from groups using the same installer and counts a shared
version once. With fnm or mise, a sole effective version becomes the default.
For multiple versions, set `default` to a string in that declaration’s `versions`.
Groups can repeat the same default. Different defaults or installers conflict
regardless of inclusion order.

Use `excludes: [toolchains.node]` to omit all Node versions from a profile.
A profile override replaces the entire runtime, including the installer, versions
and default. The office example keeps only Node 22 instead of both 22 and 24.

Omit `default` for official installers. Official .NET supports side-by-side SDKs.
After exclusions and overrides, HC allows one official Go release line (`"1.27"`)
or exact version (`1.27.1`) and one official Rust version. On Windows, official
Rust requires `stable`. Use mise for multiple versions of Go or Rust.

For a custom setting under `settings.macos`, keep HC scripts separate from personal scripts.

```yaml
company-dock:
  check: .hermitcrab/settings/check-company-dock.sh
  apply: .hermitcrab/settings/set-company-dock.sh
  note: Keep the support tools in the Dock
```

The schema checks structure, installer names and unique version strings.
HC checks that a default belongs to its version list, then checks group references,
conflicts and installer availability on the target OS. Opening the example selects
no active profile and runs no scripts.

For the font and dotfile in this example, supply the matching source assets before generation.
[Review settings](../../profile-settings.md), then [generate native files](../../profile-generation.md)
and [review assignment and setup](../../profile-provisioning.md).
