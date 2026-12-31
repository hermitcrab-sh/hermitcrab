using System.Text.RegularExpressions;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Spec.ProfileComposer;

namespace HermitCrab.Engine.Spec;

internal sealed record MacPreferenceRead(string Domain, string Key, string Expected);

public sealed record ProfileSettingsResult(IReadOnlyList<SpecItem> Items, IReadOnlyDictionary<string, string> Files,
    IReadOnlyList<SpecDiagnostic> Diagnostics, IReadOnlyDictionary<string, string> Scripts);

/// <summary>Translate only settings selected by the composer. No writes or command execution.</summary>
public static partial class ProfileSettings
{
    // Recognize the entire embedded comparison. Only its data can cross into the automatic check.
    private static MacPreferenceRead? PreferenceRead(Tweak? builtIn)
    {
        if (builtIn is not { Os: "macos", HasScript: true, Undo: { CurrentHost: false } undo })
        {
            return null;
        }
        var match = Regex.Match(builtIn.Check,
            """\Adefaults read ([a-zA-Z0-9.]+) "([a-zA-Z0-9_-]+)" 2>/dev/null \| grep -qxF "([a-zA-Z0-9_ ./~-]+)"\z""");
        return match.Success && match.Groups[1].Value == undo.Domain && match.Groups[2].Value == undo.Key
            ? new(undo.Domain, undo.Key, match.Groups[3].Value) : null;
    }

    public static Task<ProfileSettingsResult> ResolveAsync(ITransport transport, string root, string yaml,
        ProfilePreview preview, TargetOs os, CancellationToken ct = default) =>
        ResolveForGenerationAsync(transport, root, yaml, preview, os, false, ct);

    internal static async Task<ProfileSettingsResult> ResolveForGenerationAsync(ITransport transport, string root, string yaml,
        ProfilePreview preview, TargetOs os, bool flatStage, CancellationToken ct = default,
        IReadOnlyList<string>? missingPins = null)
    {
        var diagnostics = new List<SpecDiagnostic>();
        var items = new List<SpecItem>();
        var scripts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var slots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        SourceLocation? at = null;
        try
        {
            var entries = preview.Items.Where(e => e.Kind == ItemKind.Setting).ToList();
            if (entries.Count == 0)
            {
                return new([], files, diagnostics, scripts);
            }

            if (preview.SelectedProfile is not { } profile || !SafeName(profile))
            {
                throw new InvalidDataException("Missing or unsafe profile name for setting scripts.");
            }

            var pins = Read(await ReadAsync(transport, root, FileName, ct).ConfigureAwait(false));
            foreach (var entry in entries)
            {
                at = entry.Locations.LastOrDefault();
                var id = Id(entry.Key, os);
                // A local override can share a source position with a different choice in the repository.
                var choice = entry.Choice;
                var extension = os == TargetOs.Windows ? "ps1" : "sh";
                var path = $".chezmoiscripts/run_onchange_{profile.Length}-{profile}-{OsName(os)}-{id}.{extension}.tmpl";
                var item = new SpecItem(id, ItemKind.Setting) { Os = [os], Profiles = flatStage ? [] : [profile], Location = at.Value };
                string? command = null;
                string slot = id;
                if (choice is SettingChoice scalar)
                {
                    var key = Key(entry.Key, os, scalar);
                    var builtIn = os == TargetOs.MacOS ? FindTweak(entry, os, LibraryLoader.BuiltIn) : null;
                    var read = PreferenceRead(builtIn);
                    var pin = pins.GetValueOrDefault(key);
                    var t = pin?.Definition;
                    if (t is null && missingPins?.Contains(entry.Key) == true)
                    {
                        if (read is null && flatStage)
                        {
                            continue;
                        }
                        if (read is not null)
                        {
                            t = builtIn;
                        }
                    }
                    if (t is null)
                    {
                        diagnostics.Add(new(DiagnosticSeverity.Error, $"Missing pin for {key}. Review with profile-lock.", at));
                        continue;
                    }

                    slot = t.Slot;
                    item = item with
                    {
                        Tweak = t.Id, TweakVersion = t.Version, Check = t.Check,
                        PreferenceRead = t == builtIn ? read : null,
                        Note = t.ByHand?.Instructions ?? t.Title, Expected = t.Title,
                        SetupWait = t.ByHand is not null,
                        SetupCheck = t.ByHand is null ? null : t.Check,
                        SetupLaunch = t.ByHand is null ? null : Processes.SettingsPage.Command(t.ByHand.Page),
                        Session = Session(t) == "local" ? SessionRequirement.Local : SessionRequirement.Any,
                    };
                    // A pin can retain the original title and check but replace the change or Undo.
                    // Compare the entire version, including registry value lists, by content.
                    if (TweakCatalog.ForSetting(item, os, LibraryLoader.BuiltIn) is { } known && Definition(known) == Definition(t))
                    {
                        item = item with { BuiltInSetting = known };
                    }
                    if (t.HasScript)
                    {
                        command = t.Undo is null ? t.Set : SettingUndo.SaveScript(t.Undo, os) + "\n" + t.Set;
                    }
                    else
                    {
                        diagnostics.Add(new(DiagnosticSeverity.Warning,
                            $"{entry.Key} requires {(t.ByHand is null ? "separate administrator approval" : t.ByHand.Instructions)}.", at));
                    }
                }
                else if (choice is CustomSetting custom)
                {
                    await ReadScriptsAsync(transport, root, custom, os, scripts, ct).ConfigureAwait(false);
                    command = scripts[custom.Apply];
                    item = item with
                    {
                        Note = custom.Note,
                        Check = os == TargetOs.Windows
                            ? $"& './{custom.Check}'; if (-not $?) {{ exit 1 }}; exit $LASTEXITCODE"
                            : $"/bin/sh '{custom.Check}'",
                    };
                }
                else
                {
                    throw new InvalidDataException($"No typed choice for {entry.Key}.");
                }

                if (!slots.TryAdd(slot, entry.Key))
                {
                    throw new InvalidDataException($"{slots[slot]} and {entry.Key} both control '{slot}'. Choose one.");
                }

                if (command is not null)
                {
                    var wrapper = flatStage ? RepoActions.SetScript(command, os)
                        : "{{ if and (index . \"profile\") (eq (index . \"profile\") " + Quote(profile) + ") -}}\n"
                        + RepoActions.SetScript(command, os) + "{{ end -}}\n";
                    files.Add(path, wrapper);
                    item = item with { Apply = path };
                }

                items.Add(item);
            }
        }
        catch (Exception e) when (IsFileError(e))
        {
            diagnostics.Add(new(DiagnosticSeverity.Error, e.Message, at));
        }

        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            files.Clear();
            items.Clear();
        }

