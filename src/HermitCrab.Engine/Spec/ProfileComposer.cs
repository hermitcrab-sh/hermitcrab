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
    public ProfileComposer.Choice? Choice { get; init; }
    public bool IsDirect { get; init; }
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
    public IReadOnlyList<string> MachineExcludes { get; init; } = [];
}

/// <summary>Previews a composition entirely from its text, independently of machine state.</summary>
public static class ProfileComposer
{
    public const string FlatProfile = "default";
    public const string FlatGroup = "default";

    private static readonly HashSet<string> RootKeys = ["groups", "profiles", .. ProfileParser.SectionNames];

    public static bool IsFlat(string yaml) =>
        ProfileParser.Document(yaml, []) is { } root && ProfileParser.IsFlatDocument(root);

    public static bool IsComposition(string yaml)
    {
        if (ProfileParser.Document(yaml, []) is { } root)
        {
            return root is YamlSequenceNode || root is YamlMappingNode map &&
                map.Children.Keys.Any(k => k is YamlScalarNode { Value: { } name } && RootKeys.Contains(name));
        }

        // A lexical error can hide the opening flow key, or a stray indent can
        // end the mapping before a later block key. Only use hints for failed trees.
        var names = "(?:" + string.Join('|', RootKeys) + ")";
        var key = $"""(?:{names}|'{names}'|"{names}")[ \t]*:""";
        const string trivia = @"(?:\s|#[^\r\n]*[\r\n])*";
        const string start = @"\A\uFEFF?" + trivia + @"(?:---(?=\s)" + trivia + @")?";
        return HasCompositionKeyEvent(yaml) ||
            Regex.IsMatch(yaml, start + @"(?:\[|-(?=\s|$)|\{\s*" + key + ")") ||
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
            if (!parser.TryConsume<StreamStart>(out _) || !parser.TryConsume<DocumentStart>(out _))
            {
                return false;
            }

            if (!parser.TryConsume<MappingStart>(out _))
            {
                return parser.Current is SequenceStart;
            }

            while (parser.Current is not null and not MappingEnd)
            {
                if (parser.Current is Scalar key && RootKeys.Contains(key.Value))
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

    public static ProfilePreview Preview(string yaml, string? profile, TargetOs os) =>
        Compose(yaml, profile, os, [], "");

    public static ProfilePreview PreviewForMachine(string yaml, string profile, TargetOs os,
        IReadOnlyList<string> excludes, string overrides) =>
        Compose(yaml, profile, os, excludes, overrides);

    private static ProfilePreview Compose(string yaml, string? profile, TargetOs os,
        IReadOnlyList<string> excludes, string overrides)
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
                var local = new List<Request>();
                if (!string.IsNullOrWhiteSpace(overrides) && ProfileParser.Root(overrides, spec.Diagnostics) is { } mapping)
                {
                    local = spec.Entries(mapping, "machine.overrides");
                }

                items = Resolve(spec, selected, definition, os, excludes, local);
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
            MachineExcludes = [.. excludes],
        };
    }

    private static IReadOnlyList<ProfileEntry> Declarations(string group, List<Request> requests) =>
        [.. requests.Select(r => new ProfileEntry(r.Key, r.Kind, r.Choice.Display, [group], null)
            { Locations = [r.Location], Choice = r.Choice })];

