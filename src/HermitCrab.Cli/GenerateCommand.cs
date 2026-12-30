using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

internal static class GenerateCommand
{
    private const string Usage = """
        usage: hermitcrab generate <profile> [--source DIR] [--os windows|macos|linux] [--write]

        Review the generated files for one profile. Defaults to the current directory
        and OS. --write saves the files after validation. Never runs apply or installs.
        --profile NAME can replace the positional name. --repo is an alias for --source.
        """;

    public static Task<int> RunAsync(ITransport transport, string[] args) => Task.FromResult(Run(args));

    private static int Run(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        string? profile = null, source = null;
        TargetOs? os = null;
        var write = false;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--write" && !write)
            {
                write = true;
            }
            else if (!arg.StartsWith('-') && profile is null)
            {
                profile = arg;
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith('-') && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                var value = args[++i];
                switch (arg)
                {
                    case "--source" or "--repo" when source is null:
                        source = value;
                        break;
                    case "--profile" when profile is null:
                        profile = value;
                        break;
                    case "--os" when os is null:
                        os = value.ToLowerInvariant() switch
                        {
                            "windows" => TargetOs.Windows,
                            "macos" => TargetOs.MacOS,
                            "linux" => TargetOs.Linux,
                            _ => null,
                        };
                        if (os is null)
                        {
                            return Invalid();
                        }
                        break;
                    default:
                        return Invalid();
                }
            }
            else
            {
                return Invalid();
            }
        }

        if (string.IsNullOrWhiteSpace(profile))
        {
            return Invalid();
        }

        source ??= ".";
        var target = os ?? (OperatingSystem.IsWindows() ? TargetOs.Windows
            : OperatingSystem.IsMacOS() ? TargetOs.MacOS : TargetOs.Linux);
        try
        {
            var plan = ProfileGeneration.Plan(source, ProfileGeneration.ReadYaml(source), profile, target);
            Console.WriteLine(ToolText.Printable($"{profile} / {RuntimeCatalog.OsName(target)} — {plan.Spec.Items.Count} items"));
            foreach (var diagnostic in plan.Diagnostics)
            {
                Console.Error.WriteLine(ToolText.Printable(diagnostic.ToString()));
            }
            foreach (var (path, script) in plan.Scripts)
            {
                Console.WriteLine(ToolText.Printable($"Review {path}\n{script}"));
            }
            foreach (var item in plan.Spec.Items.Where(i => i.SetupCheck is not null))
            {
                Console.WriteLine(ToolText.Printable($"{item.Id} setup check: {item.SetupCheck}"));
                if (item.SetupLaunch is not null)
                {
                    Console.WriteLine(ToolText.Printable($"Launch after approval: {item.SetupLaunch}"));
                }
            }
            foreach (var file in plan.Files.Where(f => f.Changed))
            {
                Console.WriteLine(ToolText.Printable(file.Diff));
            }
            if (!plan.CanWrite)
            {
                return 1;
            }
            if (plan.IsCurrent)
            {
                Console.WriteLine("Already current.");
            }
            else if (write)
            {
                ProfileGeneration.Write(plan);
                Console.WriteLine("Generated files saved. Nothing was applied.");
            }
            else
            {
                Console.WriteLine("Plan only. Use --write to save these files.");
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException)
        {
            Console.Error.WriteLine(ToolText.Printable(ex.Message));
            return 2;
        }

        static int Invalid()
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
    }
}
