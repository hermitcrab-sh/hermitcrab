using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

/// <summary>A null confirmation means conflicts must be resolved before a write is possible.</summary>
public sealed record ProfileExchangeReview(string Summary, string? Confirmation);

/// <summary>Offline sharing of one group. All inputs are local files, including binary assets.</summary>
public static partial class ProfileExchange
{
    private const string Lock = ProfileSettings.FileName;
    private const string Ignore = ".chezmoiignore";
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private static JsonObject Object(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 24 })
            as JsonObject ?? throw new InvalidDataException("Expected a JSON object.");

    private static string Name(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 128 ||
            !ToolText.IsPrintable(name) || name.Contains('\n'))
        {
            throw new InvalidDataException("Expected a one-line group name of at most 128 characters.");
        }

        return name;
    }

    private static string Text(byte[] bytes) => Utf8.GetString(bytes).TrimStart('\uFEFF');

    private static byte[] Encode(string text, byte[]? original) =>
        Utf8.GetBytes(original is not null && original.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? "\uFEFF" + text : text);

    public static void Export(string source, string name, string bundle)
    {
        var root = LocalPath(source);
        var destination = LocalPath(bundle);
        var yaml = Text(RequiredFile(Path.Combine(root, SpecLoader.FileName), MaxText));
        var composition = new Composition(yaml);
        var group = composition.Group(Name(name));
        var requests = composition.Spec.Groups[name];
        var lockJson = requests.Any(r => r.Choice is ProfileComposer.SettingChoice)
            ? Text(RequiredFile(Path.Combine(root, Lock), MaxText)) : null;
        var pins = Object(ProfileSettings.Subset(yaml, name, lockJson));
        var references = References(requests).ToList();
        var assets = Collect(root, references);
        Decode(assets, references);

        var document = new JsonObject
        {
            ["version"] = 1,
            ["name"] = name,
            ["group"] = group,
            ["settings"] = pins,
            ["assets"] = assets,
        };
        var data = Utf8.GetBytes(document.ToJsonString(Pretty));
        if (data.Length > MaxBundle)
        {
            throw new InvalidDataException("Bundle exceeds 64 MiB.");
        }

        if (!Directory.Exists(Path.GetDirectoryName(destination)) || File.Exists(destination) || Directory.Exists(destination))
        {
            throw new IOException($"Choose a new bundle file in an existing directory: {destination}");
        }

        WriteChanges([new Change(destination, null, data)]);
    }

    public static ProfileExchangeReview Review(string source, string bundle, bool update = false,
        string? rename = null, bool replaceAssets = false) =>
        Plan(source, bundle, update, rename, replaceAssets, out _);

    public static void Confirm(string source, string bundle, string confirmation, bool update = false,
        string? rename = null, bool replaceAssets = false)
    {
        var review = Plan(source, bundle, update, rename, replaceAssets, out var changes);
        if (review.Confirmation is null || review.Confirmation != confirmation)
        {
            throw new InvalidDataException("Conflict or stale confirmation. Review the group again without --confirm.");
        }

        WriteChanges(changes);
    }

    private static ProfileExchangeReview Plan(string source, string bundle, bool update, string? rename,
        bool replaceAssets, out List<Change> changes)
    {
        var root = LocalPath(source);
        var input = LocalPath(bundle);
        var data = RequiredFile(input, MaxBundle);
        var document = Object(Text(data));
        if (document.Count != 5 || document["version"]?.ToJsonString() != "1" ||
            document["name"] is not JsonValue origin || !origin.TryGetValue<string>(out var original) ||
            document["group"] is not JsonObject group || document["assets"] is not JsonObject assets ||
            document["settings"] is not JsonObject settings)
        {
            throw new InvalidDataException("Expected a version 1 group bundle with name, group, settings and assets.");
        }

        var name = Name(rename ?? original);
        var path = Path.Combine(root, SpecLoader.FileName);
        var before = RequiredFile(path, MaxText);
        var yaml = Text(before);
        var local = new Composition(yaml);
        var exists = local.Spec.Groups.ContainsKey(name);
        var result = new StringBuilder();
        var conflicts = new List<string>();
        changes = [new Change(input, data, data)];

        result.AppendLine($"{(update ? "Update" : "Import")} {Name(original)} as {name} in {root}");
        result.AppendLine("Permissions: repository files only. No commands run, no grants or profile selection.");
        result.AppendLine("New files: owner read/write on Unix, inherited permissions on Windows.");
        if (local.Spec.Groups.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase) && k != name) is { } other)
        {
            conflicts.Add($"Group name collides with '{other}'. Choose --as NAME.");
        }

        if (exists != update)
        {
            conflicts.Add(exists ? $"Group '{name}' already exists. Choose --as NAME or review an update."
                : $"Group '{name}' does not exist. Import first.");
        }

        result.AppendLine($"--- {SpecLoader.FileName} / groups / {name}");
        if (exists)
        {
            Show(result, "- ", local.Group(name).ToJsonString(Pretty));
        }

        Show(result, "+ ", group.ToJsonString(Pretty));
        var edited = local.Put(name, group);
        var next = new Composition(edited);
        var after = Encode(edited, before);
        if (after.Length > MaxText)
        {
            throw new InvalidDataException("Resulting profile YAML exceeds 2 MiB.");
        }

        var affected = next.Spec.Profiles.Where(pair => pair.Value.Includes.Contains(name)).Select(pair => pair.Key).ToList();
        result.AppendLine("Affected profiles: " + (affected.Count == 0 ? "none" : string.Join(", ", affected)));
        foreach (var profile in affected)
        {
            foreach (var os in Enum.GetValues<TargetOs>())
            {
                foreach (var diagnostic in ProfileComposer.Preview(edited, profile, os).Diagnostics)
                {
                    result.AppendLine($"{profile} / {os}: {diagnostic}");
                    if (diagnostic.Severity == DiagnosticSeverity.Error)
                    {
                        conflicts.Add($"{profile} / {os}: {diagnostic.Message}");
                    }
                }
            }
        }

        PlanPins(root, edited, name, settings, changes, result, conflicts);
        PlanAssets(root, name, local.Spec, next.Spec.Groups[name], assets, update, replaceAssets, changes, result, conflicts);
        changes.Add(new Change(path, before, after));
        if (changes.Skip(1).Any(c => c.Path.Equals(input, StringComparison.OrdinalIgnoreCase)))
        {
            conflicts.Add("Bundle path collides with a destination.");
        }

        var state = new JsonArray(update, name, replaceAssets);
        foreach (var change in changes)
        {
            if (change.Changed && change.Mode is { } mode)
            {
                var relative = Path.GetRelativePath(root, change.Path);
                result.AppendLine($"Existing permissions on {relative}: {Convert.ToString((int)mode, 8)}");
                if ((mode & (UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit)) != 0)
                {
                    conflicts.Add($"Special permissions on {relative}. Cannot replace it.");
                }
            }

            JsonNode snapshot = new JsonArray(change.Path, change.Mode?.ToString(),
                change.Before is null ? null : Hash(change.Before), Hash(change.After));
            state.Add(snapshot);
        }

        foreach (var conflict in conflicts.Distinct())
        {
            result.AppendLine("CONFLICT: " + conflict);
        }

        var confirmation = conflicts.Count == 0 ? Hash(Utf8.GetBytes(state.ToJsonString())) : null;
        return new ProfileExchangeReview(ToolText.Printable(result.ToString()), confirmation);
    }

    private static void PlanAssets(string root, string name, ProfileParser local, List<ProfileComposer.Request> requests,
        JsonObject assets, bool update, bool replaceAssets, List<Change> changes, StringBuilder result, List<string> conflicts)
    {
        var references = References(requests).ToList();
        var files = Decode(assets, references);
        var prior = References(local.Groups.GetValueOrDefault(name) ?? [], validate: false).ToList();
        var shared = References(local.Groups.Where(p => p.Key != name).SelectMany(p => p.Value)
            .Concat(local.Profiles.Values.SelectMany(p => p.Overrides)), validate: false).ToList();

        foreach (var family in references.Where(a => a.Font && Directory.Exists(InRepo(root, a.Path))).Distinct())
        {
            foreach (var extra in FontFiles(root, family.Path).Where(p => !files.ContainsKey(p)))
            {
                conflicts.Add($"Font family would also include an unrelated file: {extra}");
            }
        }

        var remaining = MaxBundle / 2;
        foreach (var (relative, bytes) in files)
        {
            var target = InRepo(root, relative);
            var roles = references.Where(a => a.Matches(relative)).Select(a => a.Role).Distinct().ToArray();
            var font = roles.Contains("font");
            if (roles.Contains("dotfile") && Path.Exists(InRepo(root, relative + ".tmpl")))
            {
                conflicts.Add($"Path collision: {relative}.tmpl already supplies the same dotfile as {relative}.");
                continue;
            }

            if (Directory.Exists(target))
            {
                conflicts.Add($"Path collision: directory at {relative}.");
                continue;
            }

            var previous = Read(target, remaining);
            remaining -= previous?.Length ?? 0;
            var change = new Change(target, previous, bytes);
            changes.Add(change);
            result.AppendLine($"--- {string.Join("/", roles)} {relative}");
            if (previous is null && shared.Any(a => a.Matches(relative)))
            {
                conflicts.Add($"Path collision: {relative} would supply a missing file to another group or profile.");
            }

            if (previous is not null && change.Changed)
            {
                if (!update || !prior.Any(a => a.Matches(relative)) || shared.Any(a => a.Matches(relative)))
                {
                    conflicts.Add($"Path collision: {relative} is not exclusive to this group.");
                    result.AppendLine($"- Existing file SHA256 {Hash(previous)}");
                }
                else
                {
                    if (!replaceAssets)
                    {
                        conflicts.Add($"Path collision: review with --replace-assets to replace {relative}.");
                    }

                    DescribeFile(result, relative, previous, "- ", font);
                }
            }

            DescribeFile(result, relative, bytes, change.Changed ? "+ " : "= ", font);
        }

        foreach (var old in prior.Where(a => !references.Contains(a)))
        {
            result.AppendLine($"Keep former {old.Role} on disk: {old.Path}");
        }

    }

    private static void PlanPins(string root, string yaml, string name, JsonObject settings,
        List<Change> changes, StringBuilder result, List<string> conflicts)
    {
        var supplied = settings.ToJsonString();
        var canonical = Object(ProfileSettings.Merge(null, supplied));
        var subset = ProfileSettings.Subset(yaml, name, supplied);
        if (!JsonNode.DeepEquals(Object(subset), canonical) || !JsonNode.DeepEquals(settings, canonical))
        {
            throw new InvalidDataException("Bundle contains unrelated setting pins.");
        }

        if (canonical["pins"] is not JsonArray { Count: > 0 })
        {
            return;
        }

        result.AppendLine($"--- {Lock} / reviewed definitions, code, sessions and approvals");
        Show(result, "+ ", canonical.ToJsonString(Pretty));
        var path = Path.Combine(root, Lock);
        var before = Read(path, MaxText);
        try
        {
            var merged = ProfileSettings.Merge(before is null ? null : Text(before), subset);
            var updated = Encode(merged, before);
            if (updated.Length > MaxText)
            {
                throw new InvalidDataException("Merged settings lock exceeds 2 MiB.");
            }

            changes.Add(new Change(path, before, updated));
        }
        catch (InvalidDataException ex)
        {
            conflicts.Add($"{Lock}: {ex.Message}");
            return;
        }

        var ignore = Path.Combine(root, Ignore);
        var original = Read(ignore, MaxText);
        var content = original is null ? null : Text(original);
        var ignored = ProfileSettings.EnsureIgnored(content);
        var change = new Change(ignore, original, Encode(ignored, original));
        changes.Add(change);
        if (change.Changed)
        {
            result.AppendLine($"--- {Ignore}");
            if (ignored.StartsWith(content ?? "", StringComparison.Ordinal))
            {
                Show(result, "+ ", ignored[(content?.Length ?? 0)..]);
            }
            else
            {
                Show(result, "- ", content ?? "");
                Show(result, "+ ", ignored);
            }
        }
    }
}
