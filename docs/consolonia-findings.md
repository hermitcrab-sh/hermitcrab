# Consolonia findings

Things found while building HermitCrab's TUI on Consolonia `12.1.4.14-alpha.2913` (Avalonia 12.1.4). **John reviews
these first; nothing goes upstream until he approves** (decided 2026-10-29).

All were seen on macOS 27 in tmux 3.x (`TERM=tmux-256color`, truecolor). Windows Terminal and SSH are still to try.

## 1. ☑ is drawn as an emoji, two cells wide

**What happens:** a `TextBlock` holding `☑` (U+2611, BALLOT BOX WITH CHECK) is written to the terminal as `☑️`,
with U+FE0F (emoji presentation) appended. Terminals draw that two cells wide, so everything after it on the row
moves one column right. In HermitCrab that bent the Items pane's right border on every ticked manual step.

U+2611 has the Unicode `Emoji` property, but its default presentation is text. Adding FE0F changes what was
asked for. `☐` (U+2610) and the other state glyphs (`✓ ✗ ⊘ ~`) are left alone.

**Workaround in HermitCrab:** the painter writes `☑` followed by U+FE0E (text presentation). That draws one cell
wide and aligned (`src/HermitCrab.Tui/Host/CellSurface.cs`).

**Repro:** `new TextBlock { Text = "☑ x" }` in a Consolonia window, then capture the terminal output:
`tmux capture-pane -p` shows `☑️ x`.

**The same happens to 🐚** (U+1F41A). That glyph is emoji-presentation already, so drawing it double-width is
right. The design keeps it out of the list views anyway.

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
