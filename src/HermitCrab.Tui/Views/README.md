# The XAML views

HermitCrab's TUI is moving from the cell renderer (`Render/`, painted by `Host/TuiWindow`) to Consolonia's controls
and XAML: "the whole point of switching to Consolonia is to use its tools and capabilities". Until the cut-over the renderer stays the default; `HERMITCRAB_TUI=xaml` opens
`Views/Shell/ShellWindow` instead.

## How the views work

The wide Status screen is built from Consolonia's controls: a `ListBox` for `[1] States` and `[3] Items`, a `TreeView`
for `[2] Repo`, focusable `ScrollViewer`s for `[4]` and `[5]`, `TabStrip`s for the machines and views, and a `TextBox`
for the `:` and `/` lines. The controls own keyboard focus, moving, scrolling and typing; the view models own what
the screen means (which item is selected, which groups are folded, the filter, every command). **The next three
hunts (overlays as Popups; Settings, Log and startup; narrow, compact and board) build on the same rules.**

### View models that controls can bind to (`HermitCrab.Ui`)

- **Collections are updated in place, never replaced.** `StatusViewModel.Rows` is one `ReadOnlyObservableCollection`
  for the screen's life; `SyncRows` brings it up to date with removes, moves and inserts, never a reset, so a
  `ListBox` keeps its containers, focus and selection. `RepoTreeViewModel.Nodes` (and `RepoNode.Children`) work the
  same way, keyed by file. Do the same for any list a control shows (the Log's lines already are).
- **A selection is bound both ways, and what a control sets is the user's choice.** `ListBox.SelectedItem` binds
  `Status.Selected` `TwoWay`. A write from the control ends the screen's own "stay on the first row" pick (the
  spike's bug), exactly as `j` did. But a list clears its selection while the row under it moves, and that isn't a
  choice: `Selected` refuses writes made during `SyncRows` and raises `Selected` again afterwards, so the control
  re-selects the row (`ControlBindingTests`). `SelectedGroup` (the States list) and `RepoTreeViewModel.Selected`
  (the tree) are settable the same way: choosing a state selects its header, choosing a file selects its item.
- **The focused pane follows keyboard focus, both ways.** `ShellViewModel.Focus` stays the pane that has focus:
  `WideStatusView` sets it when a control in a pane gets focus (a click, a list moving between rows), and focuses the
  pane's control (the selected row's container, for a list or tree) when the view model changes it (Tab, 1–5, ↵,
  Esc). The pane's accent border binds to `Focus`, so it stays on the pane while the `:` line has the keys.
- **Scrolling belongs to the controls.** The panes' `ScrollViewer`s own their offsets (`Controls/ScrollCaption`
  reads one for the `3–10/24` caption), and so do the narrow split's, the compact detail's and the Log's.
  `ShellViewModel.DetailScroll`, `DiffScroll` and `LogScroll` remain only for the renderer.
- **Settings' rows are observable too.** `SettingsViewModel.Rows` is one collection for the screen's life (the
  backends are inserted above the general settings once probed), `Selected` and `SelectedSection` are settable both
  ways, and each `SettingRow` is an `ObservableObject`: a `CheckBox` binds `IsOn` (setting it saves the preference),
  and the Spec repo's `TextBox` binds `Field`, which takes typing only while the row is being edited (`Draft`,
  mirrored as `SettingsViewModel.Editing`).
- **`ShellViewModel` keeps every command.** `HandleKeyAsync` still does what each key means, and the renderer (still
  the default) and the unconverted screens use all of it. The converted screen uses it for the shell's keys only.

### Key routing (`Views/Shell/ShellWindow.axaml.cs`)

```mermaid
graph LR
  T[terminal key] --> W[ShellWindow tunnel handler<br/>marks it handled]
  W --> K[KeyTranslator]
  K --> F[LeakedEscapeFilter<br/>holds or drops a leaked sequence]
  F -->|each released key| O{ShellViewModel.OwnerOf}
  O -->|Shell: commands, Tab, 1-5, Enter, Esc| H[HandleKeyAsync]
  O -->|Control: moving, scrolling, typing| D[Deliver: our own KeyDown or TextInput<br/>to the focused control; j/k as Down/Up]
```

- **Every key is caught first**, in the window's tunnel handler, and marked handled, so Consolonia raises no text
  input of its own (it only does for an unhandled `KeyDown`). The workarounds stay in front: `KeyTranslator` and
  `LeakedEscapeFilter` (findings 2, 3), and the `Dispatcher.UIThread` claim at startup (finding 0).
