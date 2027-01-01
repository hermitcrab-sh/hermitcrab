---
title: "Recipes"
navTitle: "Recipes"
order: 9
description: "Library entries for apps that need a person to finish setting them up, named in one line of your spec."
---

Some apps aren't ready when they're installed: someone still has to sign in, or approve something. A recipe from
HermitCrab's library tells it how to check for that, and what to open so you can do it, in one line of your
`hermitcrab.yaml`.

- [Tailscale](/docs/recipes/tailscale/): install it, sign in, and check that this machine is on your tailnet.
- [Safari extensions](/docs/recipes/safari-extensions/): install one from the App Store, and check that it's turned on in
  Safari.

## Add a recipe to a package

Use a build with recipe support for your file format. For flat `apps:` lists and named profiles,
the build must support recipes on profile packages.

In Status, press `a` to add a package, press `/` to search and choose the package. For an existing package,
select it and press `c` to edit it. When the library offers a recipe, press Tab to reach it and `i` to read the
commands for each OS. Press Esc to return. The recipe is already on when you add a package. When editing,
press Space only if you need to turn it on. Press Enter to save. Adding a pair with the recipe enabled pins
both entries if the recipe covers both packages.

See [Set up Tailscale](/docs/recipes/tailscale/) for a profile example.

- **Flat files and profiles.** Saving the pin runs no commands. In Status, press `r` to review the selected
  package's setup check. Press `y` to run it or Esc to decline. Use `S` to review setup separately.
- **Legacy `items:` files.** Inspect the commands before saving. For installed packages, HermitCrab runs the
  setup check without asking when you press `r`, when it rechecks after saving and, if enabled, on launch.

## When the library changes

HermitCrab checks the signature of library updates from GitHub. If the download fails, it can still use the last
good copy or the built-in library. A download leaves your pin alone.

When a newer recipe is available, select the package in Status and press Enter then `v` to compare commands.

- **One declaration in a flat file or profile.** Press `n` (the default) to keep the pin or `y` to update it.
  If the entry is in a shared group, every profile using it gets the change. A paired package keeps its own pin.
- **Several groups in the selected profile declare the same package.** The read-only review lists
  the groups and compares commands. To avoid conflicts, consolidate the declarations or update their pins
  together in `hermitcrab.yaml`.
- **Legacy `items:` files.** Pressing `y` updates every item pinned to the old recipe version that the new
  version covers, including a matching package for another OS.

## Writing your own

A recipe fills in these fields. You can write them on the entry instead, and any you write win over the recipe's:

| Field | What it does |
| --- | --- |
| `setup-check` | Runs once the package is installed, in `/bin/sh` on a Mac and PowerShell on Windows. Exit 0 means it's set up. Exit 1 shows the item as **manual**, with the first line the check printed. |
| `setup-launch` | Optional. A command that opens the app. **Set up this machine** (`S`) and `hermitcrab setup` offer to run it, then check again when you say you're done. |
| `setup-wait: true` | Optional. Setup stops here until the check passes, for an app that later steps need. It works with a recipe too. |

HermitCrab asks before it opens anything, and never signs in for you. With `--yes`, over SSH or without a desktop, it says
what's left to do instead.
