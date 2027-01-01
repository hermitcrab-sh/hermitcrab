using HermitCrab.Engine.Toolchains;
using YamlDotNet.Core;
using YamlDotNet.Core.Tokens;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Spec;

/// <summary>Make one localized change against the original scanner marks. A block's end mark
/// can include the next key's indentation and comments, so stop at its last value instead.</summary>
internal sealed class ProfileEditorSource
{
    private readonly string _text;
    private readonly YamlNode _root;
    private readonly List<int> _dashes = [];
    private readonly Dictionary<int, int> _ends = [];
    private readonly List<Comment> _comments = [];
    private readonly List<int> _commas = [];
    private readonly string _newline;
    private readonly int _documentEnd;

    public ProfileEditorSource(string text)
    {
        _text = text;
        _documentEnd = text.Length;
        _newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var diagnostics = new List<SpecDiagnostic>();
        _root = ProfileParser.Document(text, diagnostics) ?? throw new InvalidOperationException(diagnostics.First().ToString());
        using var reader = new StringReader(text);
        var scanner = new Scanner(reader, skipComments: false);
        var open = new Stack<int>();
        while (scanner.MoveNext())
        {
            switch (scanner.Current)
            {
                case Anchor or AnchorAlias or Tag:
                case Key key when key.Start.Index != key.End.Index:
                    throw new InvalidOperationException("Expand anchors, tags or explicit YAML keys before editing.");
                case FlowMappingStart or FlowSequenceStart:
                    open.Push((int)scanner.Current.Start.Index);
                    break;
                case FlowMappingEnd or FlowSequenceEnd:
                    _ends[open.Pop()] = (int)scanner.Current.Start.Index + 1;
                    break;
                case FlowEntry comma:
                    _commas.Add((int)comma.Start.Index);
                    break;
                case BlockEntry dash:
                    _dashes.Add((int)dash.Start.Index);
                    break;
                case DocumentEnd marker:
                    _documentEnd = (int)marker.Start.Index;
                    break;
                case Comment comment:
                    _comments.Add(comment);
                    break;
            }
        }
    }

    public static string Quote(string text) => text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')
        ? "\"" + System.Text.Json.JsonEncodedText.Encode(text) + "\""
        : "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string KeyText(string text) =>
        Profiles.IsValidName(text) && ProfileParser.ScalarTypeOf(text) == ProfileComposer.ScalarType.String
            ? text : Quote(text);

    public static string Flow(YamlNode node) => node switch
    {
        YamlMappingNode map => "{" + string.Join(", ", map.Children.Select(p => $"{KeyText(Name(p.Key))}: {Flow(p.Value)}")) + "}",
        YamlSequenceNode list => "[" + string.Join(", ", list.Children.Select(Flow)) + "]",
        YamlScalarNode { Style: ScalarStyle.Plain } scalar
            when ProfileParser.ScalarTypeOf(Name(scalar)) != ProfileComposer.ScalarType.String => Name(scalar),
        _ => Quote(Name(node)),
    };

    public string AsFlow() => Flow(_root);

    public bool IsFlat => ProfileParser.IsFlatDocument(_root);
    public bool Bare => _root is YamlSequenceNode;
    public string Text => _text;

    public string GroupAs(string? group, string profile)
    {
        var start = Start(_root);
        var line = _text.LastIndexOf('\n', start) + 1;
        var prefix = _text[line..start].TrimStart('\uFEFF');
        var header = prefix.Trim() == "---" ? _newline : "";
        start -= prefix.Trim() == "---" ? 0 : prefix.Length;
        var wrapper = group is null ? $"profiles:{_newline}  {KeyText(profile)}:" :
            $"profiles:{_newline}  {KeyText(profile)}: {{includes: [{KeyText(group)}]}}{_newline}groups:{_newline}  {KeyText(group)}:";

        // Indent the original lines together, including block scalar content. Keep document
        // markers outside the mapping and preserve the final line break exactly.
        var body = _text[start.._documentEnd];
        var indented = "    " + body.Replace("\n", "\n    ", StringComparison.Ordinal);
        if (body.EndsWith('\n'))
        {
            indented = indented[..^4];
        }
        return _text[..start] + header + wrapper + _newline + indented + _text[_documentEnd..];
    }

    public string WithAppsKey()
    {
        // YAML permits an indentless block sequence. Leave every dash and comment in place.
        var start = Start(_root);
        var prefix = _text[(_text.LastIndexOf('\n', start) + 1)..start].TrimStart('\uFEFF');
        var header = prefix.Trim() == "---" ? _newline : "";
        return _text.Insert(start, header + "apps:" + (_ends.ContainsKey(start) ? " " : _newline + prefix));
    }

