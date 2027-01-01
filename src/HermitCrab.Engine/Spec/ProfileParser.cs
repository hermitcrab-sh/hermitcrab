using System.Globalization;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using static HermitCrab.Engine.Spec.ProfileComposer;

namespace HermitCrab.Engine.Spec;

internal sealed class ProfileParser
{
    private static readonly Dictionary<string, ItemKind> Sections = new(StringComparer.Ordinal)
    {
        ["apps"] = ItemKind.Package,
        ["cli"] = ItemKind.Package,
        ["fonts"] = ItemKind.Font,
        ["dotfiles"] = ItemKind.Dotfile,
        ["toolchains"] = ItemKind.Toolchain,
        ["settings"] = ItemKind.Setting,
        ["folders"] = ItemKind.Folder,
        ["manual"] = ItemKind.Manual,
        ["wishes"] = ItemKind.Wish,
    };

    private static readonly Dictionary<string, ToolchainInstaller> Installers =
        Enum.GetValues<ToolchainInstaller>().ToDictionary(RuntimeCatalog.ViaName, StringComparer.Ordinal);

    private static readonly Dictionary<string, TargetOs> Platforms =
        Enum.GetValues<TargetOs>().ToDictionary(RuntimeCatalog.OsName, StringComparer.Ordinal);

