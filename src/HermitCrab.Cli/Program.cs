using HermitCrab.Cli;
using HermitCrab.Engine;
using HermitCrab.Engine.Library.Updates;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Plain;
using HermitCrab.Ui.Settings;

// On Windows, the console on UTF-8 before anything is written, and back as it was when this process ends.
using var codePage = ConsoleCodePage.UseUtf8();

// Preview reads only the requested file, even for help or invalid input. Skip normal machine startup.
if (args is ["preview", .. var previewArgs])
{
    return PreviewCommand.Run(previewArgs);
}

var transport = new LocalTransport();
switch (args)
{
    case ["validate", .. var rest] when rest.Length <= 1:
        return await PreviewCommand.ValidateAsync(transport, rest.Length == 1 ? rest[0] : SpecLoader.FileName);
    case ["assign", .. var rest]:
        return await AssignCommand.RunAsync(transport, rest);
    case ["generate", .. var rest]:
        return await GenerateCommand.RunAsync(transport, rest);
    case ["groups", .. var rest]:
        return await GroupExchangeCommand.RunAsync(transport, rest);
    case ["tasks", .. var rest]:
        return await ProfileTasksCommand.RunAsync(transport, rest);
    case ["profile-lock", .. var rest]:
        return await ProfileLockCommand.RunAsync(transport, rest);
}

// Inspect before starting updates or installing prerequisites. Keep an implicit source implicit:
// the shell distinguishes a first launch (Welcome) from a requested empty editor.
var skipStartup = false;
var sourceIndex = Array.IndexOf(args, "--source");
var openEditor = args is [] or ["--source", _];
var implicitEditor = args.Length == 0 && ((!Console.IsInputRedirected && !Console.IsOutputRedirected)
    || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(TuiHost.RequestVariable)));
var discovery = implicitEditor && Environment.GetEnvironmentVariable(TuiHost.RequestVariable) is { Length: > 0 }
    ? TuiHost.TakeDiscovery() : null;
var implicitSetup = sourceIndex < 0 && args is ["setup", ..];
if (sourceIndex >= 0 || implicitEditor || implicitSetup)
{
    var directory = sourceIndex >= 0 ? args.ElementAtOrDefault(sourceIndex + 1) : null;
    if (sourceIndex >= 0 && (string.IsNullOrWhiteSpace(directory) || directory.StartsWith('-') ||
        Array.LastIndexOf(args, "--source") != sourceIndex))
    {
        Console.Error.WriteLine("Specify --source once with a directory.");
        return 2;
    }
    try
    {
        if (directory is not null)
        {
            directory = Path.GetFullPath(directory);
            args[sourceIndex + 1] = directory;
        }
        else if (implicitSetup)
        {
            directory = await Workspace.DiscoverSourceAsync(transport);
        }
        else
        {
            (directory, discovery) = await SourceDiscovery.ResolveAsync(transport, null, TuiCommand.SavedSource, discovery);
        }

        if (directory is null)
        {
            // Only the editor can retry failed default discovery. Setup must stop before prerequisites.
            skipStartup = true;
        }
        else
        {
            var spec = Path.Combine(directory, SpecLoader.FileName);
            var os = OperatingSystem.IsWindows() ? TargetOs.Windows : OperatingSystem.IsMacOS() ? TargetOs.MacOS : TargetOs.Linux;
            var (yaml, fresh) = await ProfileEditor.InspectStartupAsync(transport, directory, os, openEditor);
            skipStartup = fresh || yaml is not null && ProfileComposer.IsComposition(yaml);
            if (!skipStartup && yaml is not null && SpecLoader.Parse(yaml, spec) is { Spec: null } invalid)
            {
                // Keep the terminal's retry screen without running prerequisites on an invalid source.
                skipStartup = true;
                if (!openEditor || (Console.IsInputRedirected || Console.IsOutputRedirected) &&
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable(TuiHost.RequestVariable)))
                {
                    foreach (var diagnostic in invalid.Diagnostics)
                    {
                        Console.Error.WriteLine(ToolText.Detail($"{spec}:{diagnostic}"));
                    }
                    return 2;
                }
            }
        }
    }
    catch (InvalidOperationException) when (implicitEditor && discovery?.Directory is not null)
    {
        // The implicit destination cannot be opened safely. Let the shell offer another folder.
        skipStartup = true;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
    {
        Console.Error.WriteLine(ToolText.Detail($"Cannot open {directory ?? "the configured source"}: {ex.Message}"));
        return 2;
    }
}

