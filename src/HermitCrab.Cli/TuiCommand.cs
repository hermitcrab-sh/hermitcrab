using System.Diagnostics;
using HermitCrab.Engine;
using HermitCrab.Engine.Library.Updates;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Plain;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab</c> with no command: HermitCrab's own prerequisites first, here, where their installers can ask for a
/// password, then the TUI, always as a child process (<see cref="HandoffLoop"/>). Setting up, installing and fixing from the
/// Enter menu, uninstalling, undoing and installing mise normally run in the TUI's own terminal pane (Tui/Views/Pty,
/// <see cref="PaneCommand"/>). What it hands the terminal over for instead (the editor, everything when the pane can't
/// start or <c>HERMITCRAB_NO_PANE=1</c>) runs here, once the child has exited, and then the child starts again:
/// Consolonia's reader thread stays blocked on the terminal after its TUI closes and would take the first key of anything
/// that ran after it in the same process, so this process never runs the TUI.
/// </summary>
internal static class TuiCommand
{
    // Inspect before starting updates or installing prerequisites. Keep an implicit source implicit:
    // the shell distinguishes a first launch (Welcome) from a requested empty editor.
    internal static async Task<(bool SkipStartup, bool ImplicitEditor, SourceDiscovery? Discovery, int? ExitCode, bool FreshDefault)> InspectAsync(
        ITransport transport, string[] args, bool interactive)
    {
        var skipStartup = false;
        var sourceIndex = Array.IndexOf(args, "--source");
        var openEditor = args is [] or ["--source", _];
        var child = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(TuiHost.RequestVariable));
        var implicitEditor = args.Length == 0 && (interactive || child);
        var discovery = implicitEditor && child ? TuiHost.TakeDiscovery() : null;
        var implicitSetup = sourceIndex < 0 && args is ["setup", ..];
        if (sourceIndex >= 0 || implicitEditor || implicitSetup)
        {
            var directory = sourceIndex >= 0 ? args.ElementAtOrDefault(sourceIndex + 1) : null;
            if (sourceIndex >= 0 && (string.IsNullOrWhiteSpace(directory) || directory.StartsWith('-') ||
                Array.LastIndexOf(args, "--source") != sourceIndex))
            {
                Console.Error.WriteLine("Specify --source once with a directory.");
                return (true, implicitEditor, discovery, 2, false);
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
                    (directory, discovery) = await SourceDiscovery.ResolveAsync(transport, null, SavedSource, discovery);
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
                    if (fresh)
                    {
                        // Only the original interactive host with a verified default. No library or GitHub startup.
                        return (true, implicitEditor, discovery, null, implicitEditor && !child && discovery is not null);
                    }
                    skipStartup = yaml is not null && ProfileComposer.IsComposition(yaml);
                    if (!skipStartup && yaml is not null && SpecLoader.Parse(yaml, spec) is { Spec: null } invalid)
                    {
                        // Keep the terminal's retry screen without running prerequisites on an invalid source.
                        skipStartup = true;
                        if (!openEditor || !interactive && !child)
                        {
                            foreach (var diagnostic in invalid.Diagnostics)
                            {
                                Console.Error.WriteLine(ToolText.Detail($"{spec}:{diagnostic}"));
                            }
                            return (true, implicitEditor, discovery, 2, false);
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
                return (true, implicitEditor, discovery, 2, false);
            }
        }
        return (skipStartup, implicitEditor, discovery, null, false);
    }

    internal static string? SavedSource() => SavedStatus()?.SpecRepo;

    internal static StatusPreferences? SavedStatus()
    {
        var folder = PreferencesLocation.Resolve([], HermitCrabPreferences.AppFolder, HermitCrabPreferences.DirectoryVariable);
        using var service = new PreferencesService<HermitCrabPreferences>(folder, HermitCrabPreferences.JsonResolver, watch: false);
        try
        {
            return service.Peek()?.Status;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            throw new IOException($"Cannot read the saved source. Repair or restore {service.PreferencesPath} or pass --source DIR. {ex.Message}", ex);
        }
    }

    public static Task<int> RunAsync(ITransport transport, string? source, bool skipStartup, SourceDiscovery? discovery, bool freshDefault)
    {
        // What library updates say in this process (setting up or fixing here) goes to stderr, but never while the child
        // has the terminal, and each sentence once, however often the sink comes back.
        var shown = new HashSet<string>(StringComparer.Ordinal);
        Action<string> stderr = note =>
        {
            lock (shown)
            {
                if (shown.Add(note))
                {
                    Console.Error.WriteLine(note);
                }
            }
        };
        if (!skipStartup)
        {
            LibraryUpdater.Shared?.Report(stderr);
        }
        return RunHostAsync(skipStartup, discovery, freshDefault,
            prerequisitesOnly => SetupCommand.BeforeTuiAsync(transport, source, prerequisitesOnly),
            initial =>
            {
                var terminal = TerminalModes.Save();
                return new HandoffLoop((start, requestFile) =>
                {
                    var first = initial;
                    initial = null;
                    return RunChildAsync(start, requestFile, terminal, stderr, first);
                }, new Handoffs(transport, waitForEnter: true), Console.Error).RunAsync(source);
            });
    }

    internal static async Task<int> RunHostAsync(bool skipStartup, SourceDiscovery? discovery, bool freshDefault,
        Func<bool, Task> prepare, Func<SourceDiscovery?, Task<int>> open)
    {
        if (freshDefault || !skipStartup)
        {
            await prepare(freshDefault);
        }

        // Newly installed chezmoi may point somewhere other than the fallback. The child
        // resolves and inspects it again, still implicitly so an empty source gets Welcome.
        return await open(freshDefault ? null : discovery);
    }

    /// <summary>This program again, as the TUI child, with the terminal. Run as <c>dotnet hermitcrab.dll</c>, the process
    /// is dotnet, which needs the assembly named again. However it ends, the terminal gets back the modes it had.</summary>
    private static async Task<int> RunChildAsync(TuiStart start, string requestFile, TerminalModes terminal, Action<string> stderr, SourceDiscovery? discovery)
    {
        var self = Environment.ProcessPath ?? "hermitcrab";
        string[] prefix = Path.GetFileNameWithoutExtension(self) == "dotnet" ? [Path.Combine(AppContext.BaseDirectory, "hermitcrab.dll")] : [];
        string[] source = start.Source is { } dir ? ["--source", dir] : [];
        LibraryUpdater.Shared?.Report(null);
        try
        {
            var run = await CliRunner.RunInteractiveAsync(self, null, [.. prefix, .. source], timeout: Timeout.InfiniteTimeSpan,
                env: TuiHost.ChildEnvironment(start, requestFile, discovery));
            var code = run.ExitCode ?? 1;
            terminal.Restore(crashed: code != 0);
            return code;
        }
        finally
        {
            LibraryUpdater.Shared?.Report(stderr);
        }
    }
}

/// <summary>
/// The terminal's modes before the TUI child, put back after it: Consolonia puts the terminal in raw mode on the
/// alternate screen, with the mouse reported, and a child that crashes or is killed doesn't undo that. On Unix through
/// <c>stty</c>. On Windows the console's input and output modes (<see cref="ConsoleModes"/>), after every child, since
/// Consolonia leaves line input and echo off even after an ordinary quit.
/// </summary>
internal sealed class TerminalModes(string? saved, ConsoleModes? console)
{
    // Back to the main screen, the cursor shown, and no mouse reports or bracketed paste.
    private const string Reset = "\e[?1049l\e[?25h\e[?1000l\e[?1002l\e[?1003l\e[?1006l\e[?2004l\e[0m";

    public static TerminalModes Save() =>
        Console.IsInputRedirected ? new(null, null)
        : OperatingSystem.IsWindows() ? new(null, ConsoleModes.Save())
        : new(Stty("-g")?.Trim(), null);

    /// <summary>Put the saved modes back; after a <paramref name="crashed"/> child, also leave the screen modes it left on.</summary>
    public void Restore(bool crashed)
    {
        var reset = crashed && !Console.IsOutputRedirected ? Reset : null;
        if (console is not null)
        {
            console.Restore(reset);
            return;
        }

        if (saved is not { Length: > 0 })
        {
            return;
        }

        Stty(saved);
        if (reset is not null)
        {
            Console.Out.Write(reset);
            Console.Out.Flush();
        }
    }

    // stty with this process's terminal as its own, its output read back; null when it couldn't run.
    private static string? Stty(string argument)
    {
        try
        {
            var psi = new ProcessStartInfo("stty") { UseShellExecute = false, RedirectStandardOutput = true };
            psi.ArgumentList.Add(argument);
            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