    public Dictionary<string, List<Request>> Groups { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Definition> Profiles { get; } = new(StringComparer.Ordinal);
    public List<SpecDiagnostic> Diagnostics { get; } = [];

    internal static IEnumerable<string> SectionNames => Sections.Keys;

    internal static bool IsFlatDocument(YamlNode root) => root is YamlSequenceNode ||
        root is YamlMappingNode map && map.Children.Count > 0 &&
        map.Children.Keys.All(k => k is YamlScalarNode { Value: { } name } && Sections.ContainsKey(name));

    internal static YamlNode? Document(string yaml, List<SpecDiagnostic> diagnostics)
    {
        var stream = new YamlStream();
        using var reader = new StringReader(yaml);
        var scanner = new Scanner(reader);
        try
        {
            stream.Load(new Parser(scanner));
        }
        catch (YamlException ex)
        {
            diagnostics.Add(new(DiagnosticSeverity.Error, ex.GetBaseException().Message, At(ex.Start)));
            return null;
        }
        catch (InvalidOperationException)
        {
            // YamlDotNet can throw this when a block key interrupts a flow sequence.
            diagnostics.Add(new(DiagnosticSeverity.Error, "Invalid YAML syntax.", At(scanner.CurrentPosition)));
            return null;
        }

        if (stream.Documents.Count != 1)
        {
            var location = stream.Documents.Count == 0 ? new SourceLocation(1, 1) : At(stream.Documents[1].RootNode.Start);
            diagnostics.Add(new(DiagnosticSeverity.Error, "Expected one YAML document.", location));
            return null;
        }

        return stream.Documents[0].RootNode;
    }

    public static YamlMappingNode? Root(string yaml, List<SpecDiagnostic> diagnostics)
    {
        var root = Document(yaml, diagnostics);
        if (root is not null and not YamlMappingNode)
        {
            diagnostics.Add(new(DiagnosticSeverity.Error, "Expected a mapping.", At(root.Start)));
        }

        return root as YamlMappingNode;
    }

    public void Parse(string yaml)
    {
        if (Document(yaml, Diagnostics) is not { } root)
        {
            return;
        }

        if (IsFlatDocument(root))
        {
            Groups[FlatGroup] = root is YamlSequenceNode apps ? Packages("apps", apps) : Entries(root, "document");
            Profiles[FlatProfile] = new([FlatGroup], [], [], []);
            return;
        }

        if (root is YamlMappingNode map && map.Children.Keys.FirstOrDefault(k =>
            k is YamlScalarNode { Value: { } name } && (name == "items" || Sections.ContainsKey(name))) is { } mixed)
        {
            Error("Use only app lists, top-level sections, groups with profiles, or legacy `items` in a document. Do not mix formats.", At(mixed.Start));
            return;
        }

        var fields = Fields(root, "document", "groups", "profiles");
        if (fields.TryGetValue("groups", out var groups))
        {
            foreach (var (name, group, _) in Pairs(groups, "groups"))
            {
                Groups[name] = Entries(group, $"groups.{name}");
            }
        }

        if (Required(fields, root, "profiles") is { } profiles)
        {
            foreach (var (name, profile, _) in Pairs(profiles, "profiles"))
            {
                Profiles[name] = ParseProfile(name, profile);
            }

            if (profiles is YamlMappingNode && Profiles.Count == 0)
            {
                Error("Declare at least one profile.", At(profiles.Start));
            }
        }
    }

    private Definition ParseProfile(string name, YamlNode node)
    {
        var fields = Fields(node, $"profiles.{name}", ["includes", "excludes", "overrides", .. Sections.Keys]);
        var includes = new List<string>();
        if (fields.TryGetValue("includes", out var groups))
        {
            foreach (var (group, location) in Strings(groups, "includes"))
            {
                if (!Groups.ContainsKey(group))
                {
                    Error($"Unknown group `{group}` included by profile `{name}`.", location);
                }

                includes.Add(group);
            }
        }

        var replacements = fields.TryGetValue("overrides", out var overrides)
            ? Entries(overrides, $"profiles.{name}.overrides") : [];
        var direct = node is YamlMappingNode map ? Entries(map, $"profiles.{name}", direct: true) : [];
        foreach (var item in direct.Where(d => replacements.Any(r => r.Key == d.Key)))
        {
            Error($"Declare `{item.Key}` either directly in profile `{name}` or in its overrides, not both.", item.Location);
        }

        var excludes = new HashSet<string>(StringComparer.Ordinal);
        if (fields.TryGetValue("excludes", out var exclusions))
        {
            // An exclusion for another OS still matches. An excluded override gets its own error in Resolve.
            var knownGroups = groups is null ||
                groups is YamlSequenceNode list && list.Children.Count == includes.Count && includes.All(Groups.ContainsKey);
            var declared = knownGroups
                ? includes.Distinct(StringComparer.Ordinal).SelectMany(group => Groups[group]).Concat(replacements).Concat(direct)
                    .Select(r => r.Key).ToHashSet(StringComparer.Ordinal)
                : null;
            foreach (var (key, location) in Strings(exclusions, "excludes"))
            {
                // Split only the prefix. The ID may itself start with a dot.
                var parts = key.Split('.', 3);
                if (parts.Length < 2 || !Sections.ContainsKey(parts[0]) ||
                    (parts[0] == "settings"
                        ? parts.Length != 3 || !Platforms.ContainsKey(parts[1]) || string.IsNullOrWhiteSpace(parts[2])
                        : string.IsNullOrWhiteSpace(key[(parts[0].Length + 1)..])))
                {
                    Error($"Invalid exclusion `{key}`. Use section.id or settings.os.id.", location);
                    continue;
                }

                if (parts[0] == "toolchains" && (parts.Length != 2 || RuntimeCatalog.Find(parts[1]) is null))
                {
                    Error($"Unknown toolchain exclusion `{key}`. Use a runtime such as `toolchains.node`.", location);
                    continue;
                }

                if (excludes.Add(key) && declared is not null && !declared.Contains(key))
                {
                    Diagnostics.Add(new(DiagnosticSeverity.Warning,
                        $"Exclusion `{key}` matches no item in the groups included by profile `{name}`.", location));
                }
            }
        }

        return new Definition(includes, excludes, replacements, direct);
    }

    internal List<Request> Entries(YamlNode node, string path, bool direct = false)
    {
        var entries = new List<Request>();
        foreach (var (section, content, location) in Pairs(node, path))
        {
            if (!Sections.TryGetValue(section, out var kind))
            {
                if (!direct)
                {
                    Error($"Unknown key `{section}` in `{path}`.", location);
                }
                continue;
            }

            if (kind == ItemKind.Package && content is YamlSequenceNode packages)
            {
                entries.AddRange(Packages(section, packages));
                continue;
            }

            if (kind is ItemKind.Package or ItemKind.Font or ItemKind.Dotfile)
            {
                foreach (var (id, at) in Strings(content, section))
                {
                    if (kind == ItemKind.Font && !RepoFonts.IsItemPath(id))
                    {
                        Error($"Expected a font file or family under fonts/, got `{id}`.", at);
                        continue;
                    }

                    entries.Add(new($"{section}.{id}", kind, new TextChoice(id), at));
                }

                continue;
            }

            foreach (var (id, value, at) in Pairs(content, section))
            {
                var key = $"{section}.{id}";
                if (kind == ItemKind.Setting)
                {
                    Settings(entries, id, value, at);
                }
                else if (kind == ItemKind.Toolchain)
                {
                    if (Toolchain(id, value, at) is { } choice)
                    {
                        entries.Add(new(key, kind, choice, at));
                    }
                }
                else if (Text(value, key) is { } text)
                {
                    if (kind == ItemKind.Folder)
                    {
                        if (!WindowsFolders.Names.Contains(id, StringComparer.Ordinal) || !WindowsFolders.IsValidPath(text))
                        {
                            Error($"`{key}` needs a known Windows folder and an absolute Windows path.", at);
                            continue;
                        }

                        entries.Add(new(key, kind, new TextChoice(text), at, TargetOs.Windows));
                    }
                    else
                    {
                        entries.Add(new(key, kind, new TextChoice(text), at));
                    }
                }
            }
        }

        return entries;
    }

    private List<Request> Packages(string section, YamlSequenceNode packages)
    {
        var entries = new List<Request>();
        foreach (var package in packages)
        {
            if (package is YamlMappingNode map)
            {
                Package(entries, section, map);
            }
            else if (Text(package, section) is { } name)
            {
                entries.Add(new($"{section}.{name}", ItemKind.Package, new TextChoice(name), At(package.Start)));
            }
        }
        return entries;
    }

    private void Package(List<Request> entries, string section, YamlMappingNode map)
    {
        var fields = Fields(map, section, "id", "stage", "note", "os", "recipe", "setup-check", "setup-launch", "setup-wait");
        if (Required(fields, map, "id") is not { } node || Text(node, "id") is not { } id)
        {
            return;
        }

        string? Optional(string key) => fields.TryGetValue(key, out var value) ? Text(value, key) : null;
        int? stage = null;
        if (fields.TryGetValue("stage", out var number))
        {
            if (number is not YamlScalarNode scalar || !IsPlain(number) ||
                !int.TryParse(scalar.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
            {
                Error("Package stage must be a positive integer.", At(number.Start));
                return;
            }
            stage = value;
        }

        TargetOs? platform = null;
        if (Optional("os") is { } os)
        {
            if (!Platforms.TryGetValue(os, out var target))
            {
                Error($"Unknown package OS {os}.", At(fields["os"].Start));
                return;
            }
            platform = target;
        }

        var wait = false;
        if (fields.TryGetValue("setup-wait", out var flag) &&
            (flag is not YamlScalarNode { Value: { } valueText } || !IsPlain(flag) ||
                ScalarTypeOf(valueText) != ScalarType.Boolean || !bool.TryParse(valueText, out wait)))
        {
            Error("setup-wait must be true or false.", At(flag.Start));
            return;
        }
        var recipe = Library.LibraryRef.Parse(Optional("recipe"));
        if (fields.TryGetValue("recipe", out var pin) && recipe is null)
        {
            Error("Pin a recipe to an explicit version, such as tailscale@1.", At(pin.Start));
        }
        var check = Optional("setup-check");
        var launch = Optional("setup-launch");
        if (check is null && recipe is null && (wait || launch is not null))
        {
            Error("setup-launch and setup-wait require setup-check or a pinned recipe.", At(map.Start));
        }

        var note = Optional("note");
        Choice choice = stage is null && note is null && check is null && recipe is null
            ? new TextChoice(id) : new PackageChoice(id, stage, note, check, launch, wait, recipe);
        entries.Add(new($"{section}.{id}", ItemKind.Package, choice, At(map.Start), platform));
    }

    private ToolchainChoice? Toolchain(string id, YamlNode node, SourceLocation location)
    {
        var runtime = RuntimeCatalog.Find(id);
        if (runtime is null)
        {
            Error($"Unknown toolchain runtime `{id}`.", location);
            return null;
        }

        var path = $"toolchains.{id}";
        var errors = Diagnostics.Count;
        var fields = Fields(node, path, "via", "versions", "default");
        var via = Required(fields, node, "via");
        var list = Required(fields, node, "versions");
        if (via is null || list is null || Text(via, $"{path}.via") is not { } installer)
        {
            return null;
        }

        if (!Installers.TryGetValue(installer, out var method) || !runtime.Offers(method))
        {
            Error($"Unsupported installer `{installer}` for `{id}`.", At(via.Start));
            return null;
        }

        if (list is YamlSequenceNode { Children.Count: 0 })
        {
            Error($"`{path}.versions` must contain at least one version.", At(list.Start));
            return null;
        }

        var versions = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (version, at) in Strings(list, $"{path}.versions (quote numeric versions)"))
        {
            if (!seen.Add(version))
            {
                Error($"Duplicate version `{version}` in `{path}.versions`.", at);
            }
            else if (!Regex.IsMatch(version, @"^[A-Za-z0-9][A-Za-z0-9._-]*\z"))
            {
                Error($"Invalid version for {id}. Use letters, digits, dots, dashes and underscores.", at);
            }
            else if (id == "go" && method == ToolchainInstaller.Official && !Regex.IsMatch(version, @"^[0-9]+\.[0-9]+(\.[0-9]+)?\z"))
            {
                Error("Official Go needs a release line or exact version, such as \"1.27\" or \"1.27.1\".", at);
            }
            else
            {
                versions.Add(version);
            }
        }

        string? preferred = null;
        if (fields.TryGetValue("default", out var selection))
        {
            if (method == ToolchainInstaller.Official)
            {
                Error($"`{path}.default` is only available for fnm or mise.", At(selection.Start));
            }
            else if (Text(selection, $"{path}.default") is { } value)
            {
                preferred = value;
                if (!seen.Contains(value))
                {
                    Error($"`{path}.default` must match a version in this declaration.", At(selection.Start));
                }
            }
        }

        return Diagnostics.Count == errors ? new(runtime, method, versions, preferred) : null;
    }

    private void Settings(List<Request> entries, string platform, YamlNode node, SourceLocation location)
    {
        if (!Platforms.TryGetValue(platform, out var os))
        {
            Error($"Unknown settings OS `{platform}`. Use windows, macos or linux.", location);
            return;
        }

        foreach (var (id, value, at) in Pairs(node, $"settings.{platform}"))
        {
            var key = $"settings.{platform}.{id}";
            if (value is YamlMappingNode)
            {
                var fields = Fields(value, key, "check", "apply", "note");
                var check = Required(fields, value, "check");
                var apply = Required(fields, value, "apply");
                var note = fields.TryGetValue("note", out var n) ? Text(n, "note") : null;
                if (check is not null && apply is not null &&
                    Text(check, "check") is { } script && Text(apply, "apply") is { } action)
                {
                    entries.Add(new(key, ItemKind.Setting, new CustomSetting(script, action, note), at, os));
                }
            }
            else if (Text(value, key, allowChoice: true) is { } choice)
            {
                var type = IsPlain(value) ? ScalarTypeOf(choice) : ScalarType.String;
                var normalized = type switch
                {
                    ScalarType.Boolean => choice.ToLowerInvariant(),
                    ScalarType.Number => NormalizeNumber(choice),
                    _ => choice,
                };
                entries.Add(new(key, ItemKind.Setting, new SettingChoice(normalized, type), at, os));
            }
        }
    }

    private Dictionary<string, YamlNode> Fields(YamlNode node, string path, params string[] allowed)
    {
        var fields = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
        foreach (var (name, value, location) in Pairs(node, path))
        {
            if (!allowed.Contains(name, StringComparer.Ordinal))
            {
                Error($"Unknown key `{name}` in `{path}`.", location);
            }
            else
            {
                fields[name] = value;
            }
        }

        return fields;
    }

    private YamlNode? Required(Dictionary<string, YamlNode> fields, YamlNode node, string key)
    {
        if (fields.TryGetValue(key, out var value))
        {
            return value;
        }

        Error($"Missing required key `{key}`.", At(node.Start));
        return null;
    }

    private IEnumerable<(string Key, YamlNode Value, SourceLocation Location)> Pairs(YamlNode node, string path)
    {
        if (node is not YamlMappingNode map)
        {
            Error($"`{path}` must be a mapping.", At(node.Start));
            yield break;
        }

        foreach (var (key, value) in map.Children)
        {
            if (Text(key, $"key in {path}") is { } name)
            {
                yield return (name, value, At(key.Start));
            }
        }
    }

    private IEnumerable<(string Id, SourceLocation Location)> Strings(YamlNode node, string path)
    {
        if (node is not YamlSequenceNode list)
        {
            Error($"`{path}` must be a list of strings.", At(node.Start));
            yield break;
        }

        foreach (var item in list)
        {
            if (Text(item, path) is { } id)
            {
                yield return (id, At(item.Start));
            }
        }
    }

    // Keep precision for IDs and sizes that exceed the range of floating-point integers.
    private static string NormalizeNumber(string value)
    {
        var e = value.IndexOfAny(['e', 'E']);
        var mantissa = e < 0 ? value : value[..e];
        long exponent = 0;
        if (e >= 0)
        {
            if (!int.TryParse(value.AsSpan(e + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var power))
            {
                return value;
            }

            exponent = power;
        }

        var point = mantissa.IndexOf('.');
        if (point >= 0)
        {
            exponent -= mantissa.Length - point - 1;
            mantissa = mantissa.Remove(point, 1);
        }

        var digits = mantissa.TrimStart('+', '-').TrimStart('0');
        if (digits.Length == 0)
        {
            return "0";
        }

        var significant = digits.TrimEnd('0');
        exponent += digits.Length - significant.Length;
        var sign = value.StartsWith('-') ? "-" : "";
        if (exponent is >= 0 and <= 20)
        {
            return sign + significant + new string('0', (int)exponent);
        }

        if (exponent is < 0 and >= -20)
        {
            digits = significant.PadLeft(1 - (int)exponent, '0');
            return sign + digits.Insert(digits.Length + (int)exponent, ".");
        }

        return $"{sign}{significant}e{exponent.ToString(CultureInfo.InvariantCulture)}";
    }

    private static bool IsPlain(YamlNode node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain or ScalarStyle.Any } && node.Tag.IsEmpty;

    internal static ScalarType ScalarTypeOf(string value) => value switch
    {
        "~" or "null" or "Null" or "NULL" => ScalarType.Null,
        "true" or "True" or "TRUE" or "false" or "False" or "FALSE" => ScalarType.Boolean,
        _ when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => ScalarType.Number,
        _ => ScalarType.String,
    };

    private string? Text(YamlNode node, string path, bool allowChoice = false)
    {
        if (node is YamlScalarNode { Value: { } text } && !string.IsNullOrWhiteSpace(text))
        {
            var type = IsPlain(node) ? ScalarTypeOf(text) : ScalarType.String;
            if (type == ScalarType.String || allowChoice && type != ScalarType.Null)
            {
                return text;
            }
        }

        var expected = allowChoice ? "a scalar choice or custom check and apply" : "a non-empty string";
        Error($"Expected {expected} for `{path}`.", At(node.Start));
        return null;
    }

    public void Error(string message, SourceLocation location) =>
        Diagnostics.Add(new(DiagnosticSeverity.Error, message, location));

    private static SourceLocation At(Mark mark) => new((int)mark.Line, (int)mark.Column);
}
