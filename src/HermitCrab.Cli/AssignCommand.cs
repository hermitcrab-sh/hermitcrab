using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

internal static class AssignCommand
{
    internal const string Usage = "hermitcrab assign [NAME] [--source DIR] [--clear] [--exclude KEY]... [--overrides YAML] [--save HASH]";

    public static async Task<int> RunAsync(ITransport transport, string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            Console.WriteLine("Review this machine's profile and exceptions. Repeat the same arguments with --save HASH to assign without applying.");
            Console.WriteLine("Supply --overrides as one YAML mapping. --clear resets both lists. Switching starts without exceptions.");
            return 0;
        }

        string? profile = null, source = null, overrides = null, save = null;
        var clear = false;
        var excludes = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]) && !args[i + 1].StartsWith('-');
            switch (args[i])
            {
                case "--source" when value && source is null:
                    source = args[++i];
                    break;
                case "--exclude" when value:
                    excludes.Add(args[++i]);
                    break;
                case "--overrides" when value && overrides is null:
                    overrides = args[++i];
                    break;
                case "--clear" when !clear:
                    clear = true;
                    break;
                case "--save" when value && save is null:
                    save = args[++i];
                    break;
                case var name when !name.StartsWith('-') && profile is null:
                    profile = name;
                    break;
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }

        try
        {
            source ??= Directory.GetCurrentDirectory();
            var plan = await MachineAssignment.PlanAsync(transport, source, profile,
                clear || excludes.Count > 0 ? excludes : null, overrides ?? (clear ? "{}" : null));
            if (plan.Selection.Problem is { } error)
            {
                Console.Error.WriteLine(ToolText.Clean(error));
                return 2;
            }

            if (plan.IsFlat)
            {
                Console.Error.WriteLine("This source has no profiles to assign. Use status to check it or setup to review changes.");
                return 2;
            }

            if (plan.Selection.Profile is null)
            {
                Console.Error.WriteLine("No active profile here. Use preview to see the choices, then assign NAME.");
                return 2;
            }

            var reviewed = await ProfileProvisioning.ReviewAsync(transport, plan);
            foreach (var line in reviewed.Details)
            {
                Console.WriteLine(ToolText.Clean(line));
            }

            if (save is null)
            {
                Console.WriteLine($"Repeat with --save {reviewed.Review} to assign. Nothing changed.");
                return 0;
            }

            await reviewed.SaveAsync(save);
            Console.WriteLine($"Assigned {plan.Selection.Profile}. Run status to check or setup to apply this profile.");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(ToolText.Clean(ex.Message));
            return 2;
        }
    }
}
