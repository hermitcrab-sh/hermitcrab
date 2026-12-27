---
"HermitCrab": patch
---

On Windows, the screen before HermitCrab opens now draws the crab and its ✓ and ○ marks in Windows Terminal, where they came out as ? and √, with the rows after a ○ pushed right. HermitCrab switches the console to UTF-8 while it runs and puts the code page back when it exits, including on Ctrl+C. Where the console can't take UTF-8, or the output goes to a file, it writes plain ASCII marks.
