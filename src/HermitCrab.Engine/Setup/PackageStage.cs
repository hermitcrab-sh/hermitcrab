using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Setup;

/// <summary>The ordinary installer applies a whole package file. Only give this apply the resources
/// in the current stage, in an isolated chezmoi source with its own script state.</summary>
internal static class PackageStage
{
    internal static async Task<FixOutcome> InstallAsync(CheckContext context, IEnumerable<ItemResult> items, bool terminal, CancellationToken ct,
        bool toolchainPrerequisites = false)
    {
        if (context.DisabledBackends.Contains(BackendSwitches.Chezmoi))
        {
            return new FixOutcome(false, "Package stages require chezmoi.", "");
        }

        var windows = context.Target.Os == TargetOs.Windows;
        var files = items.GroupBy(r => r.Item.Item.Backend == PackageBackend.Mise ? MiseConfigParser.Name
            : r.Item.Native?.File ?? (windows ? Workspace.WingetConfigurationName : Workspace.BrewfileName));
        try
        {
            foreach (var file in files)
            {
                string subset, installer, filename;
                if (file.Key == MiseConfigParser.Name)
                {
                    // A plain mise install would also install all the unrelated tools in the global config.
                    subset = MiseRequests(file);
                    installer = windows ? MiseWindowsInstaller : MiseInstaller;
                    filename = "tools.txt";
                }
                else if (toolchainPrerequisites && !windows)
                {
                    // Only the catalog's prerequisite formulae. The original Brewfile can contain
                    // arbitrary Ruby and stays intact for the full apply.
                    var formulae = file.Select(r => r.Item.Native?.Id ?? r.Id).Distinct(StringComparer.OrdinalIgnoreCase);
                    subset = string.Concat(formulae.Select(id => $"brew \"{id}\"\n"));
                    installer = BrewInstaller;
                    filename = Workspace.BrewfileName;
                }
                else
                {
                    var path = BackendResults.Combine(context.SourceDirectory, file.Key, context.Target);
                    var text = await context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)
                        ?? throw new InvalidDataException($"Missing package file {file.Key}.");
                    var ids = file.Select(r => r.Item.Native?.Id ?? r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    subset = windows ? Winget(text, ids, includeDependencies: toolchainPrerequisites) : Brew(text, ids);
                    installer = windows ? WinGetInstaller : BrewInstaller;
                    filename = windows ? Workspace.WingetConfigurationName : Workspace.BrewfileName;
                }
                var installed = await context.Transport.WithTempDirectoryAsync(async directory =>
                {
                    string At(string name) => BackendResults.Combine(directory, name, context.Target);
                    var source = At("source");
                    var input = At(filename);
                    var script = BackendResults.Combine(source, windows ? "run_install.ps1" : "run_install.sh", context.Target);
                    await context.Transport.WriteFileAsync(input, subset, ct).ConfigureAwait(false);
                    await context.Transport.WriteFileAsync(script, installer, ct).ConfigureAwait(false);
                    await context.Transport.WriteFileAsync(At("config.toml"), "", ct).ConfigureAwait(false);
                    string[] tty = terminal ? [] : ["--no-tty"];
                    return await ToolLocator.RunAsync(context.Transport, ToolLocator.Chezmoi(context.Target), exe =>
                        new CommandRequest(exe, ["--source", source, "--config", At("config.toml"), "--persistent-state", At("state.db"),
                            "--destination", directory, .. tty, "apply"])
                        {
                            Environment = new Dictionary<string, string> { ["HERMITCRAB_STAGE_FILE"] = input },
                            Interactive = true,
                            Timeout = Fixer.ApplyTimeout,
                        }, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                if (!installed.Ok)
                {
                    return new FixOutcome(false, $"Installing from {file.Key} failed. {BackendResults.Why(installed, "chezmoi")}", "");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or YamlException or NotSupportedException)
        {
            return new FixOutcome(false, $"Couldn't prepare the package stage: {ex.Message}", "");
        }

        return new FixOutcome(true, "Package stage finished.", "");
    }

    // A Brewfile is Ruby. Never lift a line out of a conditional or split a multi-line declaration.
    internal static string Brew(string source, HashSet<string> ids)
    {
        var lines = new List<string>();
        var entries = BrewfileParser.Declarations(source).ToDictionary(e => e.Location!.Value.Line);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var number = 0;
        foreach (var line in source.Split('\n'))
        {
            number++;
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.Contains(';') || trimmed.EndsWith(',') || trimmed.EndsWith('\\'))
            {
                throw new InvalidDataException($"Stages need one declaration per Brewfile line. Check line {number}.");
            }

            if (trimmed.StartsWith("tap ", StringComparison.Ordinal) || trimmed.StartsWith("cask_args ", StringComparison.Ordinal))
            {
                lines.Add(line);
            }
            else if (!entries.TryGetValue(number, out var entry))
            {
                throw new InvalidDataException($"Can't safely separate Brewfile line {number}. Use simple package declarations for stages.");
            }
            else if (ids.Contains(entry.Id))
            {
                found.Add(entry.Id);
                lines.Add(line);
            }
        }

        if (!found.SetEquals(ids))
        {
            throw new InvalidDataException("The staged packages no longer match the Brewfile.");
        }

        return string.Join('\n', lines) + "\n";
    }

    internal static string Winget(string source, HashSet<string> ids, bool includeDependencies = false)
    {
        var packages = WingetConfigurationParser.Parse(source);
        var selected = packages.Packages.Where(p => ids.Contains(p.PackageId)).ToList();
        if (packages.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            || selected.Count != ids.Count || !ids.SetEquals(selected.Select(p => p.PackageId)))
        {
            throw new InvalidDataException("Each staged package needs one matching WinGet resource.");
        }

        var stream = new YamlStream();
        stream.Load(new StringReader(source));
        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode["properties"]["resources"] is not YamlSequenceNode resources)
        {
            throw new InvalidDataException("Expected one WinGet configuration.");
        }

        var positions = selected.Select(p => p.Location).ToHashSet();
        if (includeDependencies)
        {
            IncludeDependencies(resources, positions);
        }

        var names = selected.Select(p => p.ResourceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var node in resources.Children.ToList())
        {
            if (!positions.Contains(new SourceLocation((int)node.Start.Line, (int)node.Start.Column)))
            {
                resources.Children.Remove(node);
            }
            else if (!includeDependencies && node is YamlMappingNode map && map.Children.TryGetValue(new YamlScalarNode("dependsOn"), out var dependencies)
                && (dependencies is not YamlSequenceNode list || list.Children.Any(d => d is not YamlScalarNode name || !names.Contains(name.Value))))
            {
                throw new InvalidDataException("A WinGet dependency is outside the install stage. Keep dependent resources together.");
            }
        }

        using var output = new StringWriter();
        stream.Save(output, assignAnchors: false);
        return output.ToString();
    }

    // WinGet resolves dependsOn by resource id, including resources that aren't packages.
    // Keep the original order and declarations, even for dependencies already installed.
    private static void IncludeDependencies(YamlSequenceNode resources, HashSet<SourceLocation> positions)
    {
        static SourceLocation At(YamlNode node) => new((int)node.Start.Line, (int)node.Start.Column);
        static string? Id(YamlMappingNode node) =>
            node.Children.TryGetValue(new YamlScalarNode("id"), out var id) ? (id as YamlScalarNode)?.Value?.Trim() : null;

        var nodes = resources.Children.OfType<YamlMappingNode>().ToList();
        var byId = nodes.Where(n => !string.IsNullOrEmpty(Id(n))).ToLookup(n => Id(n)!, StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<YamlMappingNode>(nodes.Where(n => positions.Contains(At(n))));
        while (pending.TryDequeue(out var node))
        {
            if (!node.Children.TryGetValue(new YamlScalarNode("dependsOn"), out var dependencies))
            {
                continue;
            }

            if (dependencies is not YamlSequenceNode list)
            {
                throw new InvalidDataException("WinGet dependsOn must be a list of resource ids.");
            }

            foreach (var dependency in list)
            {
                var id = (dependency as YamlScalarNode)?.Value?.Trim();
                if (string.IsNullOrEmpty(id) || byId[id].ToArray() is not [var required])
                {
                    throw new InvalidDataException($"Expected one WinGet resource for dependency '{id}'.");
                }

                if (positions.Add(At(required)))
                {
                    pending.Enqueue(required);
                }
            }
        }
    }

    private static string MiseRequests(IEnumerable<ItemResult> items)
    {
        var requests = new List<string>();
        foreach (var item in items)
        {
            if (item.Item.Native is not { } tool || tool.Requested.Any(v => v.Contains('\n') || v.Contains('\r')))
            {
                throw new InvalidDataException($"Check the mise config entry for {item.Id}.");
            }

            requests.AddRange(tool.Requested.DefaultIfEmpty(item.Item.Item.Version!).Select(v => $"{tool.Id}@{v}"));
        }

        return string.Join('\n', requests) + "\n";
    }

    private const string MiseInstaller = """
        #!/bin/sh
        command -v mise >/dev/null 2>&1 || PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        set --
        while IFS= read -r tool; do set -- "$@" "$tool"; done < "$HERMITCRAB_STAGE_FILE"
        [ "$#" -gt 0 ] || exit 1
        exec mise install "$@"
        """;

    private const string MiseWindowsInstaller = $$$"""
        {{{RepoSetup.MiseWindowsBootstrap}}}
        $tools = @(Get-Content -Encoding UTF8 -LiteralPath $env:HERMITCRAB_STAGE_FILE)
        if (-not $tools.Count) { exit 1 }
        mise install @tools
        exit $LASTEXITCODE
        """;

    private const string BrewInstaller = """
        #!/bin/sh
        command -v brew >/dev/null 2>&1 || PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        exec brew bundle --file="$HERMITCRAB_STAGE_FILE" --no-upgrade
        """;

    private const string WinGetInstaller = """
        winget configure -f $env:HERMITCRAB_STAGE_FILE --accept-configuration-agreements
        exit $LASTEXITCODE
        """;
}
