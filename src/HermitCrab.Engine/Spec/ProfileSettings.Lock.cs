using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Spec.ProfileComposer;

namespace HermitCrab.Engine.Spec;

internal sealed record SettingsLock(int Version, List<SettingsPin> Pins);
internal sealed record SettingsPin(string Os, string Key, JsonElement Value, Tweak Definition, string Session, string Approval);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    IgnoreReadOnlyProperties = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(SettingsLock))]
[JsonSerializable(typeof(string))]
internal sealed partial class SettingsLockJson : JsonSerializerContext;

public static partial class ProfileSettings
{
    public const string FileName = "hermitcrab.lock.json";
    private const string Ignore = ".chezmoiignore";
    private static readonly SettingsLockJson Json = new(new JsonSerializerOptions(SettingsLockJson.Default.Options)
    {
        AllowDuplicateProperties = false,
        NewLine = "\n",
    });

    private readonly record struct ChoiceKey(string Os, string Key, string JsonValue)
    {
        public override string ToString() => $"settings.{Os}.{Key} = {JsonValue}";
    }

    private static string Quote(string value) => JsonSerializer.Serialize(value, Json.String);

    private static ChoiceKey Key(string key, TargetOs os, SettingChoice value) =>
        new(OsName(os), Id(key, os), value.Type == ScalarType.String ? Quote(value.Value) : value.Value);

    private static string OsName(TargetOs os) => os.ToString().ToLowerInvariant();

    private static string Id(string key, TargetOs os)
    {
        var prefix = $"settings.{OsName(os)}.";
        if (!key.StartsWith(prefix, StringComparison.Ordinal) || !SafeName(key[prefix.Length..]))
        {
            throw new InvalidDataException($"Unsafe or mismatched setting ID '{key}'.");
        }

        return key[prefix.Length..];
    }

    private static bool SafeName(string name) =>
        name.Length is > 0 and <= 120 && char.IsAsciiLetterOrDigit(name[0]) && !name.EndsWith('.')
        && !name.Contains("..", StringComparison.Ordinal)
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string Session(Tweak t) =>
        t.Os == "macos" || !t.HasScript ? "local" : "any";

    private static string Approval(Tweak t) =>
        t.MachineSlot is not null ? "administrator" : t.ByHand is not null ? "manual" : "none";

    public static async Task<IReadOnlyList<string>> MissingPinsAsync(ITransport transport, string root,
        ProfilePreview preview, TargetOs os, CancellationToken ct)
    {
        var choices = preview.Items.Where(e => e.Choice is SettingChoice).ToList();
        if (choices.Count == 0)
        {
            return [];
        }
        var pins = Read(await ReadAsync(transport, root, FileName, ct).ConfigureAwait(false));
        return [.. choices.Where(e => !pins.ContainsKey(Key(e.Key, os, (SettingChoice)e.Choice!))).Select(e => e.Key)];
    }

    /// <summary>Resolve picker metadata without creating, accepting or changing a pin.</summary>
    public static Tweak? FindTweak(ProfileEntry entry, TargetOs os, LibraryFile? library = null)
    {
        var prefix = $"settings.{OsName(os)}.";
        if (entry.Choice is not SettingChoice scalar || !entry.Key.StartsWith(prefix, StringComparison.Ordinal)
            || !SafeName(entry.Key[prefix.Length..]))
        {
            return null;
        }

        var key = Key(entry.Key, os, scalar);
        var matches = TweakCatalog.LibraryFor(os, library ?? LibraryLoader.Current).Where(t => Matches(key, t)).Take(2).ToArray();
        return matches is [var tweak] ? tweak : null;
    }

    public static ProfileField Field(Tweak tweak) => tweak.Id switch
    {
        "windows-file-extensions-shown" => new("settings", "show-file-extensions", "true", "windows"),
        "windows-file-extensions-hidden" => new("settings", "show-file-extensions", "false", "windows"),
        "windows-advertising-id-off" => new("settings", "advertising-id", "false", "windows"),
        "finder-appleshowallfiles" => new("settings", "show-hidden-files", "true", "macos"),
        _ => new("settings", tweak.Id, "true", tweak.Os),
    };

    // Map stable IDs and typed choices, never the translated title or the preview's display text.
    private static bool Matches(ChoiceKey key, Tweak tweak)
    {
        if (tweak.Os != key.Os)
        {
            return false;
        }

        var id = (key.Os, key.Key, key.JsonValue) switch
        {
            ("windows", "show-file-extensions", "true") => "windows-file-extensions-shown",
            ("windows", "show-file-extensions", "false") => "windows-file-extensions-hidden",
            ("windows", "advertising-id", "false") => "windows-advertising-id-off",
            ("macos", "show-hidden-files", "true") => "finder-appleshowallfiles",
            _ => null,
        };
        if (id is not null)
        {
            return tweak.Id == id;
        }

        if (key.Key == tweak.Id && key.JsonValue == "true")
        {
            return true;
        }

        if (key.Key != tweak.Slot && $"{key.Os}-{key.Key}" != tweak.Slot)
        {
            return false;
        }

        return tweak.Choice is { } choice && (key.JsonValue == Quote(choice) || key.JsonValue switch
        {
            "true" => choice is "On" or "Allowed" or "Shown",
            "false" => choice is "Off" or "Blocked" or "Hidden",
            _ => key.JsonValue == choice && ProfileParser.ScalarTypeOf(choice) == ScalarType.Number,
        });
    }

    private static string Definition(Tweak tweak) => JsonSerializer.Serialize(tweak, Json.Tweak);

