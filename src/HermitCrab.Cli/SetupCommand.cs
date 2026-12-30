using System.Runtime.InteropServices;
using HermitCrab.Engine;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Plain;

namespace HermitCrab.Cli;

/// <summary>Apply an assigned profile or run an explicitly requested standalone action.</summary>
internal static class SetupCommand
{
    public static async Task<int> RunAsync(ITransport transport, IReadOnlyList<string> args)
    {
        if (Parse(args) is not { } options)
        {
            return 2;
        }

        var workspace = await StatusCommand.LoadAsync(transport, options.Source);
        if (workspace is null)
        {
            return SetupRun.NoRepo;
        }

        using var host = new ConsoleSetupHost(workspace.Context.Target.Os, banner: true, next: null);
        host.Screen.ShowBanner();
        return await new SetupRun(transport, host).MachineAsync(workspace, options);
    }

    internal static async Task<int> ApplyProfileAsync(Workspace workspace, bool yes)
    {
        using var host = new ConsoleSetupHost(workspace.Context.Target.Os, banner: false, next: null);
        return await new SetupRun(workspace.Context.Transport, host).MachineAsync(workspace, new SetupOptions(Yes: yes));
    }

    /// <summary>What the TUI handed the terminal over for: set the machine up from the repo at <paramref name="source"/>,
    /// asking before applying, then wait for ↵ (<paramref name="waitForEnter"/>: in the TUI's terminal pane, the pane itself
    /// waits). Returns what the status screen should say first, and whether everything was set up.</summary>
    public static async Task<(string Lead, bool Done)> SetUpForTuiAsync(ITransport transport, string source, bool waitForEnter = true)
    {
        var workspace = await StatusCommand.LoadAsync(transport, source);
        if (workspace is null)
        {
            return ("Setup stopped. Review and assign the profile first.", false);
        }
        using var host = new ConsoleSetupHost(workspace.Context.Target.Os, banner: false, next: null);
        Console.WriteLine();
        var run = new SetupRun(transport, host);
        var code = await run.MachineAsync(workspace, new SetupOptions(Source: source));
        if (waitForEnter)
        {
            host.Pause("Press ↵ to go back to HermitCrab.");
        }

        var lead = run.Outcome?.Summary ?? (run.CleanupSummary is not null || code == SetupRun.Done
            ? "Nothing to set up." : "Setup stopped before applying anything.");
        if (run.AppliedProfile is { } profile)
        {
            lead = $"Apply · {profile} · {lead}";
        }
        return (run.CleanupSummary is { } cleanup ? $"{lead} {cleanup}" : lead, code == SetupRun.Done);
    }

    public static async Task<bool> OnePasswordAsync(ITransport transport, bool waitForEnter)
    {
        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: false, next: null);
        var run = new SetupRun(transport, host);
        var ready = await run.SetUpOnePasswordAsync();
        if (waitForEnter && (!ready || host.Asked))
        {
            host.Pause("Press ↵ to return to HermitCrab.");
        }