    private static IReadOnlyList<ProfileEntry> Resolve(ProfileParser spec, string name, Definition profile, TargetOs os,
        IReadOnlyList<string> excludes, List<Request> local)
    {
        var requests = profile.Includes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Where(spec.Groups.ContainsKey)
            .SelectMany(group => spec.Groups[group].Select(r => (Group: group, Item: r)))
            .Where(x => x.Item.AppliesTo(os))
            .ToLookup(x => x.Item.Key, StringComparer.Ordinal);
        var overrides = profile.Overrides.Where(r => r.AppliesTo(os)).ToLookup(r => r.Key, StringComparer.Ordinal);
        var machine = local.Where(r => r.AppliesTo(os)).ToLookup(r => r.Key, StringComparer.Ordinal);
        var known = requests.Select(g => g.Key).Union(overrides.Select(g => g.Key)).Order(StringComparer.Ordinal).ToList();
        foreach (var key in excludes.Concat(local.Select(r => r.Key)).Distinct(StringComparer.Ordinal))
        {
            if (!known.Contains(key, StringComparer.Ordinal))
            {
                spec.Diagnostics.Add(new(DiagnosticSeverity.Error, $"Unknown machine exception `{key}` for {name} on {os}.", null));
            }
        }

        var items = new List<ProfileEntry>();
        foreach (var key in known)
        {
            if (Ambiguous(overrides[key], name) || Ambiguous(machine[key], "machine"))
            {
                continue;
            }
            var inheritedOverride = overrides[key].FirstOrDefault();
            var machineOverride = machine[key].FirstOrDefault();
            if (profile.Excludes.Contains(key) && inheritedOverride is not null)
            {
                spec.Error($"Profile `{name}` both excludes and overrides `{key}`.", inheritedOverride.Location);
                continue;
            }

            if (excludes.Contains(key, StringComparer.Ordinal))
            {
                if (machineOverride is not null)
                {
                    spec.Error($"Machine both excludes and overrides `{key}`.", machineOverride.Location);
                }
                spec.Diagnostics.Add(new(DiagnosticSeverity.Warning, $"Only on this machine: excluded {key}.", null));
                continue;
            }

            if (profile.Excludes.Contains(key) && machineOverride is null)
            {
                continue;
            }

            var replacement = machineOverride ?? inheritedOverride;
            var sources = requests[key].DistinctBy(x => (x.Group, x.Item.Choice)).ToList();
            var effective = replacement ?? sources[0].Item;
            var choice = effective.Choice;
            var display = choice.Display;
            if (effective.Kind == ItemKind.Toolchain)
            {
                if (ResolveToolchain(spec, name, key, sources, replacement, os) is not { } resolved)
                {
                    continue;
                }

                var implicitDefault = resolved.Via != ToolchainInstaller.Official && resolved.Default is null;
                display = implicitDefault ? $"{resolved.Display} (implicit default {resolved.Versions[0]})" : resolved.Display;
                choice = implicitDefault
                    ? new ToolchainChoice(resolved.Runtime, resolved.Via, resolved.Versions, resolved.Versions[0])
                    : resolved;
            }
            else if (replacement is null && sources.Select(x => x.Item.Choice).Distinct().Skip(1).Any())
            {
                var choices = string.Join(", ", sources.Select(x => $"{x.Group} ({x.Item.Location}) = {x.Item.Choice.Display}"));
                spec.Error($"Conflicting choices for `{key}`: {choices}. Exclude it or override it in `{name}`.", sources[0].Item.Location);
                continue;
            }

            var locations = sources.Select(x => x.Item.Location).ToList();
            string? explanation = null;
            if (replacement is not null)
            {
                var inherited = string.Join(", ", sources.Select(x => $"{x.Group} = {x.Item.Choice.Display}"));
                if (machineOverride is not null && inheritedOverride is not null)
                {
                    locations.Add(inheritedOverride.Location);
                    inherited = $"{name} = {inheritedOverride.Choice.Display} ({inherited})";
                }
                locations.Add(replacement.Location);
                var owner = machineOverride is null ? name : "Only on this machine";
                explanation = $"{owner} sets {replacement.Choice.Display}" + (inherited.Length == 0 ? "" : $" instead of {inherited}");
            }

            items.Add(new ProfileEntry(key, effective.Kind, display,
                [.. sources.Select(x => x.Group)], explanation)
            {
                Locations = locations,
                Choice = choice,
                IsDirect = machineOverride is null && inheritedOverride is not null && profile.Direct.Contains(inheritedOverride),
            });
        }

        return items;

        bool Ambiguous(IEnumerable<Request> candidates, string owner)
        {
            var different = candidates.DistinctBy(r => r.Choice).ToArray();
            if (different.Length < 2)
            {
                return false;
            }

            var choices = string.Join(", ", different.Select(r => $"{r.Choice.Display} at {r.Location}"));
            spec.Error($"Conflicting overrides in {owner} for {different[0].Key}: {choices}.", different[1].Location);
            return true;
        }
    }

