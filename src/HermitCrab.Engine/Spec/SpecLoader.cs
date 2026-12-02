using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Spec;

public enum DiagnosticSeverity
{
    /// <summary>The spec can't be used until this is fixed.</summary>
    Error,

    /// <summary>The spec loads, but something in it probably isn't what was meant.</summary>
    Warning,
}

/// <summary>One problem found in a spec file, pinned to where it is.</summary>
public sealed record SpecDiagnostic(DiagnosticSeverity Severity, string Message, SourceLocation? Location)
{
    /// <inheritdoc/>
    public override string ToString() =>
        Location is { } at ? $"{at}: {Severity.ToString().ToLowerInvariant()}: {Message}"
        : $"{Severity.ToString().ToLowerInvariant()}: {Message}";
}

/// <summary>The outcome of loading a spec. <see cref="Spec"/> is null whenever any diagnostic is an error:
/// a half-understood spec would show items as missing that are really just misspelled.</summary>
/// <param name="Source">The path or name the YAML came from, for messages.</param>
/// <param name="Spec">The parsed spec, or null when there were errors.</param>
/// <param name="Diagnostics">Every error and warning, in file order within each item.</param>
public sealed record SpecLoadResult(string Source, MachineSpec? Spec, IReadOnlyList<SpecDiagnostic> Diagnostics)
{
    /// <summary>The spec parsed with no errors (warnings allowed).</summary>
    public bool Ok => Spec is not null;
}

/// <summary>
/// Reads <c>hermitcrab.yaml</c>. Walks YamlDotNet's node tree rather than deserializing into classes, so that
/// every problem carries a line and column, an unknown key (<c>ntoe:</c>) is reported instead of silently
/// dropped, and all problems are reported in one pass rather than the first one only.
/// </summary>
public static class SpecLoader
{
    /// <summary>The spec's file name, at the root of the chezmoi source repo.</summary>
    public const string FileName = "hermitcrab.yaml";

    /// <summary>Read and parse the spec at <paramref name="path"/> on <paramref name="transport"/>'s target.</summary>
    public static async Task<SpecLoadResult> LoadAsync(ITransport transport, string path, CancellationToken ct = default)
    {
        var yaml = await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        return yaml is null
            ? new SpecLoadResult(path, null, [new SpecDiagnostic(DiagnosticSeverity.Error, $"No spec file at {path}.", null)])
            : Parse(yaml, path);
    }

    /// <summary>Parse spec YAML. Never throws for bad input; everything wrong is a diagnostic.</summary>
    public static SpecLoadResult Parse(string yaml, string source = FileName)
    {
        var parser = new Parser();
        var spec = parser.Run(yaml);
        var diagnostics = parser.Diagnostics;
        return new SpecLoadResult(
            source,
            diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ? null : spec,
            diagnostics);
    }

    private sealed class Parser
    {
        // Keys every item may carry, then the ones that belong to a single kind. A key valid for another kind
        // gets its own message ("check only applies to setting items"), which is far more useful than
        // "unknown key" when someone retypes a setting into a wish and forgets to drop its check.
        private static readonly HashSet<string> CommonKeys = ["id", "kind", "os", "profiles", "note", "session"];

        private static readonly Dictionary<string, ItemKind> KindKeys = new()
        {
            ["check"] = ItemKind.Setting,
            ["apply"] = ItemKind.Setting,
            ["expected"] = ItemKind.Setting,
            ["backend"] = ItemKind.Package,
            ["path"] = ItemKind.Dotfile,
        };

        private static readonly Dictionary<string, ItemKind> Kinds = new()
        {
            ["package"] = ItemKind.Package,
            ["dotfile"] = ItemKind.Dotfile,
            ["setting"] = ItemKind.Setting,
            ["manual"] = ItemKind.Manual,
            ["wish"] = ItemKind.Wish,
        };

        private static readonly Dictionary<string, TargetOs> OsNames = new()
        {
            ["macos"] = TargetOs.MacOS,
            ["windows"] = TargetOs.Windows,
            ["linux"] = TargetOs.Linux,
        };

        private static readonly Dictionary<string, PackageBackend> Backends = new()
        {
            ["brew"] = PackageBackend.Brew,
            ["winget"] = PackageBackend.Winget,
            ["mise"] = PackageBackend.Mise,
        };

        private static readonly Dictionary<string, SessionRequirement> Sessions = new()
        {
            ["any"] = SessionRequirement.Any,
            ["local"] = SessionRequirement.Local,
        };

        private readonly Dictionary<string, SourceLocation> _ids = new(StringComparer.Ordinal);

        public List<SpecDiagnostic> Diagnostics { get; } = [];