// Library updates, before anything reads the library: for the remaining commands and the TUI. A command reports on
// stderr, out of the way of output a script reads. With no command, the TUI child writes it in its Log, and the TUI's
// host only while its child isn't running (TuiCommand): a line from a check finishing late would land on top of a TUI.
if (!skipStartup && args is not (["--help"] or ["-h"] or ["debloat", ..] or ["--run-in-pane", ..]) && !(args.Length == 0 && !implicitEditor))
{
    var (libraryUpdatesOn, libraryUpdatesNote) = HermitCrabPreferences.PeekLibraryUpdates();
    var libraryUpdates = LibraryUpdater.Start(libraryUpdatesOn, libraryUpdatesNote);
    if (args is not ([] or ["--source", _]))
    {
        libraryUpdates.Report(note => Console.Error.WriteLine(note));
    }
}

// On Windows, typed answers shown and ended by Enter in this console before anything asks in it: an earlier TUI, an
// older HermitCrab or another program may have left them off. Not in the TUI child or the terminal pane's command, whose
// console is Consolonia's or the pane's own.
if (Environment.GetEnvironmentVariable(TuiHost.RequestVariable) is not { Length: > 0 } && args is not ["--run-in-pane", ..])
{
    ConsoleModes.RepairInput();
}

try
{
    return await DispatchAsync();
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or NotSupportedException)
{
    Console.Error.WriteLine(ToolText.Line(ex.Message));
    return 2;
}

