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

First built from text (an `ItemsControl` of rows, card edges as box-drawing text); since rebuilt on Consolonia's
controls, below (findings 10 and 11). Two notes from the text version still hold for any view:

- **A value set on an element in XAML beats any style**, so a glyph or colour a later style must change has to come
  from a style too.
- **Setting a styled property to its default raises no change.** A board column whose `Group` is `Drifted` (the
  enum's first value) never ran its change handler, so it applies its class once at construction too.

The wrapping difference above (Avalonia breaks after `-` and `/`, the renderer only at spaces) shows in the narrow
split and the board drawer too, on long fix paths.

## The overlays in XAML (2026-11-06): nothing new for Tom

*Superseded by "The overlays on Consolonia's controls" below: the overlays are now Popups, not a canvas.*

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

## The wide Status screen on Consolonia's controls (2026-11-06) — for John first, not filed

The foundation and the wide Status screen now use Consolonia's controls (`ListBox`, `TreeView`, `TabStrip`,
`ScrollViewer`, `TextBox`), restyled to HermitCrab's tokens. Read against Consolonia `main` at 00c26a3 (2026-11-06);
the package is `12.1.4.14-alpha.2913`. Each gap has a small, labelled workaround in HermitCrab so this work isn't
blocked; none needs Consolonia changed before it can merge.

### 7. No theme for `TabStrip` / `TabStripItem`

**What's missing:** Consolonia's themes (Modern and TurboVision) have control themes for `TabControl` and `TabItem`,
but none for `TabStrip` or `TabStripItem`. Avalonia finds a control's theme by its exact type, so a `TabStrip` gets
no template and draws nothing.

**Minimal repro:** in any Consolonia app with `ModernTheme`,
`<TabStrip><TabStripItem Content="One" /><TabStripItem Content="Two" /></TabStrip>` renders blank.
(`grep -rn TabStrip src/Consolonia.Themes` finds only `TabStripPlacement`.)

**What HermitCrab would use:** a `TabStrip` theme like `TabControl`'s header row, and a `TabStripItem` theme like
`TabItem`'s, so a bar of tabs that isn't a `TabControl` (HermitCrab's machine tabs and view tabs, which switch
the whole screen) looks like Consolonia's.

**Workaround in HermitCrab (temporary):** our own `TabStrip` and `TabStripItem` control themes in
`src/HermitCrab.Tui/Styles/HermitCrab.axaml`, marked with a pointer to this finding. We'd keep restyling the
colours either way; only the templates would go.

### 8. A `ScrollViewer` theme of your own loses ↑↓ scrolling, and the stock one gives up a row and a column to focus

**What's missing:** two things in `Templates/Controls/ScrollViewer.axaml` and
`Helpers/ScrollViewerExtensions.cs`:

1. Avalonia's `ScrollViewer` scrolls only on PgUp/PgDn. Consolonia adds ↑↓←→ through the attached property
   `ScrollViewerExtensions.ScrollOnArrows`, set by its `ScrollViewer` theme, but the class is `internal`. A theme of
   your own can't set it, so it must be `BasedOn` Consolonia's to keep arrow scrolling.