    private static string Name(YamlNode node) => node is YamlScalarNode { Value: { } value }
        ? value : throw new InvalidOperationException("Expected a scalar key or value.");

    private static int Start(YamlNode node) => (int)node.Start.Index;

    private int End(YamlNode node)
    {
        if (_ends.TryGetValue(Start(node), out var end))
        {
            return end;
        }

        return node switch
        {
            YamlMappingNode map => End(map.Children.Last().Value),
            YamlSequenceNode list => End(list.Children.Last()),
            _ => (int)node.End.Index,
        };
    }

    private YamlNode? Find(IEnumerable<string> path)
    {
        YamlNode node = _root;
        foreach (var key in path)
        {
            if (node is not YamlMappingNode map)
            {
                throw new InvalidOperationException($"Expected a mapping containing {key}.");
            }

            if (!map.Children.TryGetValue(key, out var child))
            {
                return null;
            }

            node = child;
        }

        return node;
    }

    private string Replace(int start, int end, string replacement)
    {
        // Keep comments even when their parent declaration is removed or changed to a scalar.
        var indent = new string(' ', start - (_text.LastIndexOf('\n', start) + 1));
        foreach (var comment in _comments.Where(c => c.Start.Index >= start && c.Start.Index < end))
        {
            replacement += " " + _text[(int)comment.Start.Index..(int)comment.End.Index] + _newline + indent;
        }

        if (end > start && _text[end - 1] == '\n')
        {
            replacement += _newline;
        }

        return _text[..start] + replacement + _text[end..];
    }

    public string Rename(string section, string from, string to)
    {
        var map = (YamlMappingNode)Find([section])!;
        var key = map.Children.Keys.FirstOrDefault(k => Name(k) == from)
            ?? throw new InvalidOperationException($"No {from} in {section}.");
        return Replace(Start(key), End(key), KeyText(to));
    }

    public string Put(string[] path, string? value)
    {
        var parent = path[..^1];
        if (Find(parent) is not YamlMappingNode map)
        {
            return value is null ? _text : Put(parent, "{" + KeyText(path[^1]) + ": " + value + "}");
        }

        return Put(map, path[^1], value);
    }

    private string Put(YamlMappingNode map, string key, string? value)
    {
        var keys = map.Children.Keys.ToList();
        var index = keys.FindIndex(k => Name(k) == key);
        if (index >= 0)
        {
            var old = map.Children[keys[index]];
            return value is null
                ? Remove(map, keys, index, End(old), "{}")
                : Replace(Start(old), End(old), value);
        }

        return value is null ? _text : Append(map, keys, $"{KeyText(key)}: {value}");
    }

    private static YamlNode ListId(YamlNode item) =>
        item is YamlMappingNode map && map.Children.TryGetValue("id", out var id) ? id : item;

    public string MovePackage(string[] from, string[] to, ProfileField before, ProfileField after)
    {
        // The destination can be a flow list even when the source used a block mapping.
        // Only render the moved entry. Removal keeps the source comments in place.
        var edited = new ProfileEditorSource(Package(from, before, after));
        var list = (YamlSequenceNode)edited.Find(from)!;
        var item = list.Children.Single(node => Name(ListId(node)) == after.Id);
        var removed = new ProfileEditorSource(ListItem(from, before.Id, null));
        return removed.ListItem(to, null, after.Id, Flow(item));
    }

    public string Package(string[] path, ProfileField? before, ProfileField? after,
        ProfileComposer.Choice? inherited = null)
    {
        if (after is null)
        {
            return ListItem(path, before!.Id, null);
        }

        if (before == after)
        {
            return _text;
        }

        var stage = after.Stage?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var note = string.IsNullOrEmpty(after.Note) ? null : Quote(after.Note);
        var id = before is null ? Quote(after.Id) : KeyText(after.Id);
        if (before is null || FindPackage(this) is not YamlMappingNode)
        {
            var setup = inherited as ProfileComposer.PackageChoice;
            var platform = inherited is null ? null : after.PackageOs;
            var options = (stage is null ? "" : ", stage: " + stage) + (note is null ? "" : ", note: " + note)
                + (after.Recipe is null ? "" : ", recipe: " + after.Recipe)
                + (platform is { } os ? ", os: " + RuntimeCatalog.OsName(os) : "")
                + (setup?.SetupCheck is { } check ? ", setup-check: " + Quote(check) : "")
                + (setup?.SetupLaunch is { } launch ? ", setup-launch: " + Quote(launch) : "")
                + (setup?.SetupWait == true ? ", setup-wait: true" : "");
            var item = options.Length == 0 ? id : "{id: " + id + options + "}";
            return ListItem(path, before?.Id, after.Id, item);
        }

        // Re-read marks after each patch. The OS and setup fields belong to the original mapping.
        var source = this;
        if (before.Recipe != after.Recipe)
        {
            source = new(source.Put((YamlMappingNode)FindPackage(source), "recipe", after.Recipe?.ToString()));
        }
        if (before.Stage != after.Stage)
        {
            source = new(source.Put((YamlMappingNode)FindPackage(source), "stage", stage));
        }
        if (before.Note != after.Note)
        {
            source = new(source.Put((YamlMappingNode)FindPackage(source), "note", note));
        }
        return before.Id == after.Id ? source._text : source.ListItem(path, before.Id, after.Id);

        YamlNode FindPackage(ProfileEditorSource draft) =>
            ((YamlSequenceNode)draft.Find(path)!).Children.Single(i => Name(ListId(i)) == before!.Id);
    }