        public MachineSpec Run(string yaml)
        {
            var stream = new YamlStream();
            try
            {
                stream.Load(new StringReader(yaml));
            }
            catch (YamlException ex)
            {
                // YamlDotNet wraps the useful part ("Duplicate key", "did not find expected key") with its own
                // position prefix; the location is reported separately, so keep only the innermost message.
                Error(Innermost(ex).Message, At(ex.Start));
                return new MachineSpec([]);
            }

            if (stream.Documents.Count == 0 || IsNull(stream.Documents[0].RootNode))
            {
                return new MachineSpec([]);
            }

            if (stream.Documents.Count > 1)
            {
                Error("A spec is one YAML document; remove the extra `---` documents.", At(stream.Documents[1].RootNode));
            }

            if (stream.Documents[0].RootNode is not YamlMappingNode root)
            {
                Error("The spec must be a mapping with an `items` list.", At(stream.Documents[0].RootNode));
                return new MachineSpec([]);
            }

            var items = new List<SpecItem>();
            foreach (var (keyNode, value) in root.Children)
            {
                var key = (keyNode as YamlScalarNode)?.Value;
                if (key != "items")
                {
                    Error($"Unknown top-level key `{key}`; the spec has only `items`.", At(keyNode));
                    continue;
                }

                if (IsNull(value))
                {
                    continue;
                }

                if (value is not YamlSequenceNode list)
                {
                    Error("`items` must be a list.", At(value));
                    continue;
                }

                foreach (var node in list)
                {
                    if (ParseItem(node) is { } item)
                    {
                        items.Add(item);
                    }
                }
            }

            return new MachineSpec(items);
        }

        private SpecItem? ParseItem(YamlNode node)
        {
            if (node is not YamlMappingNode map)
            {
                Error("Each item must be a mapping with at least `id` and `kind`.", At(node));
                return null;
            }

            var fields = new Dictionary<string, (YamlNode Key, YamlNode Value)>(StringComparer.Ordinal);
            foreach (var (keyNode, value) in map.Children)
            {
                if (keyNode is YamlScalarNode { Value: { } key })
                {
                    fields[key] = (keyNode, value);
                }
                else
                {
                    Error("Item keys must be plain names.", At(keyNode));
                }
            }

            var errorsBefore = ErrorCount;
            var id = RequiredScalar(fields, "id", map, null);
            var label = id is null ? "Item" : $"Item `{id}`";

            if (id is not null)
            {
                if (id.Any(char.IsWhiteSpace))
                {
                    Error($"{label}: `id` can't contain spaces.", At(fields["id"].Value));
                }
                else if (_ids.TryGetValue(id, out var first))
                {
                    Error($"{label}: duplicate id; it is already used on line {first.Line}.", At(fields["id"].Value));
                }
                else
                {
                    _ids[id] = At(map);
                }
            }

            ItemKind? kind = null;
            if (RequiredScalar(fields, "kind", map, label) is { } kindName)
            {
                kind = Lookup(Kinds, kindName, fields["kind"].Value, $"{label}: `kind`");
            }

            foreach (var (key, (keyNode, _)) in fields)
            {
                if (CommonKeys.Contains(key))
                {
                    continue;
                }

                if (!KindKeys.TryGetValue(key, out var owner))
                {
                    Error($"{label}: unknown key `{key}`.", At(keyNode));
                }
                else if (kind is { } k && k != owner)
                {
                    Error($"{label}: `{key}` only applies to {Name(owner)} items, not {Name(k)}.", At(keyNode));
                }
            }

            var os = ParseOs(fields, label);
            var profiles = ParseProfiles(fields, label);
            var note = OptionalScalar(fields, "note", label);
            var check = OptionalScalar(fields, "check", label);
            var apply = OptionalScalar(fields, "apply", label);
            var expected = OptionalScalar(fields, "expected", label);
            var path = OptionalScalar(fields, "path", label);

            PackageBackend? backend = null;
            if (OptionalScalar(fields, "backend", label) is { } backendName)
            {
                backend = Lookup(Backends, backendName, fields["backend"].Value, $"{label}: `backend`");
            }

            var session = SessionRequirement.Any;
            if (OptionalScalar(fields, "session", label) is { } sessionName)
            {
                session = Lookup(Sessions, sessionName, fields["session"].Value, $"{label}: `session`") ?? session;
            }

            switch (kind)
            {
                case ItemKind.Setting when check is null:
                    Error($"{label}: a setting needs a `check` command, or it can't be checked at all.", At(map));
                    break;
                case ItemKind.Setting when apply is null:
                    Warning($"{label}: no `apply` script, so HermitCrab can check this setting but not fix it.", At(map));
                    break;
                case ItemKind.Package when backend is null && !fields.ContainsKey("backend"):
                    Error($"{label}: a package needs a `backend` (brew, winget or mise) saying which file lists it.", At(map));
                    break;
                case ItemKind.Dotfile when path is null:
                    Error($"{label}: a dotfile needs the `path` chezmoi manages, such as ~/.zshrc.", At(map));
                    break;
            }

            if (ErrorCount > errorsBefore || id is null || kind is null)
            {
                return null;
            }

            return new SpecItem(id, kind.Value)
            {
                Os = os,
                Profiles = profiles,
                Note = note,
                Check = check,
                Apply = apply,
                Expected = expected,
                Backend = backend,
                Path = path,
                Session = session,
                Location = At(map),
            };
        }

