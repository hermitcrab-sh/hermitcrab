using System.Text.Json;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

internal static class GroupExchangeCommand
{
    private const string Usage = """
        usage: hermitcrab groups export NAME BUNDLE [--source DIR]
               hermitcrab groups import BUNDLE [--source DIR] [--as NAME] [--confirm HASH]
               hermitcrab groups update BUNDLE [--source DIR] [--as NAME] [--replace-assets] [--confirm HASH]

        Export writes one new local JSON file. Inspect it for secrets before sharing.
        Import and update only review until you repeat with the printed confirmation hash.
        --as selects the local group name. --source defaults to the current directory.
        --replace-assets permits reviewed updates of files exclusive to this group.
        Nothing runs the group's commands or changes the selected profile.
        """;

    public static Task<int> RunAsync(ITransport transport, string[] args)
    {
        // Binary files and create-only moves require local I/O. Never probe a machine.
        try
        {
            return Task.FromResult(Run(args));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or JsonException or FormatException or NotSupportedException)
        {
            Console.Error.WriteLine("groups: " + ToolText.Line(ex.Message));
            return Task.FromResult(1);
        }
    }

    private static int Run(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (args.Length == 0 || args[0] is not ("export" or "import" or "update"))
        {
            return Fail("Choose export, import or update.");
        }

        var export = args[0] == "export";
        var update = args[0] == "update";
        var firstOption = export ? 3 : 2;
        if (args.Length < firstOption || args[1..firstOption].Any(a => string.IsNullOrWhiteSpace(a) || a.StartsWith('-')))
        {
            return Fail(export ? "Provide NAME and BUNDLE." : "Provide BUNDLE.");
        }

        string? source = null, rename = null, confirmation = null;
        var replaceAssets = false;
        for (var i = firstOption; i < args.Length; i++)
        {
            var option = args[i];
            if (update && !replaceAssets && option == "--replace-assets")
            {
                replaceAssets = true;
                continue;
            }

            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
            {
                return Fail($"Unexpected option or missing value for '{option}'.");
            }

            switch (option)
            {
                case "--source" or "--repo" when source is null:
                    source = args[i];
                    break;
                case "--as" when !export && rename is null:
                    rename = args[i];
                    break;
                case "--confirm" when !export && confirmation is null:
                    confirmation = args[i];
                    break;
                default:
                    return Fail($"Unexpected or repeated option '{option}'.");
            }
        }

        source ??= ".";
        if (export)
        {
            ProfileExchange.Export(source, args[1], args[2]);
            Console.WriteLine("Exported " + ToolText.Line(args[2]) + ". Inspect the bundle for private data before sharing.");
            return 0;
        }

        if (confirmation is not null)
        {
            ProfileExchange.Confirm(source, args[1], confirmation, update, rename, replaceAssets);
            Console.WriteLine("Saved the reviewed group. No commands were run or profiles selected.");
            return 0;
        }

        var review = ProfileExchange.Review(source, args[1], update, rename, replaceAssets);
        Console.Write(review.Summary);
        if (review.Confirmation is null)
        {
            Console.Error.WriteLine("Resolve conflicts and review again. Nothing written.");
            return 1;
        }

        Console.WriteLine("Review only. Stop here to cancel, or repeat with");
        Console.WriteLine($"--confirm {review.Confirmation}");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(ToolText.Line(message));
        Console.Error.WriteLine(Usage);
        return 2;
    }
}
