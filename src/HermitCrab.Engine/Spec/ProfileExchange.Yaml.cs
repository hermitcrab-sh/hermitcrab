using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.Core.Tokens;
using YamlDotNet.RepresentationModel;
using MappingStyle = YamlDotNet.Core.Events.MappingStyle;

namespace HermitCrab.Engine.Spec;

public static partial class ProfileExchange
{
    private static string Quote(string value) => JsonValue.Create(value)!.ToJsonString();

    private static JsonNode AsJson(YamlNode node)
    {
        if (node is YamlMappingNode map)
        {
            var result = new JsonObject();
            foreach (var (key, value) in map.Children)
            {
                result.Add(((YamlScalarNode)key).Value!, AsJson(value));
            }

            return result;
        }

        if (node is YamlSequenceNode list)
        {
            return new JsonArray([.. list.Children.Select(AsJson)]);
        }

        var scalar = (YamlScalarNode)node;
        var text = scalar.Value!;
        if (scalar.Style == ScalarStyle.Plain)
        {
            switch (ProfileParser.ScalarTypeOf(text))
            {
                case ProfileComposer.ScalarType.Boolean:
                    return JsonValue.Create(bool.Parse(text));
                case ProfileComposer.ScalarType.Number:
                    return JsonNode.Parse(text)!;
            }
        }

        return JsonValue.Create(text)!;
    }

    private sealed class Composition
    {
        public ProfileParser Spec { get; } = new();
        private readonly string _yaml;
        private readonly YamlMappingNode _root;
        private readonly YamlMappingNode _groups;
        private readonly List<Comment> _comments = [];
        private readonly Dictionary<long, int> _ends = [];

        public Composition(string yaml)
        {
            _yaml = yaml;
            using var reader = new StringReader(yaml);
            var scanner = new Scanner(reader, skipComments: false);
            var collections = new Stack<long>();
            var lastValue = 0;
            try
            {
                while (scanner.MoveNext())
                {
                    var current = scanner.Current!;
                    if (collections.Count > 24 || current is AnchorAlias or Anchor or Tag or TagDirective)
                    {
                        throw new InvalidDataException("Group sharing requires simple YAML without tags, anchors or aliases.");
                    }

                    // The representation tree can mark a collection with only its opening
                    // token. Track the last actual value, including any closing flow bracket.
                    switch (current)
                    {
                        case Comment comment:
                            _comments.Add(comment);
                            break;
                        case Scalar:
                            lastValue = (int)current.End.Index;
                            break;
                        case BlockMappingStart or BlockSequenceStart or FlowMappingStart or FlowSequenceStart:
                            collections.Push(current.Start.Index);
                            break;
                        case BlockEnd or FlowMappingEnd or FlowSequenceEnd:
                            if (current is not BlockEnd)
                            {
                                lastValue = (int)current.Start.Index + 1;
                            }

                            _ends[collections.Pop()] = lastValue;
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is YamlException or InvalidOperationException)
            {
                throw new InvalidDataException($"Invalid profile YAML: {ex.Message}", ex);
            }

            Spec.Parse(yaml);
            if (Spec.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
            {
                throw new InvalidDataException($"Invalid profile YAML at {error.Location}: {error.Message}");
            }

            if (ProfileParser.Root(yaml, []) is not { } root ||
                !root.Children.TryGetValue("groups", out var groups) || groups is not YamlMappingNode mapping)
            {
                throw new InvalidDataException("Group sharing requires named groups. Choose a source with groups and profiles.");
            }

            _root = root;
            _groups = mapping;
        }

        public JsonObject Group(string name)
        {
            if (!Spec.Groups.ContainsKey(name))
            {
                throw new InvalidDataException($"Unknown group '{name}'.");
            }

            return AsJson(_groups[name]).AsObject();
        }

        public string Put(string name, JsonObject group)
        {
            string edited;
            var body = group.ToJsonString();
            if (Spec.Groups.ContainsKey(name))
            {
                if (JsonNode.DeepEquals(Group(name), group))
                {
                    return _yaml;
                }

                // Block mappings end at the next key, often past a sibling's leading comments.
                // Replace through the last value only and retain comments inside the old body.
                var old = _groups[name];
                var start = (int)old.Start.Index;
                if (!_ends.TryGetValue(old.Start.Index, out var end) || end <= start || end > _yaml.Length)
                {
                    throw new InvalidDataException($"Cannot safely identify the YAML span of group '{name}'.");
                }
                var newline = _yaml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                var comments = _comments.Where(c => c.Start.Index >= start && c.Start.Index < end)
                    .Select(c => "# " + c.Value.TrimStart());
                body = string.Join(newline + new string(' ', (int)old.Start.Column - 1), comments.Append(body));

                if (_yaml[..end].EndsWith('\n'))
                {
                    body += newline;
                }

                edited = _yaml[..start] + body + _yaml[end..];
            }
            else
            {
                var entry = Quote(name) + ": " + body;
                var start = (int)_groups.Start.Index;
                if (_groups.Style == MappingStyle.Flow)
                {
                    edited = _yaml.Insert(start + 1, entry + (_groups.Children.Count == 0 ? "" : ", "));
                }
                else
                {
                    var newline = _yaml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                    edited = _yaml.Insert(start, entry + newline + new string(' ', (int)_groups.Start.Column - 1));
                }
            }

            var expected = AsJson(_root);
            expected["groups"]![name] = group.DeepClone();
            var result = new Composition(edited);
            if (!JsonNode.DeepEquals(expected, AsJson(result._root)))
            {
                throw new InvalidDataException("Could not edit this YAML without changing other declarations.");
            }

            return edited;
        }
    }
}
