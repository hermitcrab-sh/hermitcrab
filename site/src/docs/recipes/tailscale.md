---
title: "Set up Tailscale"
navTitle: "Tailscale"
order: 9.1
parent: "/docs/recipes/"
templateEngineOverride: njk,md
description: "Install Tailscale on a Mac or Windows PC, sign in, and have HermitCrab check that it's done."
---

Install [Tailscale](https://tailscale.com) with your other packages, and have setup walk you through signing in.

## 1. List the package

Press `a` on the status screen and search for `tailscale`, or add it by hand. On a Mac, in your `Brewfile`:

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

## 2. Add the check

Copy the entry for each OS you use into the `items` list in your `hermitcrab.yaml`:

{% example "tailscale.yaml" %}

## 3. Set up the machine

Press `S`, or run `hermitcrab setup`. Once Tailscale is installed, HermitCrab offers to open it. Sign in there, then
answer yes to check again.

- **On a Mac**, macOS first asks you to allow Tailscale's network extension and its VPN configuration.
  [Tailscale's guide](https://tailscale.com/docs/concepts/macos-sysext) shows where to find both.
- **On Windows**, choose **Log in** from the Tailscale icon in the taskbar's notification area.

If your tailnet needs an admin to approve new devices, the item stays **manual** and says so until someone does.

## What counts as set up

The check reads `tailscale status --json`. Being signed in is enough, even while Tailscale is turned off, so
disconnecting for a while doesn't make the machine look unfinished.

## When later steps need your tailnet

By default you can leave the sign-in for later and setup carries on. If something after it is only reachable over
Tailscale, make setup wait by adding two lines to the entry:

```yaml
    stage: 20
    setup-wait: true
```

Everything in a later stage, and everything with no stage, then waits until you're signed in. See
[Adding packages](/docs/adding-packages/) for how stages are numbered.
