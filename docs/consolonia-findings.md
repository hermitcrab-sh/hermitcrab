# Consolonia findings

Things found while building HermitCrab's TUI on Consolonia `12.1.4.14-alpha.2913` (Avalonia 12.1.4). **All five were
approved and posted upstream on 2026-11-01; PRs for them are for later.** HermitCrab's workarounds stay until those
land.

| Finding | Upstream |
| --- | --- |
| 0. Resize during startup crashes | https://github.com/Consolonia/Consolonia/issues/703 |
| 2. Unknown keys become typed text; Ctrl/Alt+arrows misdecoded | https://github.com/Consolonia/Consolonia/issues/704 |
| 3. Esc takes a second; Esc then an arrow is misread | https://github.com/Consolonia/Consolonia/issues/705 |
| 1. ☑ as a two-cell emoji (a question) | https://github.com/Consolonia/Consolonia/issues/706 |
| 4. Partial borders and corner radius | https://github.com/Consolonia/Consolonia/issues/707 |

Measured on macOS 27. Windows Terminal and SSH are still to try. The issues carry the measurements and what the
source shows (`main` at 6e5ed61); the sections below are the same evidence with what it meant for HermitCrab.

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

## 2. Keys its terminfo doesn't define arrive as typed text, and some modified keys are misdecoded

Tested 2026-11-01 in a raw pty with no tmux, writing the exact bytes a terminal sends. (My first write-up saw this
only through tmux and blamed Shift+arrows in general; that was too broad.)

| Key (bytes) | `TERM=xterm-256color` | `TERM=xterm-ghostty` | `TERM=tmux-256color` |
| --- | --- | --- | --- |
| Up, app mode (`ESC O A`) | Up | Up | Up |
| Shift+Up (`ESC [ 1 ; 2 A`) | Up + Shift | Up + Shift | **`[` `1` `;` `2` `A`** |
| Shift+End (`ESC [ 1 ; 2 F`) | not run | not run | **ends in `F`** (seen through tmux) |
| Ctrl+Up (`ESC [ 1 ; 5 A`) | **Right + Alt, Shift** | **no event** | `[` `1` `;` `5` `A` |
| Alt+Up (`ESC [ 1 ; 3 A`) | **PageUp + Alt, Control** | **no event** | `[` `1` `;` `3` `A` |

**Two separate things:**

1. **Unknown sequences become typed text (the serious one).** On this Mac, `tmux-256color`, `screen-256color` and
   `screen` have no modified-key capabilities in terminfo, so curses doesn't recognize these sequences. That part
   isn't Consolonia's doing. But Consolonia then drops the ESC and delivers the rest as real `KeyDown` and
   `TextInput` events, so an unknown key types `[1;2A` into a text box and fires any key bound to those letters. I'd
   expect it to swallow an unrecognized sequence. **In HermitCrab, Shift+End in tmux ran a fix and overwrote a file.**
2. **Ctrl+Up and Alt+Up decode to the wrong key.** `xterm-256color` defines them correctly (`kUP5=\E[1;5A`,
   `kUP3=\E[1;3A`) and the results are still wrong, and they differ from `xterm-ghostty`'s, which has the same
   sequences. My guess, not verified: curses assigns extended key codes per terminfo entry, and Consolonia's mapping
   assumes fixed numbers.

**Workaround in HermitCrab:** `LeakedEscapeFilter` drops a leaked sequence whole, and `KeyTranslator` ignores Alt and
Ctrl chords on named keys. These are guards on our side; a fix in Consolonia would protect every app, and it's the
reason this one is worth sending.

## 3. Esc takes a second, and Esc then an arrow is misread

Tested 2026-11-01 in a raw pty, `TERM=xterm-256color`:

| Bytes | Arrives as | When |
| --- | --- | --- |
| `ESC` alone | Escape | about 1030 ms later |
| `ESC`, then Up 50 to 1000 ms later | Space + Alt, Control; the Up is lost | when Up arrives |
| `ESC`, then `j` up to 500 ms later | J + Alt | when `j` arrives |

The second matches ncurses' default `ESCDELAY` of 1000 ms, and the repo never sets it (my guess at the cause; not
tried).

**Impact on HermitCrab:** closing the palette, the command line or the board with Esc takes a second. Pressing Esc
and then another key within that second loses both, because HermitCrab now ignores Alt chords.

## 4. Borders: partial thickness and corner radius are ignored

**What happens:** a `Border` with `BorderThickness = new Thickness(1, 0, 1, 1)` draws no border at all, not three
sides. `CornerRadius` doesn't round the corners (`┌┐└┘` either way).

