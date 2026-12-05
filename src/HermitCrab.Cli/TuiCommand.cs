using System.Diagnostics;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Host;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab</c> with no command: HermitCrab's own prerequisites first, here, where their installers can ask for a
/// password, then the TUI, always as a child process (<see cref="HandoffLoop"/>). Consolonia's reader thread stays blocked
/// on the terminal after its TUI closes and would take the first key of anything that ran after it in the same process
///, so this process never runs the TUI: setting up, uninstalling, undoing, editing and installing mise run
/// here once the child has exited, and then the child starts again.
/// </summary>
internal static class TuiCommand
{
    public static async Task<int> RunAsync(ITransport transport, string? source)
    {
        await SetupCommand.BeforeTuiAsync(transport);
        var terminal = TerminalModes.Save();
        return await new HandoffLoop((start, requestFile) => RunChildAsync(start, requestFile, terminal), new Handoffs(transport), Console.Error)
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
            env: new Dictionary<string, string>
            {
                [TuiHost.RequestVariable] = requestFile,
                [TuiHost.LeadVariable] = start.Lead ?? "",
                [TuiHost.OfferRemoveVariable] = start.OfferRemove ?? "",
                [TuiHost.ShowSpecVariable] = start.ShowSpec ?? "",
                [TuiHost.OpenSettingsVariable] = start.OpenSettings ? "1" : "",
            });
        var code = run.ExitCode ?? 1;
        terminal.Restore(crashed: code != 0);
        return code;
    }

    private sealed class Handoffs(ITransport transport) : IHandoffs
    {
        public Task<string> SetUpAsync(string source) => SetupCommand.SetUpForTuiAsync(transport, source);

        public Task<(string Lead, bool Uninstalled)> UninstallAsync(UninstallPlan plan) => UninstallCommand.RunForTuiAsync(transport, plan);

        public Task<(string Lead, bool Undone)> UndoAsync(UndoPlan plan) => UndoCommand.RunForTuiAsync(transport, plan);

        public Task<string> EditAsync(EditRequest edit) => EditCommand.RunForTuiAsync(transport, edit);

        public Task<string> InstallMiseAsync(string source) => MiseCommand.RunForTuiAsync(transport, source);
    }
}

/// <summary>
/// The terminal's modes before the TUI child, put back after it: Consolonia puts the terminal in raw mode on the
/// alternate screen, with the mouse reported, and a child that crashes or is killed doesn't undo that. Unix only, through
/// <c>stty</c>; on Windows the console is left as it is.
/// </summary>
internal sealed class TerminalModes(string? saved)
{
    // Back to the main screen, the cursor shown, and no mouse reports or bracketed paste.
    private const string Reset = "\e[?1049l\e[?25h\e[?1000l\e[?1002l\e[?1003l\e[?1006l\e[?2004l\e[0m";

    public static TerminalModes Save() =>
        new(OperatingSystem.IsWindows() || Console.IsInputRedirected ? null : Stty("-g")?.Trim());

    /// <summary>Put the saved modes back; after a <paramref name="crashed"/> child, also leave the screen modes it left on.</summary>
    public void Restore(bool crashed)
    {
        if (saved is not { Length: > 0 })
        {
            return;
        }

        Stty(saved);
        if (crashed && !Console.IsOutputRedirected)
        {
            Console.Out.Write(Reset);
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
