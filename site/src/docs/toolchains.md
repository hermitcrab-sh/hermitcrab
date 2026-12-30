---
title: "Toolchains"
navTitle: "Toolchains"
order: 4
description: "Choose an installer, request multiple versions and set the default in a group."
---

Open a group in the [editor](/docs/using/#set-up-node-with-fnm). Add **Toolchains** or open
an existing runtime. Press Enter on **node** in **Runtime**, select **fnm** in **Installer**,
then enter `22,24` and choose **24**.
Review the change for each profile that includes the group.

```yaml
groups:
  development:
    toolchains:
      node: { via: fnm, versions: ["22", "24"], default: "24" }
profiles:
  personal:
    includes: [development]
```

## Versions and defaults

Declare a runtime once per group. Use `via` for the installer and `versions` for one or
more distinct strings. Quote numeric versions to preserve values like `"3.10"`.

- **fnm** manages Node. **[mise](/docs/mise/)** can manage Node, Python, .NET, Go and Rust.
  A sole effective version becomes the default. With multiple versions, choose one default
  from the list in the declaration that sets it.
- **official** has no default picker. Omit `default`. Official .NET allows side-by-side SDKs.
  Use one official Go release line or exact version and one official Rust version.
  On Windows, official Rust requires `stable`. Preview the target OS to check availability.

## Sharing a runtime

Groups with the same installer combine their versions and count duplicates once.
Different installers or conflicting defaults need a decision. Edit the group, or replace
the whole runtime under the profile's `overrides.toolchains`. To leave Node unmanaged
in one profile, use `excludes: [toolchains.node]`. See the [office example](/docs/spec-repo/#profiles).

Saving YAML does not install runtimes. [Setup](/docs/setup/) prepares toolchains before numbered
package stages. If the shell finds a different copy, check the version manager's shell integration
and the order of directories on PATH.
