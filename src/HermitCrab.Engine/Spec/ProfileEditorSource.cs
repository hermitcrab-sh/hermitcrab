using YamlDotNet.Core;
using YamlDotNet.Core.Tokens;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Spec;

/// <summary>Make one localized change against the original scanner marks. A block's end mark
/// can include the next key's indentation and comments, so stop at its last value instead.</summary>
internal sealed class ProfileEditorSource
{
    private readonly string _text;
    private readonly YamlMappingNode _root;
    private readonly Dictionary<int, int> _ends = [];
    private readonly List<Comment> _comments = [];
    private readonly List<int> _commas = [];
    private readonly string _newline;

    public ProfileEditorSource(string text)
    {
        _text = text;
        _newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var diagnostics = new List<SpecDiagnostic>();
        _root = ProfileParser.Root(text, diagnostics) ?? throw new InvalidOperationException(diagnostics.First().ToString());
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

        var keys = map.Children.Keys.ToList();
        var index = keys.FindIndex(k => Name(k) == path[^1]);
        if (index >= 0)
        {
            var old = map.Children[keys[index]];
            return value is null
                ? Remove(map, keys, index, End(old), "{}")
                : Replace(Start(old), End(old), value);
        }

        return value is null ? _text : Append(map, keys, $"{KeyText(path[^1])}: {value}");
    }

    private static YamlNode ListId(YamlNode item) =>
        item is YamlMappingNode map && map.Children.TryGetValue("id", out var id) ? id : item;

    public string ListItem(string[] path, string? from, string? to)
    {
        if (Find(path) is not YamlSequenceNode list)
        {
            return from is null && to is not null ? Put(path, $"[{Quote(to)}]")
                : throw new InvalidOperationException("Missing list.");
        }

        var items = list.Children.ToList();
        if (to is not null && to != from && items.Any(i => Name(ListId(i)) == to) &&
            !(from is not null && path[^1] == "includes"))
        {
            throw new InvalidOperationException($"Already present: {to}.");
        }

        if (from is null)
        {
            return Append(list, items, Quote(to!));
        }

        var index = items.FindIndex(i => Name(ListId(i)) == from);
        if (index < 0)
        {
            throw new InvalidOperationException($"Missing entry: {from}.");
        }

        var id = ListId(items[index]);
        return to is null ? Remove(list, items, index, End(items[index]), "[]")
            : Replace(Start(id), End(id), KeyText(to));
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
            var dash = _text.LastIndexOf('-', start - 1);
            if (dash < 0 || !string.IsNullOrWhiteSpace(_text[(dash + 1)..start]))
            {
                throw new InvalidOperationException("Move the list value beside its dash before editing.");
            }

            return dash;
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
                return Replace(start, end, "  []");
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