        return ready;
    }

    public static async Task<int> DebloatAsync(ITransport transport, string? source)
    {
        var workspace = await StatusCommand.LoadAsync(transport, source);
        if (workspace is null)
        {
            return SetupRun.NoRepo;
        }

        var target = workspace.Context.Target;
        if (target.Os != TargetOs.Windows || !target.HasDesktopSession || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Open hermitcrab debloat in an interactive Windows desktop terminal.");
            return SetupRun.Left;
        }

        using var host = new ConsoleSetupHost(target.Os, banner: false, next: null);
        var run = new SetupRun(transport, host);
        return await run.ReviewWindowsAppsAsync(workspace);
    }

    private static SetupOptions? Parse(IReadOnlyList<string> args)
    {
        string? profile = null, source = null;
        bool yes = false, overwrite = false;
        for (var i = 0; i < args.Count; i++)
        {
            var value = i + 1 < args.Count && !string.IsNullOrWhiteSpace(args[i + 1]) && !args[i + 1].StartsWith('-');
            switch (args[i])
            {
                case "--profile" when value && profile is null:
                    profile = args[++i];
                    break;
                case "--source" when value && source is null:
                    source = args[++i];
                    break;
                case "--yes" or "-y":
                    yes = true;
                    break;
                case "--overwrite-local-changes":
                    overwrite = true;
                    break;
                default:
                    return Fail($"Invalid argument {args[i]}. Setup requires an assigned local profile.");
            }
        }

        return new SetupOptions(profile, source, yes, overwrite);

        static SetupOptions? Fail(string error)
        {
            Console.Error.WriteLine($"{error} usage: hermitcrab setup [--profile NAME] [--source DIR] [--yes] [--overwrite-local-changes]");
            return null;
        }
    }

    /// <summary>The terminal. Questions need one: piped or scripted, each is a no. The prerequisite step is its
    /// <see cref="PrerequisiteScreen"/>, whose installers' output goes to a <see cref="SetupLog"/>. What it says and asks
    /// is wrapped between words at the terminal's width (<see cref="TerminalLook.Wrap"/>), and left whole when piped; a
    /// command or a shell profile's line (<see cref="ISetupHost.SayWhole"/>) is never wrapped.</summary>
    private sealed class ConsoleSetupHost : ISetupHost, IDisposable
    {
        private readonly TerminalLook _look = TerminalLook.Detect();

        public ConsoleSetupHost(TargetOs os, bool banner, string? next) =>
            Screen = new(Console.Out, _look, os, AppVersion.Current, () => SetupLog.Open(os, DateTimeOffset.Now), next, banner);

        public PrerequisiteScreen Screen { get; }

        /// <summary>Something was said through <see cref="Say"/>.</summary>
        public bool Said { get; private set; }

        public IPrerequisiteView PrerequisiteView => Screen;

        public void Say(string text)
        {
            Said = true;
            Console.WriteLine(_look.Wrap(text));
        }

        // Too long for the terminal, it soft-wraps there and still copies as one line.
        public void SayWhole(string text)
        {
            Said = true;
            Console.WriteLine(text);
        }

        public bool Asked { get; private set; }

        public bool Confirm(string question)
        {
            Asked = true;
            if (Console.IsInputRedirected)
            {
                Console.WriteLine(_look.Wrap($"{question} No: there's no terminal to answer in; pass --yes."));
                return false;
            }

            Console.Write($"{_look.Wrap($"{question} [y/N]")} ");
            return Console.ReadLine()?.Trim() is "y" or "Y" or "yes";
        }

        public string? Choose(string question, IReadOnlyList<string> choices)
        {
            if (Console.IsInputRedirected)
            {
                return null;
            }

            Console.WriteLine(_look.Wrap(question));
            for (var i = 0; i < choices.Count; i++)
            {
                Console.WriteLine(_look.Wrap($"  {i + 1}. {choices[i]}"));
            }

            Console.Write($"Choose 1-{choices.Count}: ");
            return int.TryParse(Console.ReadLine()?.Trim(), out var n) && n >= 1 && n <= choices.Count ? choices[n - 1] : null;
        }

        public string? Path
        {
            get => Environment.GetEnvironmentVariable("PATH");
            set => Environment.SetEnvironmentVariable("PATH", value);
        }

        public bool HasTerminal => !Console.IsInputRedirected;

        public bool OffersWindowsCleanup => true;

        // Ctrl+C reaches every process on the terminal: the command that has it stops, and this one carries on.
        public IDisposable? HoldInterrupts() => PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);

        public void Pause(string prompt)
        {
            if (!Console.IsInputRedirected)
            {
                Console.Write(_look.Wrap(prompt));
                Console.ReadLine();
            }
        }

        public void Dispose() => Screen.Dispose();
    }
}
