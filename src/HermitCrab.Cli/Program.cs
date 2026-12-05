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

        // Read once and taken out of this process's environment, so nothing it starts (a TUI started again later) offers
        // to remove the same item twice.
        var offerRemove = Environment.GetEnvironmentVariable(TuiHost.OfferRemoveVariable);
        Environment.SetEnvironmentVariable(TuiHost.OfferRemoveVariable, null);
        var openSettings = Environment.GetEnvironmentVariable(TuiHost.OpenSettingsVariable) == "1";
        Environment.SetEnvironmentVariable(TuiHost.OpenSettingsVariable, null);
        var code = TuiHost.Run(args is [_, var source] ? source : null, Environment.GetEnvironmentVariable(TuiHost.LeadVariable), offerRemove, openSettings);
        if (TuiHost.SetupRequested is { } setupSource)
        {
            var lead = await SetupCommand.SetUpForTuiAsync(transport, setupSource);
            return await RelaunchAsync(args, lead);
        }

        // A person pressed e on a file in the Spec view: their editor gets the terminal, then the TUI opens on that file.
        if (TuiHost.EditRequested is { } edit)
        {
            var lead = await EditCommand.RunForTuiAsync(transport, edit);
            return await RelaunchAsync(args, lead, showSpec: edit.RepoPath);
        }

        // A person picked Uninstall for one item in the TUI and said yes: it runs here, where a password prompt reaches
        // them. Once it's off the machine, the TUI offers to take it out of the spec too.
        if (TuiHost.UninstallRequested is { } uninstall)
        {
            var (lead, uninstalled) = await UninstallCommand.RunForTuiAsync(transport, uninstall);
            return await RelaunchAsync(args, lead, uninstalled ? uninstall.ItemId : null);
        }

        // The same for undoing a setting a person picked and confirmed: then the TUI offers to take it out of the spec.
        if (TuiHost.UndoRequested is { } undo)
        {
            var (lead, undone) = await UndoCommand.RunForTuiAsync(transport, undo);
            return await RelaunchAsync(args, lead, undone ? undo.ItemId : null);
        }

        // A person chose Install mise in Settings and said yes; mise is in the spec now. chezmoi installs it here, and the
        // TUI starts again on Settings, which finds the backends afresh.
        if (TuiHost.MiseInstallRequested is { } miseSource)
        {
            var lead = await MiseCommand.RunForTuiAsync(transport, miseSource);
            return await RelaunchAsync(args, lead, openSettings: true);
        }

        return code;
    }

    case ["setup", .. var rest]:
        return await SetupCommand.RunAsync(transport, rest);

    case ["status", .. var rest]:
        return await StatusCommand.RunAsync(transport, Options.Parse(rest));

    case ["fix", .. var rest]:
        return await FixCommand.RunAsync(transport, Options.Parse(rest));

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
// the process is dotnet, which needs the assembly named again. offerRemove: the item just uninstalled, which the TUI
// offers to remove from the spec; empty for none. showSpec: the file to open the Spec view at; empty for none.
// openSettings: open on Settings, after installing mise.
static async Task<int> RelaunchAsync(string[] args, string lead, string? offerRemove = null, string? showSpec = null, bool openSettings = false)
{
    var self = Environment.ProcessPath ?? "hermitcrab";
    string[] prefix = Path.GetFileNameWithoutExtension(self) == "dotnet" ? [Path.Combine(AppContext.BaseDirectory, "hermitcrab.dll")] : [];
    var run = await CliRunner.RunInteractiveAsync(self, null, [.. prefix, .. args], timeout: Timeout.InfiniteTimeSpan,
        env: new Dictionary<string, string>
        {
            [TuiHost.LeadVariable] = lead,
            [TuiHost.OfferRemoveVariable] = offerRemove ?? "",
            [TuiHost.ShowSpecVariable] = showSpec ?? "",
            [TuiHost.OpenSettingsVariable] = openSettings ? "1" : "",
        });
    return run.ExitCode ?? 1;
}
