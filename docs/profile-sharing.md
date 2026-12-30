# Share a profile group offline

Both directories need a valid composable `hermitcrab.yaml`. An empty recipient can start with
`groups: {}` and `profiles: {local: {includes: []}}` on separate lines. Use local paths.
The source directory defaults to the current directory. Keep the bundle outside both repos.

## Export and inspect

```sh
hermitcrab groups export development dev.json --source author
hermitcrab groups import dev.json --source recipient --as my-dev
```

Export creates a new file and refuses to overwrite it. Inspect the JSON and the selected
files **before sharing**. Dotfiles, scripts and notes can contain private data. The command
doesn't look up credentials or redact the copies. Version 1 contains the original `name`,
one editable `group`, its `settings` lock subset and an `assets` object mapping repo paths
to base64 bytes. Base64 is readable by anyone with the bundle.

Import prints a review and writes nothing. Check the group, affected profiles, script
contents, setting checks, apply steps, sessions and approvals. Review binary files separately
and compare their SHA-256 hashes. **Cancel by stopping here.** A hash identifies the proposed
changes and their inputs. It provides no assurance about the sender.

To customize, edit a copy of the JSON before review. For example, remove an app from
`group.apps`, or change the versions and default in `group.toolchains.node`. Keep numbers
such as `"24"` quoted. Remove assets and pins that are no longer referenced. Run the review
again, then replace `HASH` below with the printed value.

```sh
hermitcrab groups import dev.json --source recipient --as my-dev --confirm HASH
```

Import adds a local group without selecting it. Add it to a profile's `includes` separately.
Review and confirmation never run checks or scripts, grant permissions, install software,
generate outputs or apply the profile. Later use of the repo can run imported code.

## Update a local copy

```sh
hermitcrab groups update dev-v2.json --source recipient --as my-dev
```

Update targets the existing local name and replaces its declarations, including local
customizations. Reapply any edits to the new bundle before review. The review shows old
lines with `-`, proposed lines with `+` and identical files with `=`. To replace changed
assets referenced exclusively by that group, review again with the extra flag.

```sh
hermitcrab groups update dev-v2.json --source recipient --as my-dev --replace-assets
hermitcrab groups update dev-v2.json --source recipient --as my-dev --replace-assets --confirm HASH
```

Conflicting pins, unrelated files and changed shared assets block the write. Choose another
name or adjust the conflicting references. Removed assets and old pins stay on disk. A change
to the reviewed inputs invalidates confirmation. Review again after edits. Existing YAML
outside the group stays intact. The new body uses flow YAML and comments inside an updated
body may move. New Unix files are private and non-executable. On Windows they inherit permissions.

## Supported inputs

- Ordinary dotfiles use chezmoi's `dot_` mapping, for example `.config/editor/init` maps to
  `dot_config/editor/init`. Plain `scripts/backup.sh` maps to itself. Export refuses
  templated dotfiles. An existing `.tmpl` variant blocks import or update of a plain file
  for the same destination. Bundles exclude
  directory copies, links, traversal or automatic discovery of private files.
- Font files and families under `fonts/` include only visible `.ttf`, `.ttc` and `.otf` files.
- Custom checks and apply scripts must be UTF-8 files under `.hermitcrab/settings/`
  with extension `.ps1` for Windows or `.sh` otherwise. Library choices need reviewed pins
  in `hermitcrab.lock.json`. Import also protects the lock in `.chezmoiignore`.
- Use UTF-8 YAML without tags, anchors or aliases. Limits are 2 MiB per configuration or
  setting script, 512 assets, 32 MiB of decoded assets and 64 MiB per bundle.
- Exit codes are 0 for success or a clean review, 1 for errors or conflicts and 2 for usage.