- **`ShellViewModel.OwnerOf` decides who has each key.** On the Status list in every layout: ↑↓ j/k Home/End are
  the focused control's, plus ←→ h/l in the Repo tree and PgUp/PgDn in the detail and diff (and the narrow split);
  everything else is the shell's, PgUp/PgDn on a list included (Avalonia's lists don't page;
  docs/consolonia-findings.md). On the board, ↑↓ j/k Home/End are the focused column's list's, and h/l ←→ between
  columns the shell's. The compact layout's full-screen detail scrolls itself; esc, ↵ and q close it. On the `:` and `/` lines: typed
  characters, ←→ Home/End and a Backspace with text are the text box's; Enter, Esc, Tab, ↑↓ and Backspace on an
  empty line are the shell's. On Settings, ↑↓ j/k Home/End are the form list's (␣ ↵ esc and PgUp/PgDn the shell's),
  and while the Spec repo is edited its text box types as the `:` line's does. On the Log, ↑↓ j/k PgUp/PgDn
  Home/End g/G are its scroll viewer's. Every other screen hands every key to the shell, as before. A hunt that converts a
  screen widens `OwnerOf` for it and tests the rule in `ControlBindingTests`.
- **The control's keys are delivered as events we raise ourselves** (`Deliver`) on the focused control: a character
  as `TextInput` into a text box, a named key as `KeyDown`, and j/k (h/l in the tree, g/G in the Log) as ↓/↑ (←/→,
  Home/End). So nothing
  reaches a control except through the filter: a leaked `[1;2F` can no more type into a text box than fix a group.
  A control hidden since it took focus gets nothing; the key goes to the shell.
- **Why not `KeyBinding`s:** a gesture matches a `Key`, and a terminal sends `?`, `:` and other punctuation with
  no `Key` at all (only a symbol), with Shift as the symbol's case. And a binding would act before the escape filter
  had decided whether the key was real. The view model's command table, matched on the translated `KeyPress`, does
  both.

### Look (`Styles/HermitCrab.axaml`, `Program.cs`)

- **Consolonia's palette is HermitCrab's tokens.** Consolonia's controls take every colour from a dozen
  `Theme*Brush` keys; `TuiApp.ApplyTheme` defines each as a token in the application's resources, which are found
  before the theme's (`TuiApp.ConsoloniaPalette`). A control nobody restyled is already in HermitCrab's colours.
- **Control themes, keyed by type, for the controls the design shapes**: `ListBox`/`ListBoxItem` (no frame, the
  accent-900 band, a scroll bar only when needed), `TreeView`/`TreeViewItem` (a ▾/▸ fold chevron and a two-cell
  indent in place of the renderer's `├─` branches), `TabStrip`/`TabStripItem` (Consolonia has none, finding 7),
  `HcPaneScroller` (a pane's `ScrollViewer`, finding 8), and the `TextBox.line` class. Selected text colours are
  styles on `ListBoxItem:selected` and `TreeViewItem:selected`.
- **`Pane` is a `HeaderedContentControl`**: the header in the top border, the caption at its right, the accent
  border while `IsActive`. `Title` sets the header for the panes that only need text.
- **Colours only through tokens**, as before; `Transparent` backgrounds (which make a row's blank cells clickable)
  aren't a colour.

### For the hunts that follow

- **Overlays are Popups** (`Views/Overlays/`, done): each view is an `OverlayPopup`, a `UserControl` whose content
  is a `Popup` that `OverlayLayer` opens where the design puts it (`OverlayContentBuilder` gives the cells).
  Consolonia's window has no native popups, so Avalonia hosts them in the window's overlay layer and every key still
  goes through the window's filter. The palette is a query `TextBox` and a `ListBox` over Avalloy's palette; the
  completions are a `ListBox` placed on the `:` line's `TextBox`; the fix confirmation is a focusable
  `ScrollViewer` and two `Button`s bound to `ShellViewModel.ConfirmFixCommand` and `CancelFixCommand`; the help is a
  focusable `ScrollViewer`. The lists in popups never take focus: typing stays in the text box, and ↑↓ move the
  selection through the view model (bound both ways), as Avalloy's palette does. `OwnerOf` gives the palette's
  query box its typing and the confirmation's scroll viewer its scrolling; the overlay's focus target gets focus
  through `ShellWindow.FollowFocus` and gives it back to the pane when it closes. A test that clicks in a popup
  must wait for it to be open and drawn: a frame still showing the last one takes no click.
- **Settings, Log and startup (built):** Settings is a `ListBox` of Sections and a `ListBox` form whose rows are
  the backends table (a `Grid` of columns per row: one selection runs through the backends, the toggles and the
  field, which a `DataGrid` couldn't share, and the Consolonia package we use has no `DataGrid` theme), `CheckBox`es,
  and a `TextBox` in a frame; under 120 columns the Sections go and the help sits under the form. The Log is a
  focusable `HcPaneScroller` over a virtualized `ItemsControl` that follows the end until scrolled back. Startup
  shows the spinner over Consolonia's indeterminate `ProgressBar`, and the welcome and load error have Try again and
  Quit `Button`s beside r, ↵ and q. Each view's `Follow()` puts keyboard focus in its control; `ShellWindow.FollowFocus`
  asks the one showing.
- **Narrow, compact and board (done):** the narrow and compact list is `ItemsList` with `ShowKind="False"`; the
  narrow split and the compact full-screen detail are one view (`Views/Board/NarrowDetail`): Consolonia's
  `LineSeparator` over a focusable `HcPaneScroller`. `NarrowStatusView` and `BoardView` follow
  `ShellViewModel.Focus` the way `WideStatusView` does. Each board column is a focusable `ListBox` over a
  collection synced in place, its cards `ListBoxItem`s with a bordered theme (`HcCard`; square corners and no
  dashes: findings 4 and 10). A column mirrors the view model's selection in code rather than binding it, since
  the three columns without it would each clear it. The narrow tab bar keeps the views `TabStrip` and shows the
  current view's tab alone; the board's header has the same strip.

The test harness reads focus and selection straight off the window (`WideStatusViewTests.Focused`, `InPane`), clicks
with `TestConsole.Click`, and streams checks into bound controls with `StatusRig.Build(ui: new AvaloniaDispatcher())`.

## Where things go

| Folder | What | Who |
| --- | --- | --- |
| `Controls/` | Reusable controls: `Pane` (a `HeaderedContentControl`: the framed pane with an inset title and caption), `ScrollCaption`, `BusySpinner` | shared; add, don't fork |
| `Styles/` | `HermitCrab.axaml` (the `Pane` theme, Consolonia's controls restyled, text/row/hint classes) and `Converters.cs` | shared; add, don't fork |
| `Views/Shell/` | `ShellWindow`, `TabBar`, `CommandRow`, `StatusBar`, `XamlCoverage` | foundation; the cut-over removes the fallback |
| `Views/Status/` | The wide Status screen and its five panes on controls, `ItemsList` (the `ListBox` of `[3] Items`, and the narrow and compact list), `DetailSplit` | foundation |
| `Views/Board/` | The board view (`v`), the narrow/compact Status layouts with the compact full-screen detail, and the layout switch (`StatusLayouts`) | hunt: narrow, compact and board |
| `Views/Overlays/` | Palette, `:` command line and completions, confirm, help, `/` filter | hunt: overlays |
| `Views/Settings/` | Settings (`,`), wide and narrow: the Sections `ListBox`, the form `ListBox` (backends table, `CheckBox`es, the Spec repo `TextBox`), help | hunt: Settings, Log and startup |
| `Views/Log/` | The Log (`L`): a focusable scroll viewer that follows the end | hunt: Settings, Log and startup |
| `Views/Startup/` | Loading (spinner and `ProgressBar`), the first-run welcome and the load error with their `Button`s, before there's a shell; words from `StartupRenderer.Content` | hunt: Settings, Log and startup |

A parallel hunt that needs a shared style or converter adds it to `Styles/` (keep additions small and named by
role, so two hunts' additions merge cleanly) and a shared control to `Controls/`.

## Testing

`tests/HermitCrab.Tui.Tests/Xaml/` renders the real views into a capturing Consolonia console (`TestConsole`,
a `ConsoleBase` over Consolonia's `DummyConsoleOutput`) on a UI thread of its own (`XamlHost`), and asserts on the
cells (text and colours) and on the controls (focus, selection). Keys and clicks go through the console, so they
take Consolonia's input path. A converted screen is tested for behaviour and the design, not against the renderer
cell for cell; the comparison helpers stay for the screens that still are. The tmux
scripts (`tests/e2e/tui-screenshot.sh`, `tui-smoke.sh`) still run the real binary in a real terminal.
