# The settings and recipes library

`library.json` is the library HermitCrab ships: the settings the Add item screen offers, and the recipes a package item
names with `recipe:`. It's embedded in the engine. A newer, signed copy can replace it at load (`LibraryLoader.Newer`).
That copy can add versions and entries. It can never change or remove one the built-in copy has.

## Published versions never change

A spec pins an entry to a version: `recipe: tailscale@1`, `tweak: dock-autohide@2`. A bare `tweak: id` means version 1.
Because of that pin, **a version that has been published is never edited and never removed.** The library carries every
version. If an entry needs to change, add the next version. Specs move to it only when someone changes their pin.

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
 "recipes": [ { "id": "…", "version": 1, … } ]
}
```

- `format` is the file format. A HermitCrab refuses a format it doesn't know, as a whole.
- `serial` goes up by one with every published change to the file. Of two files, the one with the higher serial is newer.
- Each entry stands alone. An entry with a field this HermitCrab doesn't know is skipped, because the field might change
  what the entry means. So is an entry that isn't valid. The rest of the file is still used, and so is a whole section of
  a kind it doesn't know.
- Administrator actions (`MachineSetting`) are compiled into HermitCrab. A settings entry with `machineSlot`, or with an
  administrator action's id, is skipped.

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
file, and `check`. `launch` and `instructions` are optional. The check and launch work as `setup-check` and
`setup-launch` do (docs/how-it-works.md). Commands are written one line per string, so a change shows up as the lines it
touches.

## Adding or changing an entry

- **Settings** come from `tools/update-tweaks.py`. Don't edit them by hand. The script adds the next version of a setting
  whose upstream entry changed, and keeps every version of one upstream removed. It raises `serial` and appends the new
  lines to `published.lock`. A setting upstream removed is still offered on the Add screen, unless it's listed in
  `MachineSetting.RetiredScripts`: the settings kept for the specs that pin them but no longer offered, for which a fix
  says why instead of running the script. The script prints settings it no longer generates as `kept` (saying when that's
  because they write a Policies key), so look at them when you review its output, and add one to that list to stop
  offering it.
- **Recipes** are written by hand. For a new recipe or a new version, add the entry and raise `serial` by one. Then run
  `PublishedLibraryTests`: its failure prints the line to add to the end of `published.lock`.
- Never edit or remove an entry that's in `published.lock`. Add a new version.
