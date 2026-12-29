---
"HermitCrab": patch
---

The Log (`L`) now wraps every line onto as many rows as it needs, so you can read a long warning, error or other message to the end, including the part that says what to do about it. Before, a line wider than the terminal was cut off, with no way to scroll sideways. Diff lines wrap too and keep their colours, with added and removed lines shaded on every row they take; the diff pane still shows one row per line. The Log still follows new output at its end and stays put once you scroll back, with the keys, the mouse wheel or by dragging the scroll bar.

In **Add → Setting**, searching the settings library now lists the setting whose name contains what you typed first. Searching for `1 step from short`, for example, listed two "from Long" delays first, because their description mentions short delays, so Enter added the wrong one. Results whose name has the whole phrase come first, then those whose name has every word, then the rest, each in the library's usual order. Nothing that matched before is left out.
