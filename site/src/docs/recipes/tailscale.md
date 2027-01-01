---
title: "Set up Tailscale"
navTitle: "Tailscale"
order: 9.1
parent: "/docs/recipes/"
templateEngineOverride: njk,md
description: "Install Tailscale on a Mac or Windows PC, sign in, and have HermitCrab check that it's done."
---

Install [Tailscale](https://tailscale.com) with your other packages, and have setup walk you through signing in.

## Add Tailscale to a profile

Use a build that supports recipes on profile packages. Older builds may reject `recipe` under `apps`.

1. In Status, press `a` to add a package and `/` to search for `tailscale`. Pick the cask `tailscale-app` on macOS
   or `Tailscale.Tailscale` on Windows. For an existing package, select it and press `c` to edit it instead.
2. Tab to the recipe and press `i` to read the check and launch commands. Press Esc to return.
3. Use Space if needed to turn the recipe on, then press Enter to save. Adding both packages as a pair pins both.

To write it by hand, put this in a flat `hermitcrab.yaml`, or put the same `apps` section inside a named profile
or group. If you already list the app, replace its short entry with the mapping below.

{% example "tailscale-profile.yaml" %}

For Windows, use `id: winget:Tailscale.Tailscale` with the same `recipe` line. For both systems, list both
packages under `apps` and give each its own pin. The `@1` selects version 1 of the sign-in check and launch command.

## Check the package and sign in

- **Flat or profile `apps:` entries.** Saving the pin doesn't run the check. In Status, select Tailscale and
  press `r` to review the setup check. Press `y` to approve it or Esc to cancel.
- **Legacy `items:` files.** Once Tailscale is installed, HermitCrab runs the check without asking when you
  press `r`, when it rechecks after saving and, if enabled, on launch.

Press `S` to review setup and approve installation separately.
Once Tailscale is installed, sign in to the app.

- **On a Mac**, macOS first asks you to allow Tailscale's network extension and its VPN configuration.
  [Tailscale's guide](https://tailscale.com/docs/concepts/macos-sysext) shows where to find both.
- **On Windows**, choose **Log in** from the Tailscale icon in the taskbar's notification area.

If your tailnet needs an admin to approve new devices, the item stays **manual** and says so until someone does.

## What counts as set up

The check reads `tailscale status --json`. Being signed in is enough, even while Tailscale is turned off, so
disconnecting for a while doesn't make the machine look unfinished.

## When the library has a newer version

Downloading a signed library update leaves `tailscale@1` in place. When a newer recipe is available, select
Tailscale in Status and press Enter then `v` to compare the check and launch commands. The app version stays the same.

- **Flat or profile `apps:` entries.** With one declaration, `n` (the default) keeps the pin and `y` updates it
  for every profile using that entry. The other OS's pin stays the same. If
  [several groups declare the same package](/docs/recipes/#when-the-library-changes) in this profile,
  the review is read-only. It lists the groups and compares commands.
- **Legacy `items:` files.** Pressing `y` updates every item on the old recipe version that the new one covers.
  That can include both the Mac and Windows entries.

## When later steps need your tailnet

If a later stage needs the tailnet, add these lines alongside `id` and `recipe` on the Tailscale entry under `apps`:

```yaml
    stage: 20
    setup-wait: true
```

Setup waits for the check to pass before continuing to later stages and packages without a stage.
Without `setup-wait`, you can finish signing in later.

## Write your own check

To change what counts as set up, put `setup-check` on the same `apps` entry as `id`. Use `setup-launch` to
specify what to open. Your own commands take precedence over the corresponding recipe commands.
See [Recipes](/docs/recipes/#writing-your-own) for the exit codes and shells.

## Legacy setup with an items list

If your file uses `items:`, declare the package separately and put the recipe on its item.
Skip this section if you use `apps:`.

On a Mac, in your `Brewfile`:

```ruby
cask "tailscale-app"
```

On Windows, under `resources` in your `configuration.dsc.yaml`:

```yaml
    - resource: Microsoft.WinGet.DSC/WinGetPackage
      id: tailscale
      directives:
        description: Tailscale
      settings:
        id: Tailscale.Tailscale
        source: winget
```

Then copy the entry for each OS you use into the `items` list in your `hermitcrab.yaml`:

{% example "tailscale.yaml" %}

### Legacy example with the commands written out

Here are the same checks and launch commands in the `items:` format:

{% example "tailscale-own-check.yaml" %}

`setup-check` runs in `/bin/sh` on a Mac and PowerShell on Windows. Exit 0 means it's set up; exit 1 shows the item as
**manual**, with the first line the check printed. `setup-launch` is what setup offers to open.
