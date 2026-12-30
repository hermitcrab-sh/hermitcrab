---
title: "HermitCrab docs"
navTitle: "Overview"
order: 0
description: "How HermitCrab checks a machine against its spec and fixes what has drifted."
---

Define groups of apps, tools, settings and tasks in `hermitcrab.yaml`. Include the groups you need
in a profile, preview the result for each OS and choose a profile for this machine. HermitCrab
checks the assigned profile and uses chezmoi to fix drift.

## Start here

- [Install](/docs/install/): the one-line installer for macOS, direct downloads, and building from source.
- [Using HermitCrab](/docs/using/) walks through Blank and Sample, Node via fnm, review and save.
- [Setting up a machine](/docs/setup/) covers generation, assignment and setup of a local source.
- [How it works](/docs/how-it-works/) explains how checks and fixes work.

## Reference

- [The spec repo](/docs/spec-repo/) shows a full example with three profiles.
- [Adding packages](/docs/adding-packages/) covers package IDs, stages and cloud clients.
- [Toolchains](/docs/toolchains/) covers runtime versions and defaults.
- [HermitCrab and mise](/docs/mise/) explains how to use mise for runtimes.
- [Removing choices](/docs/removing/) explains how to stop managing a choice.
- [Recipes](/docs/recipes/) shows package checks and manual tasks.

## Not built yet

Running checks over SSH against a machine with nothing installed (agentless), apt and dnf backends, and a view of
several machines at once are planned, not built. Today HermitCrab checks the machine it runs on.