        private List<TargetOs> ParseOs(Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string label)
        {
            var result = new List<TargetOs>();
            if (!fields.TryGetValue("os", out var field) || IsNull(field.Value))
            {
                return result;
            }

            // A single OS may be written bare (`os: macos`) as well as in a list.
            IEnumerable<YamlNode> entries = field.Value switch
            {
                YamlSequenceNode list => list,
                YamlScalarNode scalar => [scalar],
                _ => [],
            };

            if (field.Value is YamlMappingNode)
            {
                Error($"{label}: `os` must be a list such as [macos, windows].", At(field.Value));
            }

            foreach (var entry in entries)
            {
                if (entry is not YamlScalarNode { Value: { } name })
                {
                    Error($"{label}: each `os` entry must be a name.", At(entry));
                }
                else if (Lookup(OsNames, name, entry, $"{label}: `os`") is { } os && !result.Contains(os))
                {
                    result.Add(os);
                }
            }

            return result;
        }

        // Like `os`: a list, or one name written bare. The names are the repo's own, so any valid one goes.
        private List<string> ParseProfiles(Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string label)
        {
            var result = new List<string>();
            if (!fields.TryGetValue("profiles", out var field) || IsNull(field.Value))
            {
                return result;
            }

            IEnumerable<YamlNode> entries = field.Value switch
            {
                YamlSequenceNode list => list,
                YamlScalarNode scalar => [scalar],
                _ => [],
            };

            if (field.Value is YamlMappingNode)
            {
                Error($"{label}: `profiles` must be a list such as [standard, minimal-dev].", At(field.Value));
            }

            foreach (var entry in entries)
            {
                if (entry is not YamlScalarNode { Value: { Length: > 0 } name })
                {
                    Error($"{label}: each `profiles` entry must be a name.", At(entry));
                }
                else if (!Profiles.IsValidName(name))
                {
                    Error($"{label}: `{name}` can't be a profile: use letters, digits, dots, dashes and underscores.", At(entry));
                }
                else if (!result.Contains(name))
                {
                    result.Add(name);
                }
            }

            return result;
        }

        private string? RequiredScalar(
            Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string key, YamlNode item, string? label)
        {
            if (!fields.ContainsKey(key) || IsNull(fields[key].Value))
            {
                Error(label is null ? $"Item has no `{key}`." : $"{label}: no `{key}`.", At(item));
                return null;
            }

            return OptionalScalar(fields, key, label ?? "Item");
        }

        private string? OptionalScalar(Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string key, string label)
        {
            if (!fields.TryGetValue(key, out var field) || IsNull(field.Value))
            {
                return null;
            }

            if (field.Value is YamlScalarNode { Value: { } value })
            {
                return value;
            }

            Error($"{label}: `{key}` must be a single value, not a list or mapping.", At(field.Value));
            return null;
        }

        private T? Lookup<T>(Dictionary<string, T> table, string name, YamlNode node, string what) where T : struct
        {
            if (table.TryGetValue(name, out var value))
            {
                return value;
            }

            Error($"{what} is `{name}`; expected one of: {string.Join(", ", table.Keys)}.", At(node));
            return null;
        }

        private int ErrorCount => Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);

        private void Error(string message, SourceLocation at) =>
            Diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Error, message, at));

        private void Warning(string message, SourceLocation at) =>
            Diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Warning, message, at));

        private static string Name(ItemKind kind) => kind.ToString().ToLowerInvariant();

        // YAML's null: an empty value, `~` or `null`, written plain (a quoted "null" is the string).
        private static bool IsNull(YamlNode node) =>
            node is YamlScalarNode { Style: ScalarStyle.Plain or ScalarStyle.Any, Value: null or "" or "~" or "null" or "Null" or "NULL" };

        private static SourceLocation At(YamlNode node) => At(node.Start);

        private static SourceLocation At(Mark mark) => new((int)mark.Line, (int)mark.Column);

        private static Exception Innermost(Exception ex)
        {
            while (ex.InnerException is not null)
            {
                ex = ex.InnerException;
            }

            return ex;
        }
    }
}
