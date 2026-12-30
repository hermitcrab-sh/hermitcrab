# HermitCrab

HermitCrab shows, on one screen, whether a machine matches how you want it set up, and fixes what has drifted.

In your [chezmoi](https://www.chezmoi.io/) source, `hermitcrab.yaml` describes reusable groups of packages,
toolchains, dotfiles, fonts, settings and manual steps. Each profile selects the groups a machine needs.
HermitCrab asks each tool whether the machine is right, groups everything by state (drifted, missing, can't check,
manual, ok), and when something isn't right, it asks chezmoi to put it right.

## Status

Early: version 0.1. Released for macOS (Apple silicon and Intel) and Windows (x64 and Arm64), as native executables
with no .NET runtime to install:

```bash
curl -fsSL https://hermitcrab.sh/install.sh | sh        # macOS
```

```powershell
irm https://hermitcrab.sh/install.ps1 | iex             # Windows, in PowerShell
```

Much of the engine also handles Linux, and the test suite covers it, but Linux isn't released yet. See
[docs/installing.md](docs/installing.md) and, for Windows, [docs/windows.md](docs/windows.md).

Expect the spec format and the screens to change before 1.0.

## Start a profile

Run `hermitcrab` in a terminal. On a fresh launch, choose **Blank** (`b`) to start with an empty
personal profile or **Sample** (`s`) to edit a working example. Press `w` to [choose a folder or clone](docs/profile-editor.md#choose-a-folder-or-clone).
If your source contains an unsupported top-level `items` list, leave it intact.
Press Enter on **Use a folder**, type a fresh path and press Enter.

In Sample, press `g` for **Groups**, then ↓ and Enter for **development**. Press Enter on
**node**, then Enter again in **Runtime** to keep **node**. Press Enter at each prompt to
keep **fnm**, versions **22, 24** and default **24**. Press Esc once, `v` to review and `s`
to save the YAML. Run `hermitcrab` again to reopen the saved folder.

```yaml
groups:
  development:
    toolchains:
      node: { via: fnm, versions: ["22", "24"], default: "24" }
profiles:
  personal:
    includes: [development]
```

The [editor guide](docs/profile-editor.md) walks through both starting points. Saving a profile installs
nothing. Review [generated files](docs/profile-generation.md) and [assignment](docs/profile-provisioning.md)
before setting up a machine.

## How it works

**Each tool checks its own part of the machine.** HermitCrab uses chezmoi to fix drift. It can also install
prerequisites directly with your approval and run optional Windows cleanup. Appx removal affects the current
account. Desktop Microsoft 365 and OneNote removal affects all accounts and requires administrator privileges.

- `chezmoi status` and `diff` check dotfiles; `brew bundle check`, `winget configure test` and `mise ls` check
  packages; a setting's own `check` command checks it; manual steps are ticked off in a per-machine fleet file.
- A fix is a `chezmoi apply`, which writes dotfiles and runs your `run_onchange_` scripts, with HermitCrab making
  sure the scripts whose items drifted actually run again.

[docs/how-it-works.md](docs/how-it-works.md) has the whole design: why chezmoi alone can't do the checking, the item
kinds, toolchains, profiles, setting up a clean machine, and where things live.
[docs/hermitcrab-and-mise.md](docs/hermitcrab-and-mise.md) covers how it shares dev tools with mise.

[Install stages and cloud setup](docs/how-it-works.md#install-stages-on-macos-and-windows) covers sequencing
Homebrew and WinGet apps and waiting for Dropbox, OneDrive, Google Drive, Box Drive or iCloud Drive.

## Running it

```text
hermitcrab [--source DIR]                       opens the TUI
hermitcrab preview --source DIR --profile NAME  shows the effective profile
hermitcrab generate NAME --source DIR           reviews generated files
hermitcrab assign NAME --source DIR             reviews the local assignment
hermitcrab setup [--source DIR]                 sets up the assigned profile
hermitcrab debloat [--source DIR]               reviews Windows apps and automatic cleanup
hermitcrab 1password                            checks access or helps you sign in at any time
hermitcrab status [--source DIR] [--json [--verbose]]   checks every item
hermitcrab prompt [--verbose]                  prints an audit prompt for an agent
hermitcrab fix (ID... | --all) [--dry-run]      shows chezmoi's plan and diffs, asks, applies, checks again
```

Use `hermitcrab debloat` on a Windows desktop to review
[optional cleanup](site/src/docs/setup.md#optional-windows-app-cleanup). For Windows preferences,
add **Settings** in a group and choose **Windows recommendations**.
See the [coverage and limitations](docs/windows-settings.md).

Use `hermitcrab 1password` to check access or sign in, even without a source.
[The setup guide](site/src/docs/setup.md#using-1password) covers installation and sign-in.

Status exits 1 when something needs fixing. Use `hermitcrab prompt --verbose` to ask an agent to verify
the detailed report. Verbose JSON can contain secrets in dotfile diffs, check commands and output.

The spec repo is chezmoi's source directory unless `--source` names another. See
[Running it](docs/how-it-works.md#running-it) for the details.

## Building from source

You need the .NET 10 SDK (`global.json` pins the 10.0 feature band) and, to try it for real, chezmoi on your `PATH`.

```bash
git clone https://github.com/hermitcrab-sh/hermitcrab.git
cd hermitcrab
dotnet build
dotnet run --project src/HermitCrab.Cli -- status --source /path/to/your/chezmoi/source
```

Tests run on Microsoft Testing Platform, so runner options go after `--`:

```bash
dotnet test --project tests/HermitCrab.Engine.Tests
dotnet test --project tests/HermitCrab.Ui.Tests -- --filter "FullyQualifiedName~Palette"
```

A native executable, as released, comes from `dotnet publish src/HermitCrab.Cli -r osx-arm64` (Native AOT builds
only for the OS it runs on).

The code is in four projects: `HermitCrab.Engine` (the spec, the checks and fixes, no UI), `HermitCrab.Ui` (view models,
no Avalonia), `HermitCrab.Tui` (the terminal UI, on [Consolonia](https://github.com/Consolonia/Consolonia) and
Avalonia) and `HermitCrab.Cli` (the `hermitcrab` command).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md), and [SECURITY.md](SECURITY.md) for reporting a vulnerability and for what a
spec repo can do to the machine it runs on.

## Credits

Some of the preferences, theme and command-palette code is copied from Avalloy, with its tests
([docs/avalloy-components.md](docs/avalloy-components.md)). The settings library comes from
[macos-defaults](https://github.com/yannbertrand/macos-defaults), [WinUtil](https://github.com/ChrisTitusTech/winutil)
and [Win11Debloat by Raphire](https://github.com/Raphire/Win11Debloat)
([MIT notices](src/HermitCrab.Engine/Library/library-NOTICE.txt)).

The Windows app catalog uses package IDs and names from [Win11Debloat by Raphire](https://github.com/Raphire/Win11Debloat)
(MIT, `src/HermitCrab.Engine/Setup/windows-apps-NOTICE.txt`).

## License

[MIT](LICENSE), copyright (c) 2026 John Campion.
