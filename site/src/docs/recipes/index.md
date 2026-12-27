---
title: "Recipes"
navTitle: "Recipes"
order: 9
description: "Copy-paste spec entries for apps that need a person to finish setting them up."
---

Some apps aren't ready when they're installed: someone still has to sign in, or approve something. A recipe is a
ready-made entry for your `hermitcrab.yaml` that tells HermitCrab how to check for that, and what to open so you can do it.

- [Tailscale](/docs/recipes/tailscale/): install it, sign in, and check that this machine is on your tailnet.

## How a recipe works

The package itself stays in your Brewfile or WinGet configuration. The recipe adds a `package` item with the same id
to `hermitcrab.yaml`, with these fields:

| Field | What it does |
| --- | --- |
| `setup-check` | Runs once the package is installed, in `/bin/sh` on a Mac and PowerShell on Windows. Exit 0 means it's set up. Exit 1 shows the item as **manual**, with the first line the check printed. |
| `setup-launch` | Optional. A command that opens the app. **Set up this machine** (`S`) and `hermitcrab setup` offer to run it, then check again when you say you're done. |
| `setup-wait: true` | Optional. Setup stops here until the check passes, for an app that later steps need. |

HermitCrab asks before it opens anything, and never signs in for you. With `--yes`, over SSH or without a desktop, it says
what's left to do instead.
