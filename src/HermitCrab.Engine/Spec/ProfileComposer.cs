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
        const string trivia = @"(?:\s|#[^\r\n]*[\r\n])*";
        return HasCompositionKeyEvent(yaml) ||
            Regex.IsMatch(yaml, @"\A\uFEFF?" + trivia + @"(?:---(?=\s)" + trivia + @")?\{\s*" + key) ||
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
            var effective = replacement ?? sources[0].Item;
            var display = effective.Choice.Display;
            if (effective.Kind == ItemKind.Toolchain)
            {
                if (ResolveToolchain(spec, name, key, sources, replacement, os) is not { } resolved)
                {
                    continue;
                }

                display = resolved;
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
                locations.Add(replacement.Location);
                var inherited = string.Join(", ", sources.Select(x => $"{x.Group} = {x.Item.Choice.Display}"));
                explanation = $"{name} sets {replacement.Choice.Display}" + (sources.Count == 0 ? "" : $" instead of {inherited}");
            }

            items.Add(new ProfileEntry(key, effective.Kind, display,
                [.. sources.Select(x => x.Group)], explanation) { Locations = locations });
        }

        return items;
    }

    private static string? ResolveToolchain(ProfileParser spec, string profile, string key,
        List<(string Group, Request Item)> sources, Request? replacement, TargetOs os)
    {
        // Overrides replace the entire runtime, even when the inherited installers disagree.
        var effective = replacement is null ? sources : [($"profile {profile} override", replacement)];
        var choices = effective.Select(x => (ToolchainChoice)x.Item.Choice).ToList();
        var first = choices[0];
        var via = first.Via;
        var runtime = first.Runtime;

        string? Conflict(string reason)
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

        var merged = new ToolchainChoice(runtime, via, versions, defaults.SingleOrDefault());
        return via != ToolchainInstaller.Official && merged.Default is null
            ? $"{merged.Display} (implicit default {versions[0]})"
            : merged.Display;
    }

    internal sealed record Definition(IReadOnlyList<string> Includes, HashSet<string> Excludes, List<Request> Overrides);

    internal sealed record Request(string Key, ItemKind Kind, Choice Choice, SourceLocation Location, TargetOs? Os = null)
    {
        public bool AppliesTo(TargetOs os) => (Os is null || Os == os) && (Kind != ItemKind.Font || RepoFonts.Oses.Contains(os));
    }

    internal enum ScalarType { String, Boolean, Number, Null }

    // Keep typed choices for equality. Arbitrary script names can contain the display separators.
    internal record Choice(string Display);

    internal sealed record ToolchainChoice(Runtime Runtime, ToolchainInstaller Via, IReadOnlyList<string> Versions, string? Default)
        : Choice($"{string.Join(", ", Versions)} via {RuntimeCatalog.ViaName(Via)}" + (Default is null ? "" : $" (default {Default})"));

    internal sealed record CustomSetting(string Check, string Apply, string? Note)
        : Choice($"check: {Check}, apply: {Apply}" + (Note is null ? "" : $", note: {Note}"));

    internal sealed record SettingChoice(string Value, ScalarType Type)
        : Choice(Type == ScalarType.String && ProfileParser.ScalarTypeOf(Value) != ScalarType.String ? $"\"{Value}\"" : Value);
}