async Task<int> DispatchAsync()
{
    switch (args)
    {
        // The TUI child this program starts for itself (TuiCommand): it runs the TUI and nothing else, and writes what it
        // closed for to the file the host named.
        case [] or ["--source", _] when Environment.GetEnvironmentVariable(TuiHost.RequestVariable) is { Length: > 0 } requestFile:
            return TuiHost.RunChild(args is [_, var childSource] ? childSource : null, requestFile, discovery);

        // No command opens the TUI, but only in a terminal: piped or scripted, a full-screen app would sit waiting.
        case [] or ["--source", _] when !Console.IsInputRedirected && !Console.IsOutputRedirected:
            return await TuiCommand.RunAsync(transport, args is [_, var source] ? source : null, skipStartup, discovery);

        // What the TUI runs in its terminal pane: one handoff request, run as the host would run it (PaneCommand). Not for
        // people, so not in the usage.
        case ["--run-in-pane", var request, var result]:
            return await PaneCommand.RunAsync(transport, request, result);

        case ["1password"]:
            return await SetupCommand.OnePasswordAsync(transport, waitForEnter: false) ? 0 : 1;

        case ["debloat"]:
            return await SetupCommand.DebloatAsync(transport, null);

        case ["debloat", "--source", var cleanupSource]:
            return await SetupCommand.DebloatAsync(transport, cleanupSource);

        case ["setup", .. var rest]:
            return await SetupCommand.RunAsync(transport, rest);

        case ["status", .. var rest]:
            return await StatusCommand.RunAsync(transport, Options.Parse(rest));

        case ["prompt"] or ["prompt", "--verbose"]:
            Console.WriteLine(AuditPrompt.Create(verbose: args.Length == 2));
            return 0;

        case ["fix", .. var rest]:
            return await FixCommand.RunAsync(transport, Options.Parse(rest));

        case ["exclude", .. var rest]:
            return await ExcludeCommand.RunAsync(transport, rest);

        case ["reset", .. var rest]:
            return await ResetCommand.RunAsync(transport, rest);

        case ["--version"]:
            Console.WriteLine($"hermitcrab {AppVersion.Current}");
            return 0;

        case ["info"]:
        {
            var target = await transport.DescribeAsync();
            Console.WriteLine($"Host:     {target.Hostname}");
            Console.WriteLine($"OS:       {target.OsName} ({target.Os}, {target.Arch})");
            Console.WriteLine($"User:     {target.User}");
            Console.WriteLine($"Home:     {target.HomeDirectory}");
            Console.WriteLine($"Session:  {target.Session}. {target.SessionDetail}");
            return 0;
        }

        default:
            var help = args is ["--help"] or ["-h"];
            (help ? Console.Out : Console.Error).WriteLine("""
                usage: hermitcrab [--source DIR]                 (opens the TUI)
                       hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile]
                                        [--overwrite-local-changes] [--1password]
                       hermitcrab debloat [--source DIR]         (review Windows apps and automatic cleanup)
                       hermitcrab 1password                       (check access or sign in without applying a repo)
                       hermitcrab status [--source DIR] [--json [--verbose]]
                       hermitcrab preview [--source DIR] [--profile NAME] [--os windows|macos|linux]
                       hermitcrab assign [NAME] [--source DIR] [--clear] [--exclude KEY]... [--overrides YAML] [--save HASH]
                       hermitcrab generate NAME [--source DIR] [--os macos|windows|linux] [--write]
                       hermitcrab groups export NAME BUNDLE [--source DIR]    (--repo is an alias for --source)
                       hermitcrab groups import|update BUNDLE [--source DIR] [--as NAME] [--confirm HASH]
                                        [--replace-assets (update only)]
                       hermitcrab tasks [list] [--source DIR] [--profile NAME]
                       hermitcrab tasks tick|untick manual.ID|wishes.ID [--source DIR]
                       hermitcrab profile-lock [--source DIR] [--update] [--accept HASH]
                       hermitcrab prompt [--verbose]                (prints an audit prompt for an agent)
                       hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
                       hermitcrab exclude (check | add | remove) FOLDER... [--backup | --search]   (macOS; Windows: --search only)
                       hermitcrab exclude list [--backup | --search] [--all]
                       hermitcrab reset [--yes [--discard-changes]]   (start over: this computer back to the first run)
                       hermitcrab info
                       hermitcrab --version
                       hermitcrab validate [path/to/hermitcrab.yaml]

                assign reviews this machine's selection. Repeat with --save HASH to save without installing.
                status runs checks. Named profiles require assignment. Flat sources require interactive setup or fix review.
                preview shows the selection from hermitcrab.yaml without changing this machine. See preview --help.
                --1password guides interactive 1Password setup before loading the repo (macOS and Windows, without --yes).
                Verbose JSON can include sensitive file diffs, check commands and output.
                status exits 0 when nothing needs fixing, 1 when something is drifted, missing or couldn't be
                checked, and 2 when the spec repo can't be loaded. setup exits 0 when everything is set up but
                manual steps, items for other machines, and items that wait on an administrator (which its summary
                names, with the commands to run), 1 when something else is left, and 2 when the repo can't be got.
                reset deletes chezmoi's source (the local repo), its config file and state, its cache, and HermitCrab's
                cache and preferences, after showing each path and asking (No by default). It keeps everything else in
                chezmoi's config folder, the keys chezmoi's config names, installed apps, the dotfiles in your home folder,
                and what's saved for undoing settings, and touches nothing on GitHub. It asks the remote whether it still
                has every commit here; with work in the local repo that may exist nowhere else, or a remote that can't
                confirm it, you type the word reset, and --yes refuses unless --discard-changes is given too. It exits
                0 when done or there's nothing to clear, and 1 when it stopped, was refused or didn't finish.
                """);
            return help ? 0 : 2;
    }
}
