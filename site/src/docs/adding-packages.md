---
title: "Adding packages"
navTitle: "Adding packages"
order: 3
description: "Add apps and command-line tools to a group and order package installation."
---

In a [profile draft](/docs/using/), open a group, press `a` and choose **Apps** or **CLI**.
Enter a package alias or a native ID. Typing `/query` searches the local catalog for package IDs.
For generation use a known alias such as `vscode`, `git` or `jq`, or include the manager prefix.

```yaml
groups:
  tools:
    apps: [vscode, "cask:ghostty", "winget:Microsoft.PowerToys"]
    cli: [git, "brew:tree", {id: jq, stage: 10}]
profiles:
  personal:
    includes: [tools]
```

An alias can select a different package on each OS. Use `cask:` for macOS apps,
`brew:` for formulae on macOS and Linux, and `winget:` for Windows.
Use [Toolchains](/docs/toolchains/) for runtimes such as Node.

Press Esc once to leave the group entries, then `v` to review and `s` to save the YAML.
[Generate and review](/docs/setup/) the Brewfile or WinGet configuration for each target.

## Install stages

Use a mapping in YAML for options such as `note`, `os` or a positive integer `stage`.
Toolchains and prerequisites come first. Numbered stages run in ascending order,
then the remaining packages. Use `setup-check` to check progress after installation.
Both `setup-wait: true` and `setup-launch` require a check.

The [macOS](/examples/cloud-macos.yaml) and [Windows](/examples/cloud-windows.yaml)
examples install Git at stage 10, cloud clients at 30 and VS Code at 40. Keep only
services you use. Adjust account names and folders and read the commands before setup.
The iCloud reminder is a manual task and does not block later stages.
See [Recipes](/docs/recipes/) for package checks and manual tasks.