    private static ChoiceKey Validate(SettingsPin pin)
    {
        var t = pin.Definition;
        var value = pin.Value.ValueKind switch
        {
            JsonValueKind.String when !string.IsNullOrWhiteSpace(pin.Value.GetString()) => Quote(pin.Value.GetString()!),
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => pin.Value.GetRawText(),
            _ => throw new InvalidDataException($"Invalid scalar for '{pin.Key}'."),
        };
        var key = new ChoiceKey(pin.Os, pin.Key, value);
        if (!SafeName(pin.Key) || !Matches(key, t) || t.Version < 1 || !LibraryRef.IsValidId(t.Id)
            || string.IsNullOrWhiteSpace(t.Check) || t.Check.Contains('\0') || t.Set.Contains('\0')
            || pin.Session != Session(t) || pin.Approval != Approval(t)
            || MachineSetting.RetiredScripts.ContainsKey(t.Id))
        {
            throw new InvalidDataException($"Invalid definition, session or approval for {key}.");
        }

        if (t.MachineSlot is not null)
        {
            if (!MachineSetting.Library.Any(action =>
                action with { Category = t.Category, Description = t.Description } == t))
            {
                throw new InvalidDataException($"Only built-in administrator actions are allowed for {key}.");
            }
        }
        else
        {
            // Reuse the library's checks for hand-only actions, reserved slots and required commands.
            var library = "{\"format\":1,\"serial\":0,\"settings\":[" + Definition(t) + "]}";
            if (LibraryFile.Parse(System.Text.Encoding.UTF8.GetBytes(library)).Library?.Settings.Count != 1)
            {
                throw new InvalidDataException($"Invalid library entry for {key}.");
            }
        }

        if (t.Undo is { } undo && (!SafeName(undo.Slot) || (t.Os switch
        {
            "windows" => undo.Registry is not { Count: > 0 } || undo.Registry.Any(v =>
                v is null || !v.Path.StartsWith(@"HKCU:\", StringComparison.OrdinalIgnoreCase)),
            "macos" => undo.Domain is null || undo.Key is null ||
                !SafeName(undo.Domain) || !SafeName(undo.Key),
            _ => true,
        })))
        {
            throw new InvalidDataException($"Unsafe undo metadata for {key}.");
        }

        return key;
    }

    private static Dictionary<ChoiceKey, SettingsPin> Read(string? text)
    {
        Dictionary<ChoiceKey, SettingsPin> pins = [];
        if (text is null)
        {
            return pins;
        }

        try
        {
            var root = JsonSerializer.Deserialize(text, Json.JsonElement);
            if (root.Deserialize(Json.SettingsLock) is not { Version: 1 } file)
            {
                throw new InvalidDataException($"Unsupported {FileName} version.");
            }

            var entries = root.GetProperty("pins");
            for (var index = 0; index < file.Pins.Count; index++)
            {
                // Tweak defaults to version one for legacy callers. A lock must state it explicitly.
                var pin = file.Pins[index];
                if (pin is null || !entries[index].GetProperty("definition").TryGetProperty("version", out _)
                    || !pins.TryAdd(Validate(pin), pin))
                {
                    throw new InvalidDataException($"Missing version, null or duplicate pin in {FileName}.");
                }
            }
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"Invalid {FileName}: {e.Message}", e);
        }

        return pins;
    }

    private static string Serialize(Dictionary<ChoiceKey, SettingsPin> pins) =>
        JsonSerializer.Serialize(new SettingsLock(1, [.. pins.OrderBy(p => p.Key.Os, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Key, StringComparer.Ordinal).ThenBy(p => p.Key.JsonValue, StringComparer.Ordinal)
            .Select(p => p.Value)]), Json.SettingsLock) + "\n";

    /// <summary>Only the group's original scalar choices, even those overridden in a profile.</summary>
    public static string Subset(string yaml, string group, string? lockJson)
    {
        var parsed = new ProfileParser();
        parsed.Parse(yaml);
        if (parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ||
            !parsed.Groups.TryGetValue(group, out var entries))
        {
            throw new InvalidDataException($"Cannot select group '{group}'. {string.Join("\n", parsed.Diagnostics)}");
        }

        var pins = Read(lockJson);
        Dictionary<ChoiceKey, SettingsPin> subset = [];
        foreach (var entry in entries.Where(e => e.Kind == ItemKind.Setting))
        {
            var os = entry.Os!.Value;
            if (entry.Choice is SettingChoice scalar)
            {
                var key = Key(entry.Key, os, scalar);
                subset[key] = pins.GetValueOrDefault(key) ?? throw new InvalidDataException($"Missing pin for {key}.");
            }
            else if (entry.Choice is CustomSetting script)
            {
                _ = Id(entry.Key, os);
                ValidateScripts(script, os);
            }
        }

        return Serialize(subset);
    }

    /// <summary>Merge reviewed pins without replacing a different definition already in use.</summary>
    public static string Merge(string? lockJson, string subsetJson)
    {
        var pins = Read(lockJson);
        foreach (var (key, pin) in Read(subsetJson))
        {
            if (pins.TryGetValue(key, out var existing) && Definition(existing.Definition) != Definition(pin.Definition))
            {
                throw new InvalidDataException($"Conflicting definitions for {key}.");
            }

            pins[key] = pin;
        }

        return Serialize(pins);
    }

    public static string EnsureIgnored(string? ignore)
    {
        ignore ??= "";
        if (ignore.Split('\n').Any(line => line.TrimEnd('\r') == FileName))
        {
            return ignore;
        }

        var newline = ignore.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var separator = ignore.Length == 0 || ignore.EndsWith('\n') ? "" : newline;
        return ignore + separator + FileName + newline;
    }
}