    private static ToolchainChoice? ResolveToolchain(ProfileParser spec, string profile, string key,
        List<(string Group, Request Item)> sources, Request? replacement, TargetOs os)
    {
        // Overrides replace the entire runtime, even when the inherited installers disagree.
        var effective = replacement is null ? sources : [($"profile {profile} override", replacement)];
        var choices = effective.Select(x => (ToolchainChoice)x.Item.Choice).ToList();
        var first = choices[0];
        var via = first.Via;
        var runtime = first.Runtime;

        ToolchainChoice? Conflict(string reason)
        {
            var origins = string.Join(", ", effective.Select(x => $"{x.Group} ({x.Item.Location}) = {x.Item.Choice.Display}"));
            spec.Error($"{reason} for `{key}`: {origins}.", effective[0].Item.Location);
            return null;
        }

        if (choices.Any(c => c.Via != via))
        {
            return Conflict("Conflicting installers");
        }

        var versions = choices.SelectMany(c => c.Versions).Distinct(StringComparer.Ordinal).ToList();
        var installer = runtime.Installer(via, os);
        if (installer is null || versions.Any(version => !installer.Takes(version)))
        {
            return Conflict($"Selection unavailable on {RuntimeCatalog.DisplayOs(os)}");
        }

        if (via == ToolchainInstaller.Official && runtime.Id is "rust" or "go" && versions.Count > 1)
        {
            return Conflict($"Only one official {runtime.Name} version can be selected");
        }

        var defaults = choices.Select(c => c.Default).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (via != ToolchainInstaller.Official && versions.Count > 1 && defaults.Count != 1)
        {
            return Conflict($"Multiple versions via {RuntimeCatalog.ViaName(via)} require exactly one distinct `default`");
        }

        return new(runtime, via, versions, defaults.SingleOrDefault());
    }

    internal sealed record Definition(IReadOnlyList<string> Includes, HashSet<string> Excludes,
        List<Request> ExplicitOverrides, List<Request> Direct)
    {
        // Settings pins, generation and asset sharing must see every profile-local declaration.
        public IEnumerable<Request> Overrides => ExplicitOverrides.Concat(Direct);
    }

    internal sealed record Request(string Key, ItemKind Kind, Choice Choice, SourceLocation Location, TargetOs? Os = null)
    {
        public bool AppliesTo(TargetOs os) => (Os is null || Os == os) && (Kind != ItemKind.Font || RepoFonts.Oses.Contains(os));
    }

    public enum ScalarType { String, Boolean, Number, Null }

    // Keep typed choices for equality. Arbitrary script names can contain the display separators.
    public record Choice(string Display);

    public sealed record TextChoice(string Text) : Choice(Text);

    public sealed record PackageChoice(string Id, int? Stage, string? Note, string? SetupCheck,
        string? SetupLaunch, bool SetupWait, Library.LibraryRef? Recipe = null)
        : Choice(Id + (Stage is null ? "" : $" (stage {Stage})") + (Recipe is null ? "" : $" · {Recipe}"));

    public sealed record ToolchainChoice(Runtime Runtime, ToolchainInstaller Via, IReadOnlyList<string> Versions, string? Default)
        : Choice($"{string.Join(", ", Versions)} via {RuntimeCatalog.ViaName(Via)}" + (Default is null ? "" : $" (default {Default})"));

    public sealed record CustomSetting(string Check, string Apply, string? Note)
        : Choice($"check: {Check}, apply: {Apply}" + (Note is null ? "" : $", note: {Note}"));

    public sealed record SettingChoice(string Value, ScalarType Type)
        : Choice(Type == ScalarType.String && ProfileParser.ScalarTypeOf(Value) != ScalarType.String ? $"\"{Value}\"" : Value);
}
