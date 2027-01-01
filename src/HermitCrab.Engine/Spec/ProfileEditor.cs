using HermitCrab.Engine.Toolchains;
using static HermitCrab.Engine.Spec.ProfileComposer;
using static HermitCrab.Engine.Spec.ProfileEditorSource;

namespace HermitCrab.Engine.Spec;

public sealed record ProfileField(string Section, string Id, string Value = "", string? Platform = null,
    string? Via = null, string? Default = null, string? Check = null, string? Apply = null, string? Note = null)
{
    public Library.LibraryRef? Recipe { get; init; }
    internal PackageChoice? PinnedPackage { get; init; }
    internal Transport.TargetOs? PackageOs { get; init; }
    public int? Stage { get; init; }
    public string Key => Platform is null ? $"{Section}.{Id}" : $"{Section}.{Platform}.{Id}";
    public bool IsList => Section is "apps" or "cli" or "fonts" or "dotfiles";
    public string[] Versions => Value.Split(',', StringSplitOptions.TrimEntries);

    internal string YamlValue()
    {
        if (Section == "toolchains")
        {
            var preferred = string.IsNullOrEmpty(Default) ? "" : $", default: {Quote(Default)}";
            return $"{{via: {Quote(Via ?? "")}, versions: [{string.Join(", ", Versions.Select(Quote))}]{preferred}}}";
        }

        if (Section == "settings")
        {
            if (Check is not null || Apply is not null)
            {
                var note = string.IsNullOrEmpty(Note) ? "" : $", note: {Quote(Note)}";
                return $"{{check: {Quote(Check ?? "")}, apply: {Quote(Apply ?? "")}{note}}}";
            }

            if (ProfileParser.ScalarTypeOf(Value) is ScalarType.Boolean or ScalarType.Number)
            {
                return Value;
            }

            if (Value.Length >= 2 && Value[0] == '"' && Value[^1] == '"')
            {
                return Quote(Value[1..^1]);
            }
        }

        return Quote(Value);
    }
}

/// <summary>One immutable draft. Structural errors refuse the edit. Cross-group conflicts
/// remain editable until review so a profile can resolve them with an override.</summary>
public sealed partial class ProfileEditor
{
    public const string Blank = "groups: {}\nprofiles:\n  personal: {includes: []}\n";
    public const string Sample = """
        # yaml-language-server: $schema=./hermitcrab.schema.json
        groups:
          base:
            apps: [vscode]
            cli: [git]
          development:
            toolchains:
              node: { via: fnm, versions: ["22", "24"], default: "24" }
          work:
            manual:
              vpn-login: Sign in to the company VPN
        profiles:
          personal: { includes: [base, development] }
          office: { includes: [base, development, work] }

        """;

    private readonly ProfileParser _parsed = new();
    private readonly ProfileEditorSource _source;

    public ProfileEditor(string yaml)
    {
        _source = new(yaml);
        _parsed.Parse(yaml);
        if (_parsed.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            throw new InvalidOperationException(error.ToString());
        }

        Yaml = yaml;
    }

    public string Yaml { get; }

    public ProfileEditor GroupAs(string? group, string profile)
    {
        if (!_source.IsFlat)
        {
            throw new InvalidOperationException("Choose a flat source to create its first named profile.");
        }

        if (group is not null)
        {
            CheckName(group, false, FlatGroup);
        }
        CheckName(profile, true, FlatProfile);
        var source = _source.Bare ? new ProfileEditorSource(_source.WithAppsKey()) : _source;
        var grouped = new ProfileEditor(source.GroupAs(group, profile));
        var entries = group is null ? grouped.DirectFields(profile) : grouped.Fields(group);
        if (!Fields(FlatGroup).SequenceEqual(entries))
        {
            throw new InvalidOperationException("Grouping would change the original entries. Check the YAML indentation.");
        }
        return grouped;
    }

