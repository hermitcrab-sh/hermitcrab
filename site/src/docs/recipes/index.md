---
title: "Recipes"
navTitle: "Recipes"
order: 9
description: "Examples of package checks and manual tasks for your profiles."
---

Each example is a complete `hermitcrab.yaml`. To try one separately, use a fresh folder and
preview it with `hermitcrab --source DIR`. To reuse a group, add it under your existing
`groups` and include its name in the appropriate profiles.

- [Tailscale](/docs/recipes/tailscale/) uses a package check to tell whether sign-in is complete.
- [Safari extensions](/docs/recipes/safari-extensions/) uses manual tasks for steps in Safari.
- [Cloud services](/docs/adding-packages/#install-stages) use numbered package stages.

Read all commands first. Preview leaves them idle. Status and setup can execute checks.
A check should exit 0 when ready or 1 with instructions for the person doing setup.
Other exit codes report a failed check. Keep passwords and tokens out of the source.
