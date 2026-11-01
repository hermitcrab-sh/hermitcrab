using HermitCrab.Cli;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;

var transport = new LocalTransport();

switch (args)
{
    // No command opens the TUI, but only in a terminal: piped or scripted, a full-screen app would sit waiting.
    case [] or ["--source", _] when !Console.IsInputRedirected && !Console.IsOutputRedirected:
        return TuiHost.Run(args is [_, var source] ? source : null);

    case ["status", .. var rest]:
        return await StatusCommand.RunAsync(transport, Options.Parse(rest));

    case ["fix", .. var rest]:
        return await FixCommand.RunAsync(transport, Options.Parse(rest));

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
                   hermitcrab status [--source DIR] [--json]
                   hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
                   hermitcrab info
                   hermitcrab validate [path/to/hermitcrab.yaml]

            status exits 0 when nothing needs fixing, 1 when something is drifted, missing or couldn't be
            checked, and 2 when the spec repo can't be loaded.
            """);
        return 2;
}
