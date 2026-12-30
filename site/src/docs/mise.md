---
title: "HermitCrab and mise"
navTitle: "mise"
order: 5
description: "How mise fits in as a backend beside Homebrew and WinGet."
---

[mise](https://mise.jdx.dev) and HermitCrab overlap, but they work at different layers. mise manages the
tools on a machine: versions of Node, Python, .NET, Rust and many command-line tools, plus environment
variables and project tasks, from a global config and per-project ones. HermitCrab looks at the whole
machine: apps, dotfiles, OS settings and the manual steps no script can do, with a note on why each one
is there.

mise answers "are my tools at the right versions?" HermitCrab answers "does this whole machine match how
I want it set up?"

| | mise | HermitCrab |
| --- | --- | --- |
| Dev tools and command-line tools | ✓ | Through its backends |
| Desktop apps (Homebrew casks, WinGet apps) | ✗ | ✓ |
| Dotfiles | ✗ | ✓ (through chezmoi) |
| OS settings (`defaults`, the registry) | ✗ | ✓ |
| Manual steps and wishes, with notes on why | ✗ | ✓ |
| One status screen for the whole machine | ✗ | ✓ |
| Remote machines over SSH, several machines at once | ✗ | Planned |

## How they fit together

Choose **mise** as the installer for a runtime in **Toolchains**. For example, this
group requests two Python versions with 3.14 as the default.

```yaml
groups:
  development:
    toolchains:
      python: { via: mise, versions: ["3.13", "3.14"], default: "3.14" }
profiles:
  personal:
    includes: [development]
```

HermitCrab generates a mise configuration for the selected profile and OS.
Review the generated files before setup. Keep project-specific versions and tasks
in the project's own mise configuration.

## One owner per runtime

Choose one installer per runtime across included groups. Two groups using mise can
share a Python version or request different versions. For more than one version,
set one consistent default. If another installer also supplies Python, check which
copy the shell finds on PATH. See [Toolchains](/docs/toolchains/).
