---
"HermitCrab": patch
---

A friendlier first run on a clean machine: a banner, then a tidy checklist of HermitCrab's prerequisites (Homebrew, git and chezmoi; WinGet, git and chezmoi on Windows) with why each is needed and a live line for the one installing, instead of hundreds of lines of installer output. The installers' output goes to a log (~/Library/Logs/hermitcrab on macOS, %LOCALAPPDATA%\HermitCrab\Logs on Windows), and when one fails its last lines are shown with the log's path. sudo still asks for your password in the terminal: once on a Mac.