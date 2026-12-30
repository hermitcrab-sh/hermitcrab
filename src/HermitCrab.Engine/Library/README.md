# The settings and recipes library

`library.json` is embedded in the engine. It supplies the profile editor's settings and local
package catalog. A signed update can add setting and recipe versions and refresh the Windows
catalogs. The library's publication record and a profile source's settings lock have separate roles.

## Profile settings

In `hermitcrab.yaml`, a group's `settings` maps OS names to choices. The profile editor records
individual choices, including those selected from a preset. [Profile lock review](../../../docs/profile-settings.md)
resolves each OS, setting key and typed value to a definition, version, session and approval requirement.
All profiles in a source share the resulting `hermitcrab.lock.json`. Review the commands and
commit the accepted lock alongside the YAML and the generated ignore rule.

[Generation](../../../docs/profile-generation.md) uses the reviewed definitions even when a newer
library is available. Use `--update` on both the review and acceptance of `hermitcrab profile-lock`
to advance pins. Review generated outputs again after a change. Custom check and apply scripts
under `.hermitcrab/settings/` are reviewed separately and have no library pin.

## Published versions never change

**Never edit or remove a published setting or recipe version.** Keep every published version in
the library. Add the next version when an entry needs to change.

`published.lock` lists every published version with a SHA-256 of its JSON. `PublishedLibraryTests` fails if a listed
entry is changed or removed, or if `library.json` has an entry the lock doesn't list. Lines in the lock are only ever
added, at the end. `tools/check-library-published.py origin/main` holds both files to the base branch, so a pull
request that changes an entry and its lock line together still fails. CI runs it on every pull request (`.github/workflows/ci.yml`).

## The file

```json
{
 "format": 1,
 "serial": 2,
 "sources": { "owner/repo": "commit the settings were generated from" },
 "settings": [ { "id": "…", "version": 1, … } ],
 "recipes": [ { "id": "…", "version": 1, … } ],
 "windowsSettings": { "revision": "…", "categories": […], "recommended": […], "notes": […], "guidance": […], "administrator": […] },
 "windowsApps": [ { "category": "…", "title": "…", "names": ["…"] } ],
 "notOffered": [ "setting-id" ]
}
```

- `format` is the file format. A HermitCrab refuses a format it doesn't know, as a whole.
- `serial` goes up by one with every published change to the file. Of two files, the one with the higher serial is newer.
- Each entry stands alone. An entry with a field this HermitCrab doesn't know is skipped, because the field might change
  what the entry means. So is an entry that isn't valid. The rest of the file is still used, and so is a whole section of
  a kind it doesn't know.
- `notOffered` lists setting IDs hidden from the picker. Keep all versions in `settings`.
  A build that doesn't recognize this list can still offer the entries. A malformed list is
  skipped as a whole. `NOT_OFFERED` in `tools/update-tweaks.py` writes it. The list is catalog
  metadata and has no entry in `published.lock`.
- Administrator actions (`MachineSetting`) are compiled into HermitCrab. A settings entry with `machineSlot`, or with an
  administrator action's id, is skipped.

### Windows catalogs

The two optional catalogs travel in the same signed file as settings and recipes. Each is a snapshot at the
library's serial. An older HC can skip the new sections. If a section is missing or invalid, an HC that understands
it can still use its built-in catalog. The signing tool refuses a file with skipped data.

- `windowsSettings` comes from `src/HermitCrab.Engine/Setup/windows-settings.json`. Its revision identifies the
  reviewed Win11Debloat source. Categories are ordered. Guidance identifies a slot and gives its category and
  description. Administrator entries identify exact choices HC implements. Registry targets, values, account scope,
  approval and undo stay in the engine. Adding a privileged operation requires an HC release.
- `recommended` lists choice IDs. Each must resolve to a different slot. Preview uses the available choices and
  shows the notes. Older builds skip unknown administrator and recommendation IDs individually, keeping the
  rest of the picker. The signing tool refuses every skipped ID. The editor saves individual
  choices, so a later preset change cannot edit a profile.
- `windowsApps` comes from `src/HermitCrab.Engine/Setup/windows-apps.json`. Review changes from
  `tools/update-windows-apps.py` before rebuilding the library. App names match complete package names.
  The separate `hermitcrab debloat` command handles removal. Preserve built-in warnings and manual
  review requirements for new names, including names added to an existing app. Desktop Office
  removal remains a separate built-in operation affecting all accounts.

After editing either source, run `python3 -I tools/update-tweaks.py --local-only` and review the generated diff.
The generator raises `serial` when the content changes. Catalog-only edits leave `published.lock` unchanged
because it records published setting and recipe versions. Follow
[the release guide](../../../docs/releasing.md#library-updates) to sign and publish the file.

### A setting only a person can change

Windows refuses some values whatever the key's permissions say. A setting for one has an empty `set`, no `undo`, and:

```json
"byHand": {
 "slot": "windows-copilot-key",
 "page": "ms-settings:personalization-textinput-copilot-hardwarekey",
 "instructions": "In Settings › …, choose Right control."
}
```

Choices of one setting share the `slot`. `page` is a bare `ms-settings:` address (lower-case letters, digits and dashes),
the only thing it can open. These are generated by `by_hand()` in `tools/update-tweaks.py`. A HermitCrab from before
`byHand` skips the entry. Don't add a `guidance` row for its slot: such a HermitCrab would refuse the whole Windows catalog
over a slot it doesn't know. The entry's own category and description are used instead.

### A recipe

```json
{
 "id": "tailscale",
 "version": 1,
 "title": "Tailscale",
 "description": "What counts as set up, in a sentence.",
 "packages": [
  {
   "os": "macos",
   "backend": "brew",
   "id": "tailscale-app",
   "check": ["one line", "per line"],
   "launch": ["open -a Tailscale"],
   "instructions": "What to do, for when the check prints nothing."
  }
 ]
}
```

A package needs `os` (`macos`, `windows` or `linux`), `backend` (`brew`, `winget` or `mise`), its `id` in that backend's
file, and `check`. `launch` and `instructions` are optional. Write commands one line per string to keep
changes visible in the diff.

The JSON above is a library entry. The profile editor can search the local package catalog for an ID.
For a profile that needs a sign-in check, declare `setup-check` and optionally `setup-launch` or
`setup-wait` on the package in the group. See the [Tailscale example](../../../docs/examples/tailscale.yaml)
and [package check behavior](../../../docs/how-it-works.md#interactive-setup-after-installation).

## Adding or changing an entry

- **Settings** come from `tools/update-tweaks.py`. Don't edit them by hand. The script adds the next version of a setting
  whose upstream entry changed, and keeps every version of one upstream removed. It raises `serial` and appends the new
  lines to `published.lock`. A setting removed upstream remains available unless its ID appears in
  `NOT_OFFERED` (written as `notOffered`) or `MachineSetting.RetiredScripts`. Hide a still-working
  setting with the former. Use the latter for retired scripts that must no longer run. The
  script prints settings it no longer generates as `kept` (saying when that's because they write a Policies key or are
  in `NOT_OFFERED`), so look at them when you review its output, and add one to a list to stop offering it.
- **Recipes** are written by hand. For a new recipe or a new version, add the entry and raise `serial` by one. Then run
  `PublishedLibraryTests`: its failure prints the line to add to the end of `published.lock`.
- Never edit or remove an entry that's in `published.lock`. Add a new version.
