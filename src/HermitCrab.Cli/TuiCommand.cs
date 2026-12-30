using System.Diagnostics;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Plain;

namespace HermitCrab.Cli;

/// <summary>
/// Open the profile editor in a child process without preparing the machine. Only an explicit
/// setup request hands the terminal back to this host.
/// </summary>
internal static class TuiCommand
{
    public static async Task<int> RunAsync(ITransport transport, string? source)
    {
        var terminal = TerminalModes.Save();
        return await new HandoffLoop((start, requestFile) => RunChildAsync(start, requestFile, terminal), new Handoffs(transport, waitForEnter: true), Console.Error)
            .RunAsync(source);
    }

    /// <summary>This program again, as the TUI child, with the terminal. Run as <c>dotnet hermitcrab.dll</c>, the process
    /// is dotnet, which needs the assembly named again. However it ends, the terminal gets back the modes it had.</summary>
    private static async Task<int> RunChildAsync(TuiStart start, string requestFile, TerminalModes terminal)
    {
        var self = Environment.ProcessPath ?? "hermitcrab";
        string[] prefix = Path.GetFileNameWithoutExtension(self) == "dotnet" ? [Path.Combine(AppContext.BaseDirectory, "hermitcrab.dll")] : [];
        string[] source = start.Source is { } dir ? ["--source", dir] : [];
        var run = await CliRunner.RunInteractiveAsync(self, null, [.. prefix, .. source], timeout: Timeout.InfiniteTimeSpan,
            env: TuiHost.ChildEnvironment(start, requestFile));
        var code = run.ExitCode ?? 1;
        terminal.Restore(crashed: code != 0);
        return code;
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
