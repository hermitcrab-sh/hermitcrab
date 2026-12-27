---
"HermitCrab": minor
---

HermitCrab can update its library of settings and recipes between releases. Once a day, in the background, it downloads the newest library from its GitHub releases and uses it from the next start, but only when it's signed with the maintainer's own key, which never goes near GitHub, and is newer than both the built-in library and the last one accepted. Anything else is refused, changes nothing and is noted in the Log, and the downloaded copy is checked again every time it's loaded. The download sends nothing about you, the machine or your repo. **Download library updates** in Settings turns it off. Until the maintainer makes the key, nothing is downloaded.