using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

internal static class PreviewCommand
{
    private const string Usage = """
        usage: hermitcrab preview [--source DIR] [--profile NAME] [--os windows|macos|linux]

        Read only DIR/hermitcrab.yaml and show the flat source or the selected profile.
        Defaults to the current directory, the first declared profile and the current OS.
        No machine checks, script execution, installs or changes to the active profile.

        Example: hermitcrab preview --source . --profile office --os windows
        Exit codes: 0 success (warnings allowed), 1 profile or YAML errors, 2 usage or file errors.
        """;

    public static async Task<int> ValidateAsync(ITransport transport, string path)
    {
        try
        {
            var yaml = await transport.ReadFileAsync(path);
            if (yaml is null)
            {
                Console.Error.WriteLine(ToolText.Line($"No spec file at {path}."));
                return 1;
            }

            if (!ProfileComposer.IsComposition(yaml))
            {
                var spec = SpecLoader.Parse(yaml, path);
                return Report(spec.Diagnostics, $"{spec.Spec?.Items.Count} items");
            }

            var first = ProfileComposer.Preview(yaml, null, TargetOs.MacOS);
            var diagnostics = new HashSet<SpecDiagnostic>(first.Diagnostics);
            foreach (var name in first.Profiles.Keys)
            {
                foreach (var os in Enum.GetValues<TargetOs>())
                {
                    diagnostics.UnionWith(ProfileComposer.Preview(yaml, name, os).Diagnostics);
                }
            }
            return Report(diagnostics, ProfileComposer.IsFlat(yaml) ? "flat source" : $"{first.Profiles.Count} profiles");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(ToolText.Line($"Cannot read {path}: {ex.Message}"));
            return 2;
        }

        int Report(IEnumerable<SpecDiagnostic> diagnostics, string summary)
        {
            foreach (var diagnostic in diagnostics)
            {
                Console.Error.WriteLine(ToolText.Detail($"{path}:{diagnostic}"));
            }
            if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                return 1;
            }
            Console.WriteLine(ToolText.Line($"{path}: {summary}, no errors."));
            return 0;
        }
    }

    public static int Run(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        string? source = null, profile = null;
        TargetOs? os = null;
        for (var i = 0; i < args.Length; i += 2)
        {
            var flag = args[i];
            if (flag is not ("--source" or "--profile" or "--os"))
            {
                return Fail($"Unexpected argument '{flag}'.");
            }

            if (i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith('-'))
            {
                return Fail($"{flag} needs a value.");
            }

            var value = args[i + 1];
            switch (flag)
            {
                case "--source" when source is null:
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
                        return Fail($"Unknown OS '{value}'. Choose windows, macos or linux.");
                    }
                    break;
                default:
                    return Fail($"Specify {flag} only once.");
            }
        }

        var path = Path.Combine(source ?? ".", SpecLoader.FileName);
        string yaml;
        try
        {
            yaml = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Error($"Cannot read {path}: {ex.Message}");
            return 2;
        }

        var target = os ?? (OperatingSystem.IsWindows() ? TargetOs.Windows
            : OperatingSystem.IsMacOS() ? TargetOs.MacOS : TargetOs.Linux);
        var preview = ProfileComposer.Preview(yaml, profile, target);
        foreach (var diagnostic in preview.Diagnostics)
        {
            Error($"{path}:{diagnostic}");
        }

        if (preview.SelectedProfile is { } name && preview.Profiles.TryGetValue(name, out var groups))
        {
            var flat = ProfileComposer.IsFlat(yaml);
            Output(flat ? $"Source ({RuntimeCatalog.OsName(target)})" : $"Profile: {name} ({RuntimeCatalog.OsName(target)})");
            if (!flat && groups.Count > 0)
            {
                Output($"Included groups: {Names(groups)}");
            }
            Output($"Effective items ({preview.Items.Count}):");
            foreach (var item in preview.Items)
            {
                Output($"  {item.Key} ({item.Kind}): {item.Value}");
                if (!flat && item.Groups.Count > 0)
                {
                    var declarations = item.Override is null ? item.Locations : item.Locations.SkipLast(1);
                    Output($"    From: {Names(item.Groups)} ({string.Join(", ", declarations.Select(At))})");
                }

                if (item.Override is { } explanation)
                {
                    Output($"    Override: {explanation} ({At(item.Locations[^1])})");
                }
            }
        }

        return preview.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ? 1 : 0;

        static void Output(string line) => Console.WriteLine(ToolText.Printable(line).Replace('\n', ' '));

        static void Error(string line) => Console.Error.WriteLine(ToolText.Printable(line).Replace('\n', ' '));

        static string Names(IReadOnlyList<string> groups) => groups.Count == 0 ? "(none)" : string.Join(", ", groups);

        static string At(SourceLocation location) => $"{SpecLoader.FileName}:{location}";

        static int Fail(string message)
        {
            Error(message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
    }
}
