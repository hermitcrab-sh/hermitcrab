---
title: "The spec repo"
navTitle: "The spec repo"
order: 2
templateEngineOverride: njk,md
description: "Describe a machine with groups, includes, excludes and overrides in hermitcrab.yaml."
---

A source has one `hermitcrab.yaml`. Define reusable choices under `groups` and combine them
under `profiles`. [Start with Blank or Sample](/docs/using/) in the editor, or open a source
with `hermitcrab --source DIR`.

## The item kinds

| Group section | What to put there |
| --- | --- |
| `apps`, `cli` | [Package aliases or native IDs](/docs/adding-packages/) |
| `toolchains` | [Installer, versions and default](/docs/toolchains/) for each runtime |
| `dotfiles` | Home-relative paths such as `.gitconfig`, with corresponding chezmoi sources |
| `fonts` | Files or family directories under `fonts/` |
| `settings` | Choices or pairs of check and apply scripts by OS |
| `folders` | Absolute Windows destinations for known folders or Dropbox |
| `manual`, `wishes` | Stable task IDs mapped to instructions or desired outcomes |

## Profiles

Each profile needs `includes`, even if it starts as `[]`. A profile can exclude a key across
groups or override a choice just for that profile. Changing group order never resolves a conflict.

In this example, **personal** gets Node 22 and 24 with 24 as the default. **office** replaces the
whole Node choice with just 22. **lightweight** takes the base group without Chrome.

{% example "composable-profiles/hermitcrab.yaml" %}

Preview this example with `hermitcrab preview --source DIR --profile office --os windows`.
For offline completion, keep [the YAML](/examples/composable-profiles/hermitcrab.yaml)
and its [schema](/examples/composable-profiles/hermitcrab.schema.json) together.
Before generation supply the referenced font and dotfile sources and review settings.

## Windows settings

In a group, add **Settings**, choose Windows and select **Windows recommendations**.
Use Space to toggle choices and Enter to add them to the draft. Review individual choices
before saving. Administrator changes still require separate approval on the machine.

## Where things live

Keep `hermitcrab.yaml`, assets and custom setting scripts in the source. Custom scripts belong
under `.hermitcrab/settings/`. Review library settings with `hermitcrab profile-lock --source DIR`
and accept the reviewed hash with `--accept HASH` to save `hermitcrab.lock.json`.

[Generation](/docs/setup/) writes native files under `.hermitcrab/generated/<profile>/<os>/`.
Edit the groups or profile and regenerate to change those files. Assignment is local to the machine.
Task progress is saved in `fleet/<hostname>.yaml` by task ID.