        return new(items, files, diagnostics, scripts);
    }

    private static bool IsFileError(Exception error) =>
        error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static IEnumerable<Request> Settings(ProfileParser parsed) =>
        parsed.Groups.Values.SelectMany(g => g).Concat(parsed.Profiles.Values.SelectMany(p => p.Overrides))
            .Where(e => e.Kind == ItemKind.Setting);

    private static void ValidateScripts(CustomSetting custom, TargetOs os)
    {
        var extension = os == TargetOs.Windows ? ".ps1" : ".sh";
        foreach (var path in new[] { custom.Check, custom.Apply })
        {
            var parts = path.Split('/');
            if (parts is not [".hermitcrab", "settings", .., _] || !path.EndsWith(extension, StringComparison.Ordinal)
                || parts.Skip(2).Any(p => !SafeName(p) || Reserved(p)))
            {
                throw new InvalidDataException($"Unsafe setting script '{path}'. Use .hermitcrab/settings/ and {extension}.");
            }
        }

        static bool Reserved(string part)
        {
            var stem = part.Split('.')[0].ToUpperInvariant();
            return stem is "CON" or "PRN" or "AUX" or "NUL" ||
                stem.Length == 4 && (stem[..3] is "COM" or "LPT") && char.IsAsciiDigit(stem[3]);
        }
    }

    private static async Task ReadScriptsAsync(ITransport transport, string root, CustomSetting custom, TargetOs os,
        IDictionary<string, string> scripts, CancellationToken ct)
    {
        ValidateScripts(custom, os);
        foreach (var path in new[] { custom.Check, custom.Apply })
        {
            if (!scripts.ContainsKey(path))
            {
                var content = await ReadAsync(transport, root, path, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(content) || content.Contains('\0'))
                {
                    throw new InvalidDataException($"Missing, empty or binary setting script '{path}'.");
                }

                scripts.Add(path, content);
            }
        }
    }

    // Inspect every component before reading. Neither a junction nor a leaf symlink is an asset.
    private static async Task<string?> ReadAsync(ITransport transport, string root, string relative, CancellationToken ct)
    {
        var path = root;
        foreach (var part in relative.Split('/'))
        {
            if (await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) != PathKind.Directory)
            {
                throw new InvalidDataException($"Expected an ordinary directory at '{path}'.");
            }

            path = Path.Combine(path, part);
        }

        return await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) switch
        {
            PathKind.None => null,
            PathKind.File => await transport.ReadFileAsync(path, ct).ConfigureAwait(false)
                ?? throw new IOException($"'{path}' changed while reading."),
            _ => throw new InvalidDataException($"Expected an ordinary file at '{path}'."),
        };
    }
}
