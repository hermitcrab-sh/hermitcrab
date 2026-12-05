using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Plain;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile] [--overwrite-local-changes]</c>: a clean machine to set
/// up, in this terminal, with no TUI (<see cref="SetupRun"/>). Also what the TUI's host runs before the TUI starts and
/// when the TUI hands the terminal over to set the machine up.
/// </summary>
internal static class SetupCommand
{
    public static async Task<int> RunAsync(ITransport transport, IReadOnlyList<string> args)
    {
        if (Parse(args) is not { } options)
        {
            return 2;
        }

        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: true, next: "Next, setup sets up your spec repo.");
        host.Screen.ShowBanner();
        return await new SetupRun(transport, host).RunAsync(options);
    }

    /// <summary>Before the TUI: install what's missing of HermitCrab's own prerequisites, in this terminal where their
    /// installers can ask for a password. Says nothing when everything is there. Otherwise waits for ↵ once it's done,
    /// so how it went, and what went wrong, is read before the TUI covers it.</summary>
    public static async Task BeforeTuiAsync(ITransport transport)
    {
        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: true, next: "Next, HermitCrab opens and walks you through your first run.");
        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: false);
        if (host.Said || host.Screen.ShowedAnything)
        {
            host.Pause(ready ? "Press ↵ to open HermitCrab." : "Press ↵ to open HermitCrab anyway.");
        }
    }

    /// <summary>What the TUI handed the terminal over for: set the machine up from the repo at <paramref name="source"/>,
    /// asking before applying, then wait for ↵ (<paramref name="waitForEnter"/>: in the TUI's terminal pane, the pane itself
    /// waits). Returns what the status screen should say first, and whether everything was set up.</summary>
    public static async Task<(string Lead, bool Done)> SetUpForTuiAsync(ITransport transport, string source, bool waitForEnter = true)
    {
        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: false, next: null);
        Console.WriteLine();
        var run = new SetupRun(transport, host);
        var code = await run.MachineAsync(source, new SetupOptions(Source: source));
        if (waitForEnter)
        {
            host.Pause("Press ↵ to go back to HermitCrab.");
        }

        return (run.Outcome?.Summary ?? (code == SetupRun.Done ? "Nothing to set up." : "Setup stopped before applying anything."), code == SetupRun.Done);
    }

    private static SetupOptions? Parse(IReadOnlyList<string> args)
    {
        string? repo = null, profile = null, source = null;
        bool yes = false, manage = false, overwrite = false;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Count:
                    profile = args[++i];
                    break;
                case "--source" when i + 1 < args.Count:
                    source = args[++i];
                    break;
                case "--yes" or "-y":
                    yes = true;
                    break;
                case "--manage-shell-profile":
                    manage = true;
                    break;
                case "--overwrite-local-changes":
                    overwrite = true;
                    break;
                case var flag when flag.StartsWith('-'):
                    return Fail($"Unknown option {flag}.");
                case var name when repo is null:
                    repo = name;
                    break;
                default:
                    return Fail("setup takes one repo.");
            }
        }

        return new SetupOptions(repo, profile, source, yes, manage, overwrite);

        static SetupOptions? Fail(string error)
        {
            Console.Error.WriteLine($"{error} usage: hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile] [--overwrite-local-changes]");
            return null;
        }
    }

    /// <summary>The terminal. Questions need one: piped or scripted, each is a no. The prerequisite step is its
    /// <see cref="PrerequisiteScreen"/>, whose installers' output goes to a <see cref="SetupLog"/>.</summary>
    private sealed class ConsoleSetupHost(TargetOs os, bool banner, string? next) : ISetupHost, IDisposable
    {
        public PrerequisiteScreen Screen { get; } = new(Console.Out, TerminalLook.Detect(), os, AppVersion.Current,
            () => SetupLog.Open(os, DateTimeOffset.Now), next, banner);

        /// <summary>Something was said through <see cref="Say"/>.</summary>
        public bool Said { get; private set; }

        public IPrerequisiteView PrerequisiteView => Screen;

        public void Say(string text)
        {
            Said = true;
            Console.WriteLine(text);
        }

        public bool Confirm(string question)
        {
            if (Console.IsInputRedirected)
            {
                Console.WriteLine($"{question} No: there's no terminal to answer in; pass --yes.");
                return false;
            }

            Console.Write($"{question} [y/N] ");
            return Console.ReadLine()?.Trim() is "y" or "Y" or "yes";
        }

        public string? Choose(string question, IReadOnlyList<string> choices)
        {
            if (Console.IsInputRedirected)
            {
                return null;
            }

            Console.WriteLine(question);
            for (var i = 0; i < choices.Count; i++)
            {
                Console.WriteLine($"  {i + 1}. {choices[i]}");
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

        public void Pause(string prompt)
        {
            if (!Console.IsInputRedirected)
            {
                Console.Write(prompt);
                Console.ReadLine();
            }
        }

        public void Dispose() => Screen.Dispose();
    }
}
