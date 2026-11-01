# Consolonia findings

Things found while building HermitCrab's TUI on Consolonia `12.1.4.14-alpha.2913` (Avalonia 12.1.4). **John reviews
these first; nothing goes upstream until he approves** (decided 2026-10-29).

All were seen on macOS 27 in tmux 3.x (`TERM=tmux-256color`, truecolor). Windows Terminal and SSH are still to try.

## 0. A resize during startup crashes the app (the most serious of these)

**What happens:** a terminal resize (`SIGWINCH`) that arrives while the app is starting throws, from `new Window()`:

```
System.InvalidOperationException: The calling thread cannot access this object because a different thread owns it.
   at Avalonia.Threading.Dispatcher.VerifyAccess()
   at Avalonia.Rendering.DefaultRenderLoop.Add(IRenderLoopTask i)
   at Avalonia.Rendering.Composition.Server.ServerCompositor..ctor(...)
   at Consolonia.Core.Infrastructure.ConsoleWindowImpl..ctor()
   at Consolonia.Core.Infrastructure.ConsoloniaPlatform.CreateWindow()
```

**Why (my reading; I haven't seen the source):** Consolonia's resize handler appears to touch
`Dispatcher.UIThread` from a background thread. If that happens before the main thread touches it, the background
thread becomes the dispatcher's owner. I inferred this from the stack and from the fix below working.

**Who hits it:** GUI terminals that settle their window size while the program starts. It crashed every time in
Ghostty on macOS (2 of 2). tmux never showed it, because a tmux session is already at its final size.

**Workaround in HermitCrab:** `_ = Dispatcher.UIThread;` on the main thread before `AppBuilder.Configure`
(`src/HermitCrab.Tui/Program.cs`). Consolonia could do the same itself in `UseConsolonia` or at the start of
`StartWithConsoleLifetime`, which would fix it for every app.

**Repro, no desktop needed:** `tests/e2e/tui-answering-terminal.py` runs the app in a pty and resizes it during
startup. Without the workaround it crashed 3 of 3 runs; with it, it passed 5 of 5.

## 1. ☑ is treated as a two-cell emoji (a question for Tom, probably not a bug)

**What happens:** Consolonia measures `☑` (U+2611) as **2 cells** and writes it with U+FE0F (emoji presentation)
appended. Measured 2026-11-01 from `TextBlock.Measure` and the raw bytes in a pty, with no tmux involved:

| Text | Measured cells |
| --- | --- |
| `☐` U+2610, `✓` U+2713, `⊘` U+2298 | 1 |
| `☑` U+2611 | 2 |
| `☑` U+2611 + U+FE0E | 1 |
| `🐚` U+1F41A | 2 |

**This is self-consistent.** Consolonia's measured width matches what itasks the terminal to draw, so its own
layout stays aligned. The bent border in HermitCrab came from **our** renderer, which assumes one character is one
cell. I first wrote this up as a Consolonia bug; that was wrong, or at least overstated.

**The question worth asking:** U+2611 has the Unicode `Emoji` property, but its default presentation is text
(`Emoji_Presentation=No`). Should a TUI framework promote it to emoji when the app didn't ask? It costs a cell and
changes the glyph's look, and `☐` and `☑` then differ in width, which suits a checklist badly. It may be deliberate.
Consolonia does honor U+FE0E, so an app can opt out.

**In HermitCrab:** the painter writes `☑` + U+FE0E (`src/HermitCrab.Tui/Host/CellSurface.cs`), which is the right
way to ask for the text form, whatever Tom answers.

## 2. Shift + arrow keys arrive as typed text

**What happens:** Shift+↑ (`ESC [ 1 ; 2 A` from tmux) isn't parsed as a key. The window gets five separate key
events with text input: `[`, `1`, `;`, `2`, `A` (the last one with Shift). In any focused text box, that would
type `[1;2A`.

**Repro:** a `KeyDown` and `TextInput` tunnel handler on the window, then `tmux send-keys S-Up`.

**Impact on HermitCrab:** none today, because the design doesn't use Shift+arrows (⇧↹ is Shift+Tab, which arrives
correctly). It would matter for range selection later.

## 3. Escape then another key within a moment become one Alt+key

**What happens:** Escape followed quickly by ↑ (sent together by `tmux send-keys Escape Up`) arrived as one
`KeyDown` of `Space` with `Alt, Control`, and no Escape at all. Escape on its own, with a pause after it, arrives
as `Key.Escape`, but only once the next byte is late enough.

This is the usual ESC-prefix ambiguity of terminal input, so it may be by design. It's worth asking Tom what
timeout Consolonia uses and whether it can be set. A person pressing Esc then ↑ quickly in HermitCrab's palette
would lose the Esc.

## 4. Borders: partial thickness and corner radius are ignored

**What happens:** a `Border` with `BorderThickness = new Thickness(1, 0, 1, 1)` draws no border at all, not three
sides. `CornerRadius` doesn't round the corners (`┌┐└┘` either way).

**Impact on HermitCrab:** none. The panes are drawn as box-drawing text, which also lets the title sit inside
the top border as the design wants (`╭─ [3] Items · 147 ───╮`). It's probably by design, but it's worth a
sentence in Consolonia's docs.

## Not Consolonia: .NET re-enables terminal echo while a child process runs

This one is for the record, not for Tom. While a child process started with
`ProcessStartInfo.RedirectStandardInput = false` runs, .NET puts the terminal back in its original mode, with
echo and line buffering on. Every check HermitCrab ran did that, so keys typed during a check were echoed over
the screen. Fixed in `CliRunner`, which now always redirects stdin and closes it when there's nothing to send.
`CliRunnerTests` and `tests/e2e/tui-smoke.sh` both cover it.
