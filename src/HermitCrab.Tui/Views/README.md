# The XAML views

HermitCrab's TUI is moving from the cell renderer (`Render/`, painted by `Host/TuiWindow`) to real Consolonia
controls and XAML. Until the cut-over the renderer stays the default; `HERMITCRAB_TUI=xaml` opens
`Views/Shell/ShellWindow` instead.

## How the views work

- **The view models own behaviour and state.** Keys, the focused pane, the selection, scroll offsets, overlays and
  the layout all live in `HermitCrab.Ui` (`ShellViewModel`, `StatusViewModel`, …). `ShellWindow` hands every key to
  `ShellViewModel.HandleKeyAsync`, through `Host/KeyTranslator` and `Shell/LeakedEscapeFilter`, exactly as
  `TuiWindow` does, so the view-model tests cover the XAML UI's keys too.
- **The views present that state, one way.** Bind to `Selected`, `Focus`, `DetailScroll`, `Layout`… and never write
  back. No control takes keyboard focus (`ScrollViewer` is unfocusable in `Styles/HermitCrab.axaml`; nothing uses
  `ListBox`). A selected row is styled from `IStatusRow.IsSelected`, which `StatusViewModel` sets.
- **Two exceptions, both presentation:** a pane clamps its scroll offset to what it holds and writes the clamped
  value back (`Controls/PaneScroll`), as the renderer does; and the Items list keeps its own first visible row.
- **Colours only through tokens.** `{DynamicResource Hc.…}` in XAML; a colour that depends on data goes through a
  converter in `Styles/Converters.cs`, which looks up a token (`Theme.Brush`). No colour values anywhere.
- **Compiled bindings only** (`x:DataType` on every view and template), no reflection: the TUI ships as Native AOT.
- **What isn't built yet falls back.** `Views/Shell/XamlCoverage` says which screens the XAML draws; for the rest,
  `ShellWindow` paints the cell renderer in the same window. Each hunt widens `XamlCoverage` as its screens land.

## Where things go

| Folder | What | Who |
| --- | --- | --- |
| `Controls/` | Reusable controls: `Pane` (the framed pane with an inset title and caption), `PaneScroll`, `BusySpinner`, `FillLine` (a glyph repeated across a row: rules, card edges) | shared; add, don't fork |
| `Styles/` | `HermitCrab.axaml` (the `Pane` theme, text/row/hint classes) and `Converters.cs` | shared; add, don't fork |
| `Views/Shell/` | `ShellWindow`, `TabBar`, `CommandRow`, `StatusBar`, `XamlCoverage` | foundation; the cut-over removes the fallback |
| `Views/Status/` | The wide Status screen and its five panes, `DetailSplit`, and `ItemRows` (the list itself, framed by `ItemsPane` when wide and bare when narrow) | foundation |
| `Views/Board/` | The board view (`v`) and narrow/compact Status layouts | hunt: narrow, compact and board |
| `Views/Overlays/` | Palette, `:` command line and completions, confirm, help, `/` filter, compact detail | hunt: overlays |
| `Views/Settings/` | Settings (`,`): Sections, the form (backends table, toggles, the Spec repo field), help | hunt: Settings, Log and startup |
| `Views/Log/` | The Log (`L`), following the end or scrolled by `LogScroll` | hunt: Settings, Log and startup |
| `Views/Startup/` | Loading, the first-run welcome and the load error, before there's a shell; words from `StartupRenderer.Content` | hunt: Settings, Log and startup |

A parallel hunt that needs a shared style or converter adds it to `Styles/` (keep additions small and named by
role, so two hunts' additions merge cleanly) and a shared control to `Controls/`.

## Testing

`tests/HermitCrab.Tui.Tests/Xaml/` renders the real views into a capturing Consolonia console (`TestConsole`,
a `ConsoleBase` over Consolonia's `DummyConsoleOutput`) on a UI thread of its own (`XamlHost`), and asserts on the
cells: text and colours. Keys are pressed through the console, so they take Consolonia's input path. The tmux
scripts (`tests/e2e/tui-screenshot.sh`, `tui-smoke.sh`) still run the real binary in a real terminal.
