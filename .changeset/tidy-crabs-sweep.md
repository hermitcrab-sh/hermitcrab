---
"HermitCrab": patch
---

Removing a setting now takes its chezmoi script out of the repo too, so chezmoi stops running it on machines that haven't run it yet. The setting stays as it is on each machine. The question before the yes says whether the script goes, or why it stays: another item uses it, or HermitCrab didn't write it there.

Adding a setting again is no longer stuck on the script a removed one left. When no item uses that script and it's exactly one HermitCrab wrote, it's replaced, and the result says so. Otherwise nothing is written, and the message says whether an item uses it or it was changed.

A setting's script that no item in hermitcrab.yaml names, left by deleting the setting by hand, is now a warning when the repo loads: L shows it in the Log. Nothing is deleted for you.
