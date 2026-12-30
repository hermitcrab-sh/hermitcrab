using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Spec.ProfileComposer;

namespace HermitCrab.Engine.Spec;

public sealed record ProfileSettingsChange(string Choice, IReadOnlyList<string> Profiles, Tweak? Before,
    Tweak After, string Session, string Approval);

public sealed record ProfileSettingsPlan(string? PreviousLock, string? LockJson, string? PreviousIgnore,
    string? IgnoreText, IReadOnlyList<ProfileSettingsChange> Changes, IReadOnlyDictionary<string, string> Scripts,
    IReadOnlyList<SpecDiagnostic> Diagnostics, string? ReviewHash)
{
    public bool Changed => PreviousLock != LockJson || PreviousIgnore != IgnoreText;
}

public static partial class ProfileSettings
{
    /// <summary>Review missing pins and, only on request, newer versions. Retain unrelated pins.</summary>
    public static async Task<ProfileSettingsPlan> PlanAsync(ITransport transport, string root, bool update = false,
        CancellationToken ct = default, LibraryFile? library = null)
    {
        var diagnostics = new List<SpecDiagnostic>();
        var changes = new List<ProfileSettingsChange>();
        var scripts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        SourceLocation? location = null;
        try
        {
            var yaml = await ReadAsync(transport, root, SpecLoader.FileName, ct).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Missing {SpecLoader.FileName}.");
            var parser = new ProfileParser();
            parser.Parse(yaml);
            diagnostics.AddRange(parser.Diagnostics);
            if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                return Failed();
            }

            var before = await ReadAsync(transport, root, FileName, ct).ConfigureAwait(false);
            var pins = Read(before);
            var declarations = Settings(parser).ToList();
            var affected = new Dictionary<ChoiceKey, List<string>>();
            foreach (var os in declarations.Select(e => e.Os!.Value).Distinct())
            {
                foreach (var profile in parser.Profiles.Keys.Order(StringComparer.Ordinal))
                {
                    var preview = Preview(yaml, profile, os);
                    diagnostics.AddRange(preview.Diagnostics.Where(d => !diagnostics.Contains(d)));
                    foreach (var entry in preview.Items.Where(e => e.Choice is SettingChoice))
                    {
                        var key = Key(entry.Key, os, (SettingChoice)entry.Choice!);
                        if (!affected.TryGetValue(key, out var names))
                        {
                            affected.Add(key, names = []);
                        }

                        names.Add(profile);
                    }
                }
            }

            var scalarEntries = declarations.Where(e => e.Choice is SettingChoice);
            foreach (var group in scalarEntries.GroupBy(e => Key(e.Key, e.Os!.Value, (SettingChoice)e.Choice))
                .OrderBy(g => g.Key.ToString(), StringComparer.Ordinal))
            {
                var key = group.Key;
                location = group.First().Location;
                if (pins.TryGetValue(key, out var current) && !update)
                {
                    continue;
                }

                var choices = TweakCatalog.LibraryFor(group.First().Os!.Value, library ?? LibraryLoader.Current)
                    .Where(t => Matches(key, t) && (current is null || t.Id == current.Definition.Id)).ToList();
                if (choices.Count != 1)
                {
                    diagnostics.Add(new(DiagnosticSeverity.Error,
                        $"{(choices.Count == 0 ? "No" : "Ambiguous")} library definition for {key}.", location));
                    continue;
                }

                var next = choices[0];
                if (current is not null && next.Version <= current.Definition.Version)
                {
                    if (next.Version == current.Definition.Version && Definition(current.Definition) != Definition(next))
                    {
                        diagnostics.Add(new(DiagnosticSeverity.Error,
                            $"{next.Ref} changed without a version increase. Keeping the reviewed pin for {key}.", location));
                    }

                    continue;
                }

                var profiles = affected.GetValueOrDefault(key) ?? [];
                var pin = new SettingsPin(key.Os, key.Key, JsonSerializer.Deserialize(key.JsonValue, Json.JsonElement),
                    next, Session(next), Approval(next));
                Validate(pin);
                pins[key] = pin;
                changes.Add(new(key.ToString(), profiles, current?.Definition, next, pin.Session, pin.Approval));
            }

            foreach (var entry in declarations.Where(e => e.Choice is CustomSetting))
            {
                location = entry.Location;
                var os = entry.Os!.Value;
                _ = Id(entry.Key, os);
                await ReadScriptsAsync(transport, root, (CustomSetting)entry.Choice, os, scripts, ct).ConfigureAwait(false);
            }

            location = null;
            var after = changes.Count == 0 ? before : Serialize(pins);
            var ignore = after is null ? null : await ReadAsync(transport, root, Ignore, ct).ConfigureAwait(false);
            var nextIgnore = after is null ? null : EnsureIgnored(ignore);
            string? hash = null;
            if (!diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) && (before != after || ignore != nextIgnore))
            {
                // Length-delimited by JSON strings, including the absence of a file. Bind approval to the
                // exact source and reviewed output, including assets and all unrelated file contents.
                string?[] inputs = [root, yaml, before, after, ignore, nextIgnore, .. scripts.Values];
                var review = string.Join('\n', inputs.Select(s => s is null ? "null" : Quote(s)));
                hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(review)));
            }

            return new(before, after, ignore, nextIgnore, changes, scripts, diagnostics, hash);
        }
        catch (Exception e) when (IsFileError(e) || e is JsonException)
        {
            diagnostics.Add(new(DiagnosticSeverity.Error, e.Message, location));
            return Failed();
        }

        ProfileSettingsPlan Failed() => new(null, null, null, null, changes, scripts, diagnostics, null);
    }

    /// <summary>Replan before saving. A rejected, stale or invalid review writes nothing.</summary>
    public static async Task AcceptAsync(ITransport transport, string root, string reviewHash, bool update = false,
        CancellationToken ct = default, LibraryFile? library = null)
    {
        var plan = await PlanAsync(transport, root, update, ct, library).ConfigureAwait(false);
        if (plan.ReviewHash is null || plan.ReviewHash != reviewHash)
        {
            throw new InvalidDataException("Settings review is stale or invalid. Review again before accepting.");
        }

        async Task WriteAsync(string path, string? previous, string text)
        {
            if (await ReadAsync(transport, root, path, ct).ConfigureAwait(false) != previous)
            {
                throw new IOException($"{path} changed after review.");
            }

            await transport.WriteFileAsync(Path.Combine(root, path), text, ct).ConfigureAwait(false);
        }

        var changedIgnore = plan.IgnoreText != plan.PreviousIgnore;
        if (changedIgnore)
        {
            await WriteAsync(Ignore, plan.PreviousIgnore, plan.IgnoreText!).ConfigureAwait(false);
        }

        try
        {
            if (plan.PreviousLock != plan.LockJson)
            {
                await WriteAsync(FileName, plan.PreviousLock, plan.LockJson!).ConfigureAwait(false);
            }
        }
        catch when (changedIgnore)
        {
            if (await ReadAsync(transport, root, Ignore, CancellationToken.None).ConfigureAwait(false) == plan.IgnoreText)
            {
                var path = Path.Combine(root, Ignore);
                if (plan.PreviousIgnore is null)
                {
                    await transport.DeleteFileAsync(path, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    await transport.WriteFileAsync(path, plan.PreviousIgnore, CancellationToken.None).ConfigureAwait(false);
                }
            }

            throw;
        }
    }
}
