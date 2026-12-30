# Review profile settings

Run `hermitcrab profile-lock --source DIR` beside a composable `hermitcrab.yaml`.
With no directory it reads the current directory. The command shows missing choices,
affected profiles, definitions and custom script contents. Inspect the code, especially
checks, which run during status. To decline, stop here. To save, repeat the command
with `--accept HASH`, using the hash from the review. Changed inputs need a new review.

Commit `hermitcrab.lock.json` and the added `.chezmoiignore` rule alongside the YAML.
Generation uses the reviewed definitions even when the installed library changes.
Use `--update` on both review and acceptance to move pins to newer versions.
All profiles share each OS, key and typed value. A group can still be exported when
a profile overrides it, so review includes group declarations with no active profiles.
Unused pins stay in the lock. Lock acceptance never installs or applies anything.

```yaml
groups:
  dev:
    settings:
      windows:
        show-file-extensions: true
        advertising-id: false
      macos:
        show-hidden-files: true
        company-dock:
          check: .hermitcrab/settings/check-dock.sh
          apply: .hermitcrab/settings/set-dock.sh
          note: Keep support tools in the Dock
profiles:
  work: { includes: [dev] }
  home: { includes: [dev], excludes: [settings.macos.company-dock] }
```

Boolean `true` differs from the string `"true"`. A library ID with value `true`
selects that exact entry. A library slot accepts its exact choice label, for
example `windows-file-extensions: Shown`. Choose one spelling per slot.
A built-in Windows administrator setting such as `long-paths: true` still
requires separate approval on a local Windows desktop. It has no apply wrapper.

Keep both custom scripts in the source repo under `.hermitcrab/settings/`.
Use ordinary files, no links. Use simple names starting with a letter or digit,
then letters, digits, dashes, dots or underscores. Write POSIX shell (`.sh`)
on macOS and Linux or PowerShell (`.ps1`) on Windows. Checks run from the
repo and must exit zero only when the setting is in place. The generated
`.chezmoiscripts/run_onchange_…` template includes the apply body, so edits
take effect after regeneration. It renders empty outside the selected profile
and OS. Custom scripts need no lock or ignore rule. Keep secrets out of them.
Only accept group imports after reviewing all pins and scripts as executable code.
