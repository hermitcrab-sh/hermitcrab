using System.Text.RegularExpressions;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Spec;

public sealed record ProfileEntry(
    string Key,
    ItemKind Kind,
    string Value,
    IReadOnlyList<string> Groups,
    string? Override)
{
    /// <summary>Group declarations in contributor order, followed by the profile override if present.</summary>
    public IReadOnlyList<SourceLocation> Locations { get; init; } = [];
}

public sealed record ProfilePreview(
    string? SelectedProfile,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Profiles,
    IReadOnlyList<string> Groups,
    IReadOnlyList<ProfileEntry> Items,
    IReadOnlyList<SpecDiagnostic> Diagnostics)
{
    /// <summary>Original declarations, before profile selection, OS filtering, exclusions or overrides.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ProfileEntry>> GroupItems { get; init; } =
        new Dictionary<string, IReadOnlyList<ProfileEntry>>();
}

/// <summary>Previews a composition entirely from its text, independently of machine state.</summary>
public static class ProfileComposer
{
    public static bool IsComposition(string yaml)
    {
        if (ProfileParser.Root(yaml, []) is { } root)
        {
            return root.Children.Keys.Any(k => k is YamlScalarNode { Value: "groups" or "profiles" });
        }

        // A lexical error can hide the opening flow key, or a stray indent can
        // end the mapping before a later block key. Only use hints for failed trees.
        const string key = """(?:groups|profiles|'groups'|'profiles'|"groups"|"profiles")[ \t]*:""";
        return HasCompositionKeyEvent(yaml) ||
            Regex.IsMatch(yaml, @"\A\uFEFF?\s*(?:---\s+)?\{\s*" + key) ||
            Regex.IsMatch(yaml, @"(?m)^\uFEFF?(?:---[ \t]+)?" + key + @"(?=[ \t\r\n]|$)");
    }

    private static bool HasCompositionKeyEvent(string yaml)
    {
        // A broken value can prevent the tree from loading. Read root keys before
        // their values so block and flow mappings still route to preview diagnostics.
        using var reader = new StringReader(yaml);
        var parser = new Parser(reader);
        try
        {
            if (!parser.TryConsume<StreamStart>(out _) || !parser.TryConsume<DocumentStart>(out _) ||
                !parser.TryConsume<MappingStart>(out _))
            {
                return false;
            }

            while (parser.Current is not null and not MappingEnd)
            {
                if (parser.Current is Scalar { Value: "groups" or "profiles" })
                {
                    return true;
                }

                parser.SkipThisAndNestedEvents(); // key
                parser.SkipThisAndNestedEvents(); // value
            }
        }
        catch (Exception ex) when (ex is YamlException or InvalidOperationException)
        {
            return false;
        }

        return false;
    }

    public static ProfilePreview Preview(string yaml, string? profile, TargetOs os)
    {
        var spec = new ProfileParser();
        spec.Parse(yaml);
        var profiles = spec.Profiles.ToDictionary(p => p.Key, p => p.Value.Includes, StringComparer.Ordinal);
        var selected = profile ?? profiles.Keys.FirstOrDefault();
        IReadOnlyList<ProfileEntry> items = [];
        if (selected is not null)
        {
            if (spec.Profiles.TryGetValue(selected, out var definition))
            {
                items = Resolve(spec, selected, definition, os);
            }
            else
            {
                spec.Diagnostics.Add(new(DiagnosticSeverity.Error, $"Unknown profile `{selected}`.", null));
                selected = null;
            }
        }

        return new ProfilePreview(selected, profiles, [.. spec.Groups.Keys], items, spec.Diagnostics)
        {
            GroupItems = spec.Groups.ToDictionary(g => g.Key, g => Declarations(g.Key, g.Value), StringComparer.Ordinal),
        };
    }

    private static IReadOnlyList<ProfileEntry> Declarations(string group, List<Request> requests) =>
        [.. requests.Select(r => new ProfileEntry(r.Key, r.Kind, r.Choice.Display, [group], null) { Locations = [r.Location] })];