2. When the `ScrollViewer` is focusable, the template's bottom-right corner shows a `+` caret
   (`CaretControl IsVisible="{TemplateBinding Focusable}"` in `PART_Root`'s row 1, column 1). With no horizontal
   scroll bar, that one-cell `TextBlock` still sizes the `Auto` row and column, so a focusable scroll viewer gives up
   its last row and right-hand column to the corner.

**Minimal repro:** `<ScrollViewer Focusable="True" HorizontalScrollBarVisibility="Disabled"><TextBlock Text="…many
lines…" /></ScrollViewer>` in a bordered panel: the text stops one row short of the border, a `+` sits in the
corner, and a style can't hide it (the template binding outranks a style).

**What HermitCrab would use:** `ScrollOnArrows` made public (or arrow scrolling built into the theme's
`ScrollViewer` without the attached property), and the focus corner shown only when both scroll bars are, or
switchable off by a public property.

**Workaround in HermitCrab (temporary):** the `HcPaneScroller` theme in `Styles/HermitCrab.axaml` is `BasedOn`
Consolonia's `ScrollViewer` theme, which keeps `ScrollOnArrows`, and replaces only the template with the content
presenter and the vertical scroll bar. Confirmed in the tests: ↓ and j scroll the diff a line at a time
(`WideStatusViewTests.A_long_diff_scrolls_in_its_scroll_viewer_and_says_where_it_is`).

### 9. `ThemeTransparentBrush` is used by Modern but defined only by TurboVision

**What's missing:** the shared templates (`ListBoxItem`, `Button`, `Popup`, `CalendarItem`) set
`Background="{DynamicResource ThemeTransparentBrush}"`, with the comment "used to make hit test visible". Only the
TurboVision palettes define that key; Modern's `ModernColors.axaml` doesn't. Under `ModernTheme` the background
resolves to nothing, so the blank cells of a list row don't take a click.

**Minimal repro:** a `ListBox` under `ModernTheme` with short items, then click to the right of an item's text:
the row isn't selected. The same thing, seen in HermitCrab's tests: a click on the blank lines of a scroll viewer
with no background went through to the pane behind it, so the pane didn't take focus, until its theme gave it
`Background="Transparent"` (`Clicking_a_pane_focuses_it_and_clicking_a_row_selects_it`).

**What HermitCrab would use:** the key in Modern's palette too.

**Workaround in HermitCrab:** our list and tab themes use `Transparent` for those backgrounds. It isn't a colour
choice, so it doesn't break HermitCrab's rule about colours going through tokens.

### 10. No dashed line style for a border

Found rebuilding the board on controls (2026-11-06).

**What's missing:** the design draws a can't-check card with a dashed border (`┄`/`┆`). Consolonia's `LineBrush`
offers `LineStyle` `SingleLine`, `DoubleLine`, `Bold`, `Edge` and `EdgeWide` (read from the package's metadata,
`Consolonia.Controls.Brushes.LineStyle`); there's no dashed style, so a `Border` can't draw one.

**Minimal repro:** none needed: `<Border BorderThickness="1"><Border.BorderBrush><console:LineBrush
LineStyle="…" /></Border.BorderBrush></Border>` has no value that draws `┄┄┄`.

**What HermitCrab would use:** a `Dashed` (and perhaps `DashedBold`) `LineStyle`, drawn with `┄ ┆` (and the
rounded or square corners the other styles use), for a card's border in a `ListBoxItem` theme.

**Workaround in HermitCrab (temporary):** nothing drawn by hand. A can't-check card's border is solid, set apart
by its colour (neutral-700) and the dimmed text the design also asks for (a style beside `HcCard` in
`Views/Board/BoardColumnView.axaml`). When a dashed style exists it's one setter.

### 11. `LineSeparator` doesn't redraw when its `Brush` changes

Found building the narrow split on controls (2026-11-06).

**What happens:** the narrow layout's detail split is Consolonia's `LineSeparator` (a full-width `─` rule), neutral-800,
turning accent when the detail has focus, by a style on a class (`LineSeparator#Rule.active`). The style applies
(`Brush` changes) but the rule keeps its old colour until something else makes it redraw. A brush set before its
first render shows correctly. My guess, not read in the source: `BrushProperty` isn't registered with
`AffectsRender<LineSeparator>`.

**Minimal repro:** a `<console:LineSeparator Name="Rule" Orientation="Horizontal" Brush="Gray" />` in a window, and a
key that runs `Rule.Brush = Brushes.Red`: the line stays gray. Seen in HermitCrab's test console, which captures each
frame: `NarrowStatusViewTests.Tab_focuses_the_split_which_takes_the_accent_and_scrolls_itself` fails without the
workaround (a mutation run removing it: the rule stayed `#3f424d`, neutral-800, with the detail focused).

**What HermitCrab would use:** `AffectsRender<LineSeparator>(BrushProperty, OrientationProperty)` in the control's
static constructor.

**Workaround in HermitCrab (temporary):** `Rule.InvalidateVisual()` after setting the class
(`Views/Board/NarrowDetail.axaml.cs`, labelled with this finding).

### What worked as hoped

- **Theming by palette.** Consolonia's controls take every colour from a dozen `Theme*Brush` keys. HermitCrab
  defines each one as one of its own tokens in `Application.Resources` (`TuiApp.ConsoloniaPalette`), which are found
  before the theme's. So the controls not restyled here (scroll bars, check boxes, menus) are already in
  HermitCrab's colours.
- **Text input follows key handling.** Consolonia raises `TextInput` only for a `KeyDown` nobody handled
  (`ConsoleWindow.ConsoleOnKeyEvent`), so the window's tunnel handler can hold every key back through
  `LeakedEscapeFilter` and hand the released ones to the focused control itself. That is how a leaked `[1;2F` is
  kept out of a text box.
- **Mouse.** A click focuses the control under it (Avalonia's `FocusManager` on pointer press) and selects a list
  row, so clicking a pane moves the focused pane.

## The overlays on Consolonia's controls (2026-11-06) — for John first, not filed

The `^p` palette, the `:` completions, the fix confirmation and the `?` help (`src/HermitCrab.Tui/Views/Overlays/`)
are now `Popup`s built from Consolonia's controls: a `TextBox` and a `ListBox` for the palette, a `ListBox` placed
on the command line's `TextBox` for the completions, a focusable `ScrollViewer` and two `Button`s for the
confirmation. Consolonia's window has no native popups (`ConsoleWindowImpl.CreatePopup` returns null), so Avalonia
hosts each one in the window's `OverlayLayer` (an `OverlayPopupHost`). That suits a terminal well: the popups draw
over the screen, take clicks and focus, and every key still tunnels through the window's handler, so the
leaked-escape filter (finding 2) guards the popups' text boxes too.

No new Consolonia bugs. One thing I first took for one, for the record: a click on the fix confirmation's button
after the dialog had been closed and opened again seemed to fall through the popup. It was the test: it clicked as
soon as a frame showed the button, which could be the previous dialog's last frame, before the new one had opened.
Waiting for the dialog to be open and drawn, plain `Popup`s (opened and closed with `IsOpen`) take every click
(`OverlayViewTests.The_answer_buttons_cancel_and_apply_when_clicked`).

### Notes, not Consolonia's

- **No dialog control in this package.** `Consolonia.Controls` has none, so the confirmation is a `Popup` with the
  shared `Pane` for its frame and title. If Consolonia has a dialog host on `main`, HermitCrab would use it.
- **`ScrollViewer` has no Home/End** (Avalonia's, as the Log found; see "Not Consolonia" below). The
  confirmation's scroll viewer handles them itself (`ConfirmDialog`).
- **Finding 12 reaches the palette too:** its query box shows "Search commands…" as a placeholder, so its style sets
  `BorderBrush` to the placeholder's colour, as the Spec repo field does (`Views/Overlays/OverlayStyles.axaml`).
- **A list bound both ways clears its selection when its items are replaced, and writes that back.** The `:`
  completions are a new list on every keystroke, so `CommandLineViewModel.Refresh` now sets the selection after
  raising the new list, not before; otherwise the ghost text vanished.

## Settings, the Log and startup on Consolonia's controls (2026-11-06) — for John first, not filed

Settings (`ListBox`, `CheckBox`, `TextBox`), the Log (a focusable `ScrollViewer`) and the startup screens
(`ProgressBar`, `Button`) on Consolonia's controls (`src/HermitCrab.Tui/Views/Settings`, `Log`, `Startup`). Read
against Consolonia `main` at bbd2a09 (2026-11-06); the package is still `12.1.4.14-alpha.2913`. One gap, with a
one-line workaround; the rest are notes.

### 12. `TextBox` draws its placeholder in `BorderBrush`, not `PlaceholderForeground`

**What's missing:** Consolonia's `TextBox` template (`Templates/Controls/TextBox.axaml`) gives the watermark
`TextBlock` `Foreground="{TemplateBinding BorderBrush}"`. Avalonia's `TextBox` has a `PlaceholderForeground`
property for exactly this, and Consolonia's own `ComboBox` template uses it (`ComboBox.axaml`), but the `TextBox`
template ignores it.

**Minimal repro:** `<TextBox PlaceholderText="hint" PlaceholderForeground="Red" BorderBrush="Blue" />` under
`ModernTheme`: the hint is blue. Change `BorderBrush` and the hint changes colour with it.

**What HermitCrab would use:** `Foreground="{TemplateBinding PlaceholderForeground}"` on the watermark (with the
theme setting a default, as the `ComboBox` theme does), so the placeholder colour and the border colour are separate.
HermitCrab's text box has no border of its own, so the two don't clash today; a bordered one would have to choose.

**Workaround in HermitCrab (temporary):** the Spec repo field's style sets `BorderBrush` to neutral-600, the
placeholder's colour (`Views/Settings/SettingsView.axaml`, `TextBox.field`). It draws no border
(`BorderThickness="0"`; the frame round it is a `Border` of ours), so nothing else changes.

### Notes for John

- **`CheckBox` symbols are theme keys, which is the right shape.** Consolonia's `CheckBox` draws its box from
  `ThemeCheckBoxNotSelectedSymbol` / `ThemeCheckBoxSelectedSymbol`: Modern's are `☐` and `🗹`, TurboVision's `[ ]`
  and `[x]`. The design wants `[ ]` / `[x]`, so Settings defines those two keys in its own resources and the stock
  `CheckBox` theme does the rest; a click toggles it through `IsChecked`, bound both ways. (Whether `🗹` takes two
  cells, as `☑` does in finding 1, wasn't measured.)
- **No `ToggleSwitch` theme in the package we use.** `main` has `Templates/Controls/ToggleSwitch.axaml`; the
  `12.1.4.14-alpha.2913` package doesn't, so a `ToggleSwitch` there draws nothing (Avalonia finds a theme by
  exact type, as with `TabStrip` in finding 7). Not needed: the design's settings are check boxes. It arrives with
  the next package.
- **`DataGrid` is a separate package** (`Consolonia.Controls.DataGrid` on `main`). Not used: the backends table is
  rows of a `ListBox` (a `Grid` of columns in each), because one selection runs through the backends, the toggles
  and the field below them, and `j`/`k` move through all of them.
- **`ProgressBar` with `IsIndeterminate` is Consolonia's busy indicator,** a block sweeping a `░` track, and it
  animates in the terminal as is. The loading screen shows it under the spinner line, coloured through its
  `BorderBrush`.
- **A `Button` click is delayed a quarter second** (`ButtonExtensions.DelayPress`, 0.25 s in the theme), so the
  press shows. Worth knowing in tests: a click on Try again loads a moment later.

### Not Consolonia: `ScrollViewer` doesn't take Home and End

Avalonia's `ScrollViewer.OnKeyDown` handles PgUp/PgDn only (Consolonia adds the arrows, finding 8). The Log's
Home/End (and g/G, delivered as them) are a two-case key handler in `LogView.axaml.cs` calling `ScrollToHome` and
`ScrollToEnd`.

## Not Consolonia: Avalonia's lists don't page

`ListBox` and `TreeView` lay out their rows in a `VirtualizingStackPanel`, whose keyboard navigation handles ↑↓,
Home and End but not PgUp/PgDn (`VirtualizingStackPanel.GetControl` has no case for them; the plain `StackPanel`
has). So in a list PgDn does nothing. HermitCrab keeps PgUp/PgDn as the shell's on its list panes (ten rows, as
before; `ShellViewModel.OwnerOf`), and lets the detail and diff scroll viewers page themselves. For Avalonia, not
Tom; John may want it on the list anyway.

## Not Consolonia: .NET re-enables terminal echo while a child process runs

This one is for the record, not for Tom. While a child process started with
`ProcessStartInfo.RedirectStandardInput = false` runs, .NET puts the terminal back in its original mode, with
echo and line buffering on. Every check HermitCrab ran did that, so keys typed during a check were echoed over
the screen. Fixed in `CliRunner`, which now always redirects stdin and closes it when there's nothing to send.
`CliRunnerTests` and `tests/e2e/tui-smoke.sh` both cover it.
