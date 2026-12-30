---
title: "Set up Tailscale"
navTitle: "Tailscale"
order: 9.1
parent: "/docs/recipes/"
templateEngineOverride: njk,md
description: "Check Tailscale sign-in on macOS and Windows with package setup commands."
---

The **network** group selects a macOS cask or Windows package and checks Tailscale's
reported state. A signed-in client counts as ready even when stopped. If a later stage needs
an active connection, adapt the check to require that connection.

{% example "tailscale.yaml" %}

To wait for sign-in before later [package stages](/docs/adding-packages/#install-stages),
add `stage: 20` and `setup-wait: true` alongside each package's `setup-check`.
Review both the checks and launch commands before using this profile.