    private static IReadOnlyList<ProfileEntry> Resolve(ProfileParser spec, string name, Definition profile, TargetOs os)
    {
        var requests = profile.Includes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Where(spec.Groups.ContainsKey)
            .SelectMany(group => spec.Groups[group].Select(r => (Group: group, Item: r)))
            .Where(x => x.Item.AppliesTo(os))
            .ToLookup(x => x.Item.Key, StringComparer.Ordinal);
        var overrides = profile.Overrides.Where(r => r.AppliesTo(os)).ToLookup(r => r.Key, StringComparer.Ordinal);
        var items = new List<ProfileEntry>();
        var tools = new List<ResolvedTool>();
        foreach (var key in requests.Select(g => g.Key).Union(overrides.Select(g => g.Key)).Order(StringComparer.Ordinal))
        {
            var replacement = overrides[key].FirstOrDefault();
            if (profile.Excludes.Contains(key))
            {
                if (replacement is not null)
                {
                    spec.Error($"Profile `{name}` both excludes and overrides `{key}`.", replacement.Location);
                }

                continue;
            }

            var sources = requests[key].DistinctBy(x => x.Group, StringComparer.Ordinal).ToList();
            if (replacement is null && sources.Select(x => x.Item.Choice).Distinct().Skip(1).Any())
            {
                var choices = string.Join(", ", sources.Select(x => $"{x.Group} ({x.Item.Location}) = {x.Item.Choice.Display}"));
                spec.Error($"Conflicting choices for `{key}`: {choices}. Exclude it or override it in `{name}`.", sources[0].Item.Location);
                continue;
            }

            var effective = replacement ?? sources[0].Item;
            if (effective.Choice is ToolchainChoice tool)
            {
                var installer = RuntimeCatalog.Find(tool.Runtime)?.Installer(tool.Via, os);
                if (installer is null || !installer.Takes(tool.Version))
                {
                    spec.Error($"`{key}` {tool.Display} is unavailable on {RuntimeCatalog.DisplayOs(os)}.", effective.Location);
                    continue;
                }

                var origin = replacement is null
                    ? string.Join(", ", sources.Select(x => $"{x.Group} ({x.Item.Location})"))
                    : $"profile {name} override ({replacement.Location})";
                tools.Add(new(items.Count, tool, effective.Location, $"{key} = {tool.Display} from {origin}"));
            }

            var locations = sources.Select(x => x.Item.Location).ToList();
            string? explanation = null;
            if (replacement is not null)
            {
                locations.Add(replacement.Location);
                var inherited = string.Join(", ", sources.Select(x => $"{x.Group} = {x.Item.Choice.Display}"));
                explanation = $"{name} sets {replacement.Choice.Display}" + (sources.Count == 0 ? "" : $" instead of {inherited}");
            }

            items.Add(new ProfileEntry(key, effective.Kind, effective.Choice.Display,
                [.. sources.Select(x => x.Group)], explanation) { Locations = locations });
        }

        CheckToolchains(spec, tools, items);
        return items;
    }

    private sealed record ResolvedTool(int Index, ToolchainChoice Tool, SourceLocation Location, string Description);

    private static void CheckToolchains(ProfileParser spec, List<ResolvedTool> tools, List<ProfileEntry> items)
    {
        foreach (var runtime in tools.GroupBy(t => t.Tool.Runtime, StringComparer.Ordinal))
        {
            var first = runtime.First();
            var via = first.Tool.Via;
            if (runtime.Any(t => t.Tool.Via != via))
            {
                var choices = string.Join(", ", runtime.Select(t => t.Description));
                spec.Error($"Conflicting installers for `{runtime.Key}`. Choose one installer: {choices}.", first.Location);
                continue;
            }

            var versions = runtime.GroupBy(t => t.Tool.Version, StringComparer.Ordinal).ToList();
            foreach (var duplicate in versions.Where(g => g.Count() > 1))
            {
                var ids = string.Join(", ", duplicate.Select(t => t.Description));
                spec.Error($"Duplicate installation under different IDs: {ids}.", duplicate.First().Location);
            }

            if (runtime.Key is "rust" or "go" && via == ToolchainInstaller.Official && versions.Count > 1)
            {
                var ids = string.Join(", ", runtime.Select(t => t.Description));
                spec.Error($"Only one official {RuntimeCatalog.Find(runtime.Key)!.Name} version can be selected. Exclude or override one of these entries: {ids}.", first.Location);
            }

            if (via == ToolchainInstaller.Official || versions.Count != runtime.Count())
            {
                continue;
            }

            if (versions.Count == 1 && !first.Tool.Default)
            {
                var item = items[first.Index];
                items[first.Index] = item with { Value = $"{item.Value} (implicit default)" };
            }
            else if (versions.Count > 1 && runtime.Count(t => t.Tool.Default) != 1)
            {
                var ids = string.Join(", ", runtime.Select(t => t.Description));
                spec.Error($"Multiple {runtime.Key} versions via {RuntimeCatalog.ViaName(via)} require exactly one `default: true`: {ids}.", first.Location);
            }
        }
    }

    internal sealed record Definition(IReadOnlyList<string> Includes, HashSet<string> Excludes, List<Request> Overrides);

    internal sealed record Request(string Key, ItemKind Kind, Choice Choice, SourceLocation Location, TargetOs? Os = null)
    {
        public bool AppliesTo(TargetOs os) => (Os is null || Os == os) && (Kind != ItemKind.Font || RepoFonts.Oses.Contains(os));
    }

    internal enum ScalarType { String, Boolean, Number, Null }

    // Keep typed choices for equality. Arbitrary script names can contain the display separators.
    internal record Choice(string Display);

    internal sealed record ToolchainChoice(string Runtime, string Version, ToolchainInstaller Via, bool Default)
        : Choice($"{Runtime} {Version} via {RuntimeCatalog.ViaName(Via)}" + (Default ? " (default)" : ""));

    internal sealed record CustomSetting(string Check, string Apply, string? Note)
        : Choice($"check: {Check}, apply: {Apply}" + (Note is null ? "" : $", note: {Note}"));

    internal sealed record SettingChoice(string Value, ScalarType Type)
        : Choice(Type == ScalarType.String && ProfileParser.ScalarTypeOf(Value) != ScalarType.String ? $"\"{Value}\"" : Value);
}