**Impact on HermitCrab:** none. The panes are drawn as box-drawing text, which also lets the title sit inside
the top border as the design wants (`╭─ [3] Items · 147 ───╮`). It's probably by design, but it's worth a
sentence in Consolonia's docs.

## Found while building the XAML views (2026-11-06) — for John first, not filed

The wide Status screen in XAML (`src/HermitCrab.Tui/Views/`) turned up no new Consolonia bugs. Finding 4 still
applies (the panes have square corners). The spike's `ListBox` troubles (focus and two-way selection) are avoided
by design rather than worked around: nothing takes focus, and rows are an `ItemsControl` styled from the view
model's selection. Two small things worth a sentence to Tom, and one that isn't Consolonia's:

5. **A test console can't raise `Resized`.** Consolonia's `DummyConsole` / `ConsoleBase` make a good headless test
   target: the tests render the real views into a `ConsoleBase` subclass and read each frame from
   `EndFrame(PixelBuffer)` (`tests/HermitCrab.Tui.Tests/Xaml/TestConsole.cs`). `ConsoleBase` has protected raisers
   for keys, text, mouse and focus, but not for `Resized`, so the test console sets `Size` and invokes the event's
   backing field by reflection. A protected `RaiseResized()` would make it supported. The narrow, compact and
   board tests now rely on it (`tests/HermitCrab.Tui.Tests/Xaml/Board/`): resizing across 120 and 60 columns in one
   window works through it, and Consolonia re-lays out correctly each time.
6. **`ConsoleBase`'s constructor sets `Console.TreatControlCAsInput = true`** on the process console, even for a
   console with no terminal behind it (`DummyConsole`). Harmless in HermitCrab's tests, but it's a side effect a
   dummy console might not expect.

**Not Consolonia: word wrap.** Avalonia's text layout wraps by Unicode line breaking, so a long word breaks after
`-` or `/` (`--no-` / `tty`, `.chezmoiscripts/` / `run_onchange_…`). HermitCrab's renderer breaks only at
spaces and hard-cuts longer words. The XAML detail pane therefore wraps a little differently from the renderer.
That's arguably better, and `WideStatusViewTests.Wrapping_breaks_after_a_hyphen_where_the_renderer_breaks_only_at_spaces`
pins it.

### The narrow, compact and board screens (2026-11-06)

No new Consolonia bugs. Finding 4 shaped the board: a card's dashed border (`┄`/`┆`) and rounded corners are text
in a grid (`Controls/FillLine` for the edges), not a `Border`, so they match the renderer exactly; the panes around
them stay square. Three things that are Avalonia's own behaviour, worth knowing when writing these views:

- **A type selector matches the exact type, not subclasses.** `TextBlock.edge` doesn't style a `FillLine`, which
  is a `TextBlock`; `:is(TextBlock).edge` does.
- **A value set on an element in XAML beats any style.** A card side written `Text="│"` couldn't be restyled to
  `┆` for a can't-check card; the glyph has to come from a style for a later style to change it.
- **Setting a styled property to its default raises no change.** A column whose `Group` is `Drifted` (the enum's
  first value) never ran its change handler, so it has to apply its class once at construction too.

The wrapping difference above (Avalonia breaks after `-` and `/`, the renderer only at spaces) shows in the narrow
split and the board drawer too, on long fix paths. The tests mask those regions where it applies.

## The overlays in XAML (2026-11-06): nothing new for Tom

The palette, the `:` completions, the fix confirmation, the help and the compact detail
(`src/HermitCrab.Tui/Views/Overlays/`) turned up no new Consolonia bugs. Notes for John:

- **They're a `Canvas` laid over the screen grid, not `Popup` or `OverlayLayer`.** Each overlay sits at the cell the
  renderer draws it at (the completions anchor on the word being typed), and nothing may take focus, so a canvas in
  the window's own tree is the simplest fit: no light-dismiss, no second top level, no focus scope. `Popup` wasn't
  tried, so this says nothing about how Consolonia handles it.
- **Finding 4 again:** a popup's border is neutral-700, set with a style on the `Pane` template's border. The corners
  are square like every pane's.
- **Not Consolonia: update in the same frame.** The overlay layer first posted its update to the dispatcher, and
  Consolonia could render a frame in between with the new ghost text but the old popup. Updating as the view model
  changes keeps the two in one frame.

## Not Consolonia: .NET re-enables terminal echo while a child process runs

This one is for the record, not for Tom. While a child process started with
`ProcessStartInfo.RedirectStandardInput = false` runs, .NET puts the terminal back in its original mode, with
echo and line buffering on. Every check HermitCrab ran did that, so keys typed during a check were echoed over
the screen. Fixed in `CliRunner`, which now always redirects stdin and closes it when there's nothing to send.
`CliRunnerTests` and `tests/e2e/tui-smoke.sh` both cover it.