    private void RequireGroups()
    {
        if (_source.IsFlat)
        {
            throw new InvalidOperationException("Create a named profile before editing groups or overrides.");
        }
    }

    public static string AddGroup(string yaml, string name, string groupYaml = "{}")
    {
        var draft = new ProfileEditor(yaml);
        draft.RequireGroups();
        draft.CheckName(name, false);
        var group = new ProfileEditorSource(groupYaml).AsFlow();
        var result = new ProfileEditor(draft._source.Put(["groups", name], group));
        foreach (var field in result.Fields(name))
        {
            CheckPath(field);
        }

        return result.Yaml;
    }

    private void CheckName(string name, bool profile, string? from = null)
    {
        IEnumerable<string> names = profile ? _parsed.Profiles.Keys : _parsed.Groups.Keys;
        if (!Profiles.IsValidName(name) || name.Any(char.IsControl) || name.EndsWith('.') || Reserved(name) ||
            names.Any(n => n != from && string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Choose a unique name starting with a letter or digit. Use letters, digits, dots, dashes and underscores.");
        }
    }

    public ProfileEditor Create(string name, bool profile)
    {
        RequireGroups();
        CheckName(name, profile);
        return profile ? new(_source.Put(["profiles", name], _parsed.Groups.Count == 0 ? "{}" : "{includes: []}"))
            : new(_source.Put(["groups", name], "{}"));
    }

    public ProfileEditor Rename(string from, string? to, bool profile)
    {
        RequireGroups();
        if (to is not null)
        {
            CheckName(to, profile, from);
        }

        var section = profile ? "profiles" : "groups";
        var yaml = to is null ? _source.Put([section, from], null) : _source.Rename(section, from, to);
        if (!profile)
        {
            foreach (var (name, definition) in _parsed.Profiles)
            {
                foreach (var _ in definition.Includes.Where(g => g == from))
                {
                    yaml = new ProfileEditorSource(yaml).ListItem(["profiles", name, "includes"], from, to);
                }
            }
        }

        return new(yaml);
    }

    public ProfileEditor Toggle(string profile, string group) =>
        ToggleList(profile, "includes", group, _parsed.Profiles[profile].Includes.Count(g => g == group));

    public IReadOnlyList<string> Exclusions(string profile) => [.. _parsed.Profiles[profile].Excludes];

    public ProfileEditor Exclude(string profile, string key)
    {
        var definition = _parsed.Profiles[profile];
        var excluded = definition.Excludes.Contains(key);
        if (!excluded && !definition.Includes.SelectMany(g => _parsed.Groups[g]).Any(i => i.Key == key))
        {
            throw new InvalidOperationException("Choose an item from an included group.");
        }

        return ToggleList(profile, "excludes", key, _source.Count(["profiles", profile, "excludes"], key));
    }

    private ProfileEditor ToggleList(string profile, string list, string item, int count)
    {
        RequireGroups();
        string[] path = ["profiles", profile, list];
        if (count == 0)
        {
            return new(_source.ListItem(path, null, item));
        }

        var yaml = Yaml;
        for (var i = 0; i < count; i++)
        {
            yaml = new ProfileEditorSource(yaml).ListItem(path, item, null);
        }

        return new(yaml);
    }

    public IReadOnlyList<ProfileField> Fields(string owner, bool overrides = false)
    {
        var items = overrides ? _parsed.Profiles.GetValueOrDefault(owner)?.ExplicitOverrides : _parsed.Groups.GetValueOrDefault(owner);
        if (items is null)
        {
            throw new InvalidOperationException($"Unknown {(overrides ? "profile" : "group")} {owner}.");
        }
        return ToFields(items);
    }

    public IReadOnlyList<ProfileField> DirectFields(string profile) =>
        ToFields(_parsed.Profiles.GetValueOrDefault(profile)?.Direct ??
            throw new InvalidOperationException($"Unknown profile {profile}."));

    private IEnumerable<ProfileField> AllFields() =>
        _parsed.Groups.Keys.SelectMany(name => Fields(name))
            .Concat(_parsed.Profiles.Keys.SelectMany(name => Fields(name, true).Concat(DirectFields(name))));

    private static IReadOnlyList<ProfileField> ToFields(List<Request> items) =>
        [.. items.Select(item =>
        {
            var parts = item.Key.Split('.', item.Kind == ItemKind.Setting ? 3 : 2);
            var field = new ProfileField(parts[0], parts[^1], item.Choice.Display, parts.Length == 3 ? parts[1] : null)
            {
                PackageOs = item.Kind == ItemKind.Package ? item.Os : null,
            };
            return item.Choice switch
            {
                PackageChoice package => field with
                {
                    Note = package.Note, Stage = package.Stage, Recipe = package.Recipe,
                    PinnedPackage = package.Recipe is null ? null : package,
                },
                ToolchainChoice tool => field with { Via = RuntimeCatalog.ViaName(tool.Via),
                    Value = string.Join(", ", tool.Versions), Default = tool.Default },
                CustomSetting setting => field with { Check = setting.Check, Apply = setting.Apply, Note = setting.Note },
                _ => field,
            };
        })];

    public ProfileEditor ChangeDirect(string profile, ProfileField? before, ProfileField? after) =>
        ChangeField(profile, false, before, after, direct: true);

    public ProfileEditor Change(string owner, bool overrides, ProfileField? before, ProfileField? after) =>
        ChangeField(owner, overrides, before, after, direct: false);

    private PackageChoice? InheritedPackage(string profile, ProfileField field)
    {
        var definition = _parsed.Profiles[profile];
        if (field.PinnedPackage is not { } package || package.Id != field.Id || package.Recipe != field.Recipe ||
            definition.Excludes.Contains(field.Key))
        {
            return null;
        }

        return definition.Includes.SelectMany(group => _parsed.Groups[group])
            .Any(item => item.Key == field.Key && item.Os == field.PackageOs && item.Choice == package)
            ? package : null;
    }

    private ProfileEditor ChangeField(string owner, bool overrides, ProfileField? before, ProfileField? after, bool direct)
    {
        if (overrides || direct)
        {
            RequireGroups();
        }
        var current = direct ? DirectFields(owner) : Fields(owner, overrides);
        if (before is not null && !current.Contains(before))
        {
            throw new InvalidOperationException("The entry has changed. Select it again.");
        }
        if (before is not null && current.Count(f => f.Key == before.Key) > 1)
        {
            throw new InvalidOperationException($"Multiple declarations of {before.Key}. Choose a unique entry before editing.");
        }

        var inherited = overrides && before is null && after?.Recipe is not null ? InheritedPackage(owner, after) : null;
        if (after is not null)
        {
            if (!ProfileParser.SectionNames.Contains(after.Section) || (after.Section == "settings") != (after.Platform is not null))
            {
                throw new InvalidOperationException("Choose a supported section and a platform for settings only.");
            }
            if (after.Recipe is { } pin && (before is null ? overrides && inherited is null : after.Id != before.Id) &&
                (Library.RecipeCatalog.Find(pin) is not { } recipe || !Library.RecipeMatch.FitsPackage(after, recipe)))
            {
                throw new InvalidOperationException($"Cannot use {pin} for {after.Id}. Remove the recipe before changing the package.");
            }
            CheckPath(after);
            if (after.Key != before?.Key && current.Any(f => f.Key == after.Key))
            {
                throw new InvalidOperationException($"{after.Key} already exists. Edit it instead.");
            }
        }

        string[] root = _source.IsFlat ? [] : direct ? ["profiles", owner] :
            overrides ? ["profiles", owner, "overrides"] : ["groups", owner];
        if (_source.Bare && after is { Section: not "apps" })
        {
            return new ProfileEditor(_source.WithAppsKey()).Change(owner, overrides, before, after);
        }
        if (before is not null && after is not null && (before.Section != after.Section || before.Platform != after.Platform))
        {
            if (before.Section is "apps" or "cli")
            {
                if (after.Section is not ("apps" or "cli"))
                {
                    throw new InvalidOperationException("A package can be moved only between apps and cli.");
                }
                return new(_source.MovePackage([.. root, before.Section], [.. root, after.Section], before, after));
            }
            return ChangeField(owner, overrides, before, null, direct).ChangeField(owner, overrides, null, after, direct);
        }

        var field = before ?? after ?? throw new InvalidOperationException("Select an entry.");
        string[] path = _source.Bare ? [] :
            field.Platform is null ? [.. root, field.Section] : [.. root, field.Section, field.Platform];
        if (field.Section is "apps" or "cli")
        {
            return new(_source.Package(path, before, after, inherited));
        }

        if (field.IsList)
        {
            return new(_source.ListItem(path, before?.Id, after?.Id));
        }

        var source = _source;
        if (before is { Section: "settings", Check: not null } && after is { Check: not null } && before.Id == after.Id)
        {
            string[] custom = [.. path, before.Id];
            if (before.Check != after.Check)
            {
                source = new(source.Put([.. custom, "check"], Quote(after.Check)));
            }
            if (before.Apply != after.Apply)
            {
                source = new(source.Put([.. custom, "apply"], Quote(after.Apply ?? "")));
            }
            return new(before.Note == after.Note ? source.Text :
                source.Put([.. custom, "note"], string.IsNullOrEmpty(after.Note) ? null : Quote(after.Note)));
        }

        if (before is not null && after is not null && before.Id == after.Id && before.Section == "toolchains")
        {
            string[] tool = [.. path, before.Id];
            if (before.Via != after.Via)
            {
                source = new(source.Put([.. tool, "via"], Quote(after.Via ?? "")));
            }
            if (!before.Versions.SequenceEqual(after.Versions))
            {
                source = new(source.Put([.. tool, "versions"], $"[{string.Join(", ", after.Versions.Select(Quote))}]"));
            }
            return new(before.Default == after.Default ? source.Text :
                source.Put([.. tool, "default"], string.IsNullOrEmpty(after.Default) ? null : Quote(after.Default)));
        }

        if (before is not null && before.Id != after?.Id)
        {
            var removed = source.Put([.. path, before.Id], null);
            if (after is null)
            {
                return new(removed);
            }

            source = new(removed);
        }

        return new(source.Put([.. path, after!.Id], after.YamlValue()));
    }

    private static bool Reserved(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "AUX" or "CON" or "NUL" or "PRN" ||
            stem.Length == 4 && stem[3] is >= '1' and <= '9' && stem[..3] is "COM" or "LPT";
    }

    private static void CheckPath(ProfileField field)
    {
        static bool Safe(string value) => !value.Any(char.IsControl) && value.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) < 0 &&
            value.Split('/').All(part => part is not ("" or "." or ".." or "~") && !part.EndsWith('.') && !part.EndsWith(' ') &&
                !Reserved(part) && !part.Equals(".git", StringComparison.OrdinalIgnoreCase));

        if (field.Id.Any(char.IsControl) || field.Section is "dotfiles" or "fonts" && !Safe(field.Id))
        {
            throw new InvalidOperationException($"Unsafe path or ID: {field.Id}.");
        }

        foreach (var script in new[] { field.Check, field.Apply }.OfType<string>())
        {
            if (!script.StartsWith(".hermitcrab/settings/", StringComparison.Ordinal) || !Safe(script))
            {
                throw new InvalidOperationException("Select a relative script under .hermitcrab/settings/ without traversal.");
            }
        }

        if (field.Section == "folders" && field.Value.Split('/', '\\').Any(s => s is "." or ".." || Reserved(s)))
        {
            throw new InvalidOperationException("Use an absolute folder path without traversal.");
        }
    }
}
