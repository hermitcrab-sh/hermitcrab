# Profile checklists

Put steps you do by hand under `manual` and things you want to automate under `wishes`.
Give each task a stable ID and keep passwords and tokens out of the instructions.
A flat file can contain just these sections.

```yaml
manual: {account: Sign in to your account}
wishes: {vpn: Automate VPN setup}
```

Press **t** in Status to open the saved checklist. Flat files need no assignment.
You can also put tasks directly in named profiles, or share them through groups.

```yaml
groups:
  first-run:
    manual:
      os-updates: Install the latest OS updates and restart
      account: Sign in to your account
  work:
    manual:
      account: Sign in to your account
      vpn: Connect to the company VPN
    wishes:
      vpn: Automate VPN setup
profiles:
  personal: { includes: [first-run] }
  office: { includes: [first-run, work] }
```

In the advanced editor, **Spec → P → t** opens the selected profile’s checklist.
Use **↑/↓** to select an item,
**Space** or **Enter** to toggle it and **Esc** to return. Each toggle saves immediately.
Office starts at **0/4**. Ticking `manual.account` advances both groups and counts once
toward **1/4** overall. Empty groups show **0/0**. Tasks added only by a profile override
appear under **Profile overrides**.

## Terminal

Run these in the source directory, or add `--source DIR` to each command.

```sh
hermitcrab tasks list
hermitcrab tasks list --profile office
hermitcrab tasks tick manual.account
hermitcrab tasks tick wishes.vpn
hermitcrab tasks untick wishes.vpn
```

For named profiles, the list shows the active profile, or previews the first one
when unassigned. Only the active assignment for this source and machine can save progress.
The CLI accepts `--profile` only when listing. Browsing never records a tick. Review conflicts
and assignment errors before trying to save. Reopen the checklist after changing the assignment
or resolving a concurrent edit.

Ticks live under `manual` in `fleet/<normalized-hostname>.yaml`. The full key distinguishes
`manual.vpn` from `wishes.vpn`. Rewording instructions or switching profiles preserves ticks
for the same key on that machine. Exclusions hide tasks without deleting progress. Changing
an ID creates a new task. Ticking a wish records completion by hand and leaves the wish visible.
It never runs a script or approves a future automated setting.
