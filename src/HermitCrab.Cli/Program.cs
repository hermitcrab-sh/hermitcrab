using System.Reflection;
using HermitCrab.Cli;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;

var transport = new LocalTransport();

switch (args)
{
    // No command opens the TUI, but only in a terminal: piped or scripted, a full-screen app would sit waiting.
    // HermitCrab's own prerequisites come first, here, where their installers can ask for a password. When the TUI closes
    // to set the machine up, that runs here too, and then the TUI starts again: Avalonia starts only once per process,
    // so it's a new one, which shows how it went on its status screen.
    case [] or ["--source", _] when !Console.IsInputRedirected && !Console.IsOutputRedirected:
    {
        await SetupCommand.BeforeTuiAsync(transport);
        var code = TuiHost.Run(args is [_, var source] ? source : null, Environment.GetEnvironmentVariable(TuiHost.LeadVariable));
        if (TuiHost.SetupRequested is not { } setupSource)
        {
            return code;
        }

        var lead = await SetupCommand.SetUpForTuiAsync(transport, setupSource);
        return await RelaunchAsync(args, lead);
    }

    case ["setup", .. var rest]:
        return await SetupCommand.RunAsync(transport, rest);

    case ["status", .. var rest]:
        return await StatusCommand.RunAsync(transport, Options.Parse(rest));

    case ["fix", .. var rest]:
        return await FixCommand.RunAsync(transport, Options.Parse(rest));

    case ["--version"]:
    {
        // The csproj's <Version>, which shiprig bumps. The SDK appends "+<commit>" to the informational version.
        var version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        Console.WriteLine($"hermitcrab {version.Split('+')[0]}");
        return 0;
    }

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

    case ["validate", .. var rest] when rest.Length <= 1:
    {
        var path = rest.Length == 1 ? rest[0] : SpecLoader.FileName;
        var result = await SpecLoader.LoadAsync(transport, path);
        foreach (var diagnostic in result.Diagnostics)
        {
            Console.Error.WriteLine($"{result.Source}:{diagnostic}");
        }

        if (result.Spec is null)
        {
            return 1;
        }

        Console.WriteLine($"{result.Source}: {result.Spec.Items.Count} items, no errors.");
        return 0;
    }

    default:
        Console.Error.WriteLine("""
            usage: hermitcrab [--source DIR]                 (opens the TUI)
                   hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile]
                                    [--overwrite-local-changes]
                   hermitcrab status [--source DIR] [--json]
                   hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
                   hermitcrab info
                   hermitcrab --version
                   hermitcrab validate [path/to/hermitcrab.yaml]

            status exits 0 when nothing needs fixing, 1 when something is drifted, missing or couldn't be
            checked, and 2 when the spec repo can't be loaded. setup exits 0 when everything is set up but
            manual steps, items for other machines, and items that wait on an administrator (which its summary
            names, with the commands to run), 1 when something else is left, and 2 when the repo can't be got.
            """);
        return 2;
}

// This program again, with the terminal, and what its status screen should say first. Run as `dotnet hermitcrab.dll`,
// the process is dotnet, which needs the assembly named again.
static async Task<int> RelaunchAsync(string[] args, string lead)
{
    var self = Environment.ProcessPath ?? "hermitcrab";
    string[] prefix = Path.GetFileNameWithoutExtension(self) == "dotnet" ? [Path.Combine(AppContext.BaseDirectory, "hermitcrab.dll")] : [];
    var run = await CliRunner.RunInteractiveAsync(self, null, [.. prefix, .. args], timeout: Timeout.InfiniteTimeSpan,
        env: new Dictionary<string, string> { [TuiHost.LeadVariable] = lead });
    return run.ExitCode ?? 1;
}
