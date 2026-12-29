---
"HermitCrab": patch
---

Removing a setting now takes its chezmoi script out of the repo too, so chezmoi stops running it on machines that haven't run it yet. The setting stays as it is on each machine. The script goes only when it holds exactly what HermitCrab writes for that setting: for a library setting, the script of one of its published versions, so an edited command keeps it. One you changed or wrote yourself stays, and so does one another item uses, one somewhere HermitCrab doesn't write, and one that can't be read. The question before the yes says whether the script goes, or why it stays, and a script that changes after the question stays. One limit, for a setting with a set command of your own: HermitCrab doesn't record that command, so if you edit only the command inside its wrapper, Remove can't tell, and the script goes.

Adding a setting again is no longer stuck on the script a removed one left. When no item uses that script and nothing of yours is in it, it's replaced, and the result says so. That's exactly a library setting's script, of any version, OS or choice, or exactly the script for the set command you're adding. Otherwise nothing is written, and the message says why: an item uses it, it runs a different command (maybe an earlier version of the setting), or it was changed or is your own.

A setting's script that no item in hermitcrab.yaml names, left by deleting the setting by hand, is now a warning when the repo loads: L shows it in the Log. Nothing is deleted for you. A script path with a leading ./ or backslashes is the same script everywhere, in the Spec view and when moving a setting to a newer version too.
