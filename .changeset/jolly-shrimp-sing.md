---
"HermitCrab": patch
---

Homebrew apps that update themselves now show the version the app is really at, not the one Homebrew first installed, and are called up to date only when that matches the newest. When only Homebrew's record is known (a command-line tool or a .pkg, say) and it's behind the newest, HermitCrab says it can't tell. `hermitcrab status --json` marks these apps with `updatesItself`, and gives Homebrew's record as `recorded` when `installed` was read from the app.