    public string ListItem(string[] path, string? from, string? to, string? value = null)
    {
        if (Find(path) is not YamlSequenceNode list)
        {
            return from is null && to is not null ? Put(path, $"[{value ?? Quote(to)}]")
                : throw new InvalidOperationException("Missing list.");
        }

        var items = list.Children.ToList();
        if (to is not null && to != from && items.Any(i => Name(ListId(i)) == to) &&
            !(from is not null && path.LastOrDefault() == "includes"))
        {
            throw new InvalidOperationException($"Already present: {to}.");
        }

        if (from is null)
        {
            return Append(list, items, value ?? Quote(to!));
        }

        var index = items.FindIndex(i => Name(ListId(i)) == from);
        if (index < 0)
        {
            throw new InvalidOperationException($"Missing entry: {from}.");
        }

        var id = ListId(items[index]);
        return to is null ? Remove(list, items, index, End(items[index]), "[]")
            : Replace(Start(id), End(id), value ?? KeyText(to));
    }

    public int Count(string[] path, string item) =>
        Find(path) is YamlSequenceNode list ? list.Children.Count(node => Name(node) == item) : 0;

    private string Append(YamlNode owner, List<YamlNode> keys, string value)
    {
        if (_ends.TryGetValue(Start(owner), out var end))
        {
            var close = end - 1;
            var trailing = keys.Count > 0 && _commas.Any(i => i >= EndOfValue(owner, keys[^1]) && i < close);
            return _text.Insert(close, (keys.Count == 0 || trailing ? "" : ", ") + value);
        }

        var first = EntryStart(owner, keys[0]);
        var pad = new string(' ', first - (_text.LastIndexOf('\n', first) + 1));
        var entry = pad + (owner is YamlSequenceNode ? "- " : "") + value;
        var last = EndOfValue(owner, keys[^1]);
        var newline = _text.IndexOf('\n', last - 1);
        return newline < 0 ? _text + _newline + entry : _text.Insert(newline + 1, entry + _newline);
    }

    private int EndOfValue(YamlNode owner, YamlNode key) => End(owner is YamlMappingNode map ? map.Children[key] : key);

    private int EntryStart(YamlNode owner, YamlNode key)
    {
        var start = Start(key);
        if (owner is YamlSequenceNode && !_ends.ContainsKey(Start(owner)))
        {
            return _dashes.Last(dash => dash < start);
        }

        return start;
    }

    private string Remove(YamlNode owner, List<YamlNode> keys, int index, int end, string empty)
    {
        var start = EntryStart(owner, keys[index]);
        if (keys.Count == 1)
        {
            if (owner is YamlSequenceNode && !_ends.ContainsKey(Start(owner)))
            {
                // An indentless sequence can line up with the key above it. Its replacement cannot.
                return Replace(start, end, Bare ? "[]" : "  []");
            }

            return Replace(Start(owner), End(owner), empty);
        }

        if (_ends.TryGetValue(Start(owner), out var close))
        {
            var next = index + 1 == keys.Count ? close : Start(keys[index + 1]);
            var comma = _commas.FindIndex(i => i >= end && i < next);
            if (comma >= 0)
            {
                end = _commas[comma] + 1;
            }
            else
            {
                start = _commas.Last(i => i >= EndOfValue(owner, keys[index - 1]) && i < start);
            }
        }
        else
        {
            var after = _text.IndexOf('\n', end);
            if (after >= 0 && _text[end - 1] != '\n' && string.IsNullOrWhiteSpace(_text[end..after]))
            {
                var line = _text.LastIndexOf('\n', start) + 1;
                if (string.IsNullOrWhiteSpace(_text[line..start]) && !_comments.Any(c => c.Start.Index >= line && c.Start.Index < after))
                {
                    return _text.Remove(line, after + 1 - line);
                }
            }
        }

        return Replace(start, end, "");
    }
}
