# Avalloy in HermitCrab

HermitCrab uses Avalloy for its TUI (and later its GUI), taking the packages from the **private** Avalloy repo
for now (decided 2026-10-29). This document lists each Avalloy component HermitCrab uses or might use, so the
public-versus-private question can be settled one component at a time before HermitCrab itself goes open source.

**Why it matters:** HermitCrab is MIT and meant to be public. A public repo that depends on a private package
can't be built by anyone else. So before HermitCrab goes public, each private component it uses has to be
**open-sourced, vendored into HermitCrab, or replaced**.

Status below is as of 2026-10-29 (private repo at Release 0.16.0).

## At a glance

| Component | Where it lives | Pure .NET? | HermitCrab use | Needed for |
| --- | --- | --- | --- | --- |
| [Avalloy.Core](#avalloycore) | **Public** repo + nuget.org 0.14; private feed 0.16 | No (Avalonia desktop stack) | Theme tokens, command palette and keys, preferences | TUI MVP |
| [Avalloy.Engine](#avalloyengine) | **Private only** | Yes | Serial fix queue, stall watchdog | TUI MVP (likely) |
| [Avalloy.Themes](#avalloythemes) | **Public** repo + nuget.org 0.14 | No | Token dictionaries; control themes probably not | To evaluate |
| [Avalloy.Secrets](#avalloysecrets) | **Private only** | No (needs Core) | SSH credentials for agentless mode | Phase 2 |
| [Avalloy.FileSystem](#avalloyfilesystem) | **Private only** | Yes | Repo tree pane; remote files | Maybe |
| [Avalloy.Updates](#avalloyupdates) | **Public** repo + nuget.org 0.14 | No | Self-update for the desktop GUI | GUI, later |
| [Avalloy.Icons](#avalloyicons) | **Public** repo + nuget.org 0.14 | Yes | None directly (the TUI uses glyphs) | Comes with Core |
| Avalloy (meta-package) | **Private only** | — | Don't use: it pulls in the previews SDK | — |
| Avalloy.Data, .Postgres, .Turso, .Editing, .Previews, .Previews.Sdk, .IconTool | **Private only** (IconTool public) | — | None | — |
| Avalloy.Terminal.Hosting | Private repo, but an empty folder | — | None | — |

## Avalloy.Core

**Public** (the `avalloy` repo, MIT; on nuget.org at 0.14.0; the private feed has 0.16.0). The public and
private repos have the same source files.

What HermitCrab uses from it, by folder:

| Folder / types | Use in HermitCrab | Design reference |
| --- | --- | --- |
| `Preferences/` — `TokenSchema`, `ResourceTokens`, `ResourceCascade`, `AvalloyTokens`, `Preset`, `PresetCatalog`; `Presets/themes/*.json` | **Every color as a named token**, in one theme preset. HermitCrab ships a Nocturne preset (ground, surface, text, the neutral and accent ramps, a fg/bg pair per item state), and a theme can be swapped without touching views. | `design/README.md` › Design tokens; John's rule: colors only through tokens |
| `Theming/` — `NeutralPalette`, `DefaultNeutralRamp`, `IThemeController`, `ThemeVariantResolver` | The neutral and accent ramps the design is built on (100–900). | Design tokens › Neutral ramp, Accent |
| `Commands/` — `CommandRegistry`, `CommandDescriptor`, `IAlloyCommand`, `CommandPaletteViewModel`, `KeyboardDispatcher`, `GestureParser`, `IKeymapStore`, `KeyboardShortcutsViewModel` | The `^p` command palette, every key binding (`f`, `F`, `⇧A`, `d`, `r`, `R`, `␣`, `v`, `↹`, `/`, `:`), remappable keys in Settings › Keys, and the `?` key help. | Screens 3 (palette), Interactions; Settings › Keys |
| `Preferences/` — `PreferencesService`, `AppearancePrefs`, `IPreferencesModel`, `PreferencesLocation`, `DebouncedFileWatcher` | Persisting the Settings screen (group by, check on launch, confirm Fix all, commit ticks, show ok expanded, spec repo path). | Screen 6 (Settings) |
| `Services/`, `AvalloyApp` | Logging and dependency-injection wiring for the TUI host. | — |
| `Cli/` — `CliRunner`, `CliResult` | **Already copied** into `HermitCrab.Engine/Processes` (the engine must not reference Avalonia). See tracker item TWD-TODO-0TGBJV about a shared UI-free package. | — |

Not used, but carried along as dependencies: `ShellWindow`, `ShellDialog`, `WindowPlacement`, `WindowGeometry`
(desktop windows), the icon pipeline and Svg rendering, the Fluent theme.

**What the TUI views use today (2026-10-31):**

| Avalloy type | Where | For |
| --- | --- | --- |
| `PresetCatalog`, `TokenSchema`, `ResourceCascade` | `HermitCrab.Tui/Program.cs` | Load the embedded `hermitcrab-nocturne` preset and put every token in the app's resources. The views name tokens only (`HermitCrab.Tui/Render/Tokens.cs`); a test holds every token to the preset. |
| `CommandPaletteViewModel`, `PaletteItem` | `HermitCrab.Ui/Shell/ShellViewModel.cs` | The `^p` palette's filtering, selection and run-then-close order. Its rows come from HermitCrab's own command table. |
| `PreferencesService<T>`, `IPreferencesModel`, `PreferencesLocation` | `HermitCrab.Ui/Settings`, `HermitCrab.Tui/Program.cs` | The Settings screen's `preferences.json`: loaded at start, saved as it changes (debounced), and saved on quit. The location is Avalloy's for the app; `HERMITCRAB_PREFS_DIR` overrides it. On macOS that folder ignores `$HOME`, so the test scripts set the variable. |

**Not used, and why:** `CommandRegistry` and `KeyboardDispatcher`. In a terminal, keys don't arrive the way
the dispatcher expects:
- `?` and `:` come with no `Key` at all, only a `KeySymbol`, so a `KeyGesture` can't name them.
- `Mod+` resolves to Cmd on macOS, and a terminal never sees Cmd.
- The registry wants one DI-resolved class per command.

HermitCrab keeps one command table instead (`ShellCommand`: id, label, key, can-run, run). That table feeds the
keys, the palette and the `?` help. Settings › Keys (remappable keys) would need a terminal-aware gesture form
before the dispatcher fits.

**Open questions for the TUI:**

1. **Desktop dependencies inside a terminal app — answered 2026-10-31: no clash.** Core references
   `Avalonia.Desktop`, `Avalonia.Themes.Fluent` and `Svg.Controls.Skia.Avalonia`. The spike and then the TUI
   (Consolonia 12.1.4.14-alpha.2913 + Avalloy.Core 0.19.2, both on Avalonia 12.1.4) build and run together on
   macOS. The cost is only size: Skia's native libraries ship unused. Still to check: Windows Terminal and SSH.
2. **Where settings live — decided 2026-10-29: Avalloy's.** Settings are Core's `preferences.json`, under
   `~/Library/Application Support/<app>` or `%APPDATA%\<app>`, not the design's
   `~/.config/hermitcrab/config.yaml`. The Settings screen's hint shows the real path.
3. **Avalonia version.** Core is built on Avalonia **12.1.0**. Consolonia's stable release (12.0.3.14) declares
   Avalonia `>= 12.0.3`, so NuGet will accept 12.1.0, but whether Consolonia *works* on 12.1 is untested.
   Consolonia also has `12.1.4.14-alpha` builds on Avalonia 12.1.4. The spike tries both.
4. **Native AOT — answered 2026-11-06: works, except `PreferencesService`.** HermitCrab ships as one native
   binary (`dotnet publish src/HermitCrab.Cli -r osx-arm64`, 16.7 MB, no .NET runtime), and Core, Consolonia and
   Avalonia compile and run under AOT. The only trim and AOT warnings in the whole build are Core's
   `PreferencesService<T>`: it calls `JsonSerializer.Serialize<T>`/`Deserialize<T>` with reflection and builds a
   `JsonStringEnumConverter`, and its constructor can't take a `JsonTypeInfo<T>` or `JsonSerializerContext`. As
   published, the TUI crashed at start (reflection-based JSON is off under AOT); with it back on, the trimmer
   stripped the settings' properties and every setting read as its default. **Fixed by Core 0.20.0**, whose
   `PreferencesService<T>(baseDir, IJsonTypeInfoResolver, …)` takes a source-generated context
   (`HermitCrabPreferences.JsonResolver`); HermitCrab is on it, with no reflection JSON and no AOT warnings at all.
   One trap on that path: the JSON source generator can't see properties CommunityToolkit generates from
   `[ObservableProperty]` *fields*, so such a model saves as `{}`. The settings use `[ObservableProperty]` on
   partial properties instead, and `SettingsViewModelTests` and `tests/e2e/tui-smoke.sh` check the file's contents.
   Skia's native libraries aren't needed by the native binary either: it runs alone in an empty folder.
5. **Which package — answered 2026-11-06: `Avalloy.Base`.** Avalloy 0.23.0 split Core into `Avalloy.Base`
   (Avalonia's base package only: preferences, presets and `ResourceCascade`, the palette, keymaps) and
   `Avalloy.Desktop` (the shell, controls, themes), on top of a plain-.NET `Avalloy.Common`. HermitCrab's Ui and Tui
   reference `Avalloy.Base` 0.23.0 alone, with no code changes, and the AOT publish no longer writes Skia, HarfBuzz
   or AvaloniaNative next to the binary. The GUI, when it comes, takes `Avalloy.Desktop`.

**Before HermitCrab goes public:** `Avalloy.Base` has to be restorable without the private feed. HermitCrab now
takes Base (not Core), which is published only to the private feed that `NuGet.config` points at with a read-only
token. So publish Base (and `Avalloy.Common` under it) somewhere public, such as nuget.org, pin that version,
and remove the private source and its token from `NuGet.config`. Otherwise vendor or replace what HermitCrab uses
from Base.

## Avalloy.Engine

**Private only.** Pure .NET, with no Avalonia and no package dependencies.

Public types: `CommandLoop` (a serial command queue drained on a background task; a throwing command goes to
an error sink), `ScopeActor<TRun>`, `StallWatchdog` with `StallWatchdogOptions`, `DeadlineScheduler<TDeadline>`
and `IDeadline`, `Swallow`, `AbandonedTask`.

Use in HermitCrab:

- **The fix queue.** Two `chezmoi apply` runs must never overlap. `f`, `F` and `⇧A` pressed quickly should queue,
  run one at a time, stream into the `3 Log` view, and show a spinner on each row while running.
  `CommandLoop` is exactly this shape.
- **A watchdog for hung checks.** A backend that stops answering (winget's Store update took six minutes on
  winvm) should surface as "still running" or "stalled" in the UI rather than a frozen row.
- Because it's pure .NET, it could sit under `HermitCrab.Engine` itself without breaking the engine's no-UI rule.

**Before HermitCrab goes public:** open-source it (it's small, self-contained and dependency-free), or
vendor the few files HermitCrab uses, as was done with `CliRunner`.

## Avalloy.Themes

**Public** (nuget.org 0.14.0). Token dictionaries, control themes, and `NativeThemeController`. Depends on Core.

Use in HermitCrab: **to evaluate in the spike.** The token dictionaries may be how Core's tokens become
Avalonia resources. Its control themes are built for the desktop and are probably wrong for a terminal, where
Consolonia's themes apply. If only the dictionaries are needed, check whether they can be used without the
control themes.

**Before HermitCrab goes public:** nothing to do; it's already public.

## Avalloy.Secrets

**Private only.** One `ISecretStore` over macOS Keychain, Windows DPAPI and Linux Secret Service, with a
user-only file as the last resort, plus `IsEncrypted` so a caller can say which one it got. Depends on Core.

Use in HermitCrab: **phase 2 (agentless SSH)** — storing per-host credentials or key passphrases for
`hermitcrab status --host user@box`. Not needed for the TUI MVP, which runs on the box.

**Before HermitCrab goes public:** only matters once phase 2 lands. Open-source it, or have HermitCrab rely on
the user's own `ssh-agent` and keep no secrets at all (possibly the better design anyway).

## Avalloy.FileSystem

**Private only.** Pure .NET. `VfsPath` addressing (disk and nested archives), provider contracts, a routing
registry, a disk provider, and a materializer that hands real OS paths to components that can't speak VFS.

Use in HermitCrab: **maybe.** Two candidates:

- The `[2] Repo` tree pane (screen 1), which lists the chezmoi source with state glyphs per file. A plain
  directory listing through `ITransport` may be enough.
- Phase 2: browsing a remote machine's files over SSH. HermitCrab's `ITransport` already reads and writes files
  on the target; FileSystem would only help if HermitCrab grows file browsing.

**Before HermitCrab goes public:** don't use it unless one of those needs proves real; then decide.

## Avalloy.Updates

**Public** (nuget.org 0.14.0). Velopack check, download and apply, with progress toasts.

Use in HermitCrab: **not for the TUI.** The TUI is distributed through Homebrew and WinGet, which own its
updates. Relevant later for the desktop GUI.

## Avalloy.Icons

**Public** (nuget.org 0.14.0). Bakes SVG icon packs into XAML geometry.

Use in HermitCrab: **none directly.** The TUI draws state with glyphs (`~ ✗ ✓ ⊘ ☐ ☑`), never icons. It arrives
as a dependency of Core.

## Getting the private packages

The private feed is `https://f.feedz.io/example-user/packages/nuget/index.json` and needs credentials. **Don't commit
them to HermitCrab's repo,** even read-only ones: the repo will be public. Put the feed and its credentials in
the user-level NuGet config (`~/.nuget/NuGet/NuGet.Config`), or pass them through environment variables in
CI. HermitCrab's own `NuGet.config` can name the feed without credentials.
