using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed record AssignedProfile(string? Profile, IReadOnlyList<string> Excludes, string Overrides,
    ProfilePreview? Preview, string? Problem);

public sealed record AssignmentPlan(AssignedProfile Current, AssignedProfile Selection, string Review,
    IReadOnlyList<string> Changes)
{
    public bool IsFlat { get; internal init; }
    internal string ConfigPath { get; init; } = "";
    internal string? Before { get; init; }
    internal string After { get; init; } = "";
    internal string Source { get; init; } = "";
    internal string Yaml { get; init; } = "";

    public IEnumerable<string> Describe()
    {
        if (IsFlat)
        {
            foreach (var item in Selection.Preview?.Items ?? [])
            {
                yield return $"{item.Key} = {item.Value}";
            }
            yield break;
        }
        yield return $"Active: {Current.Profile ?? "none"} → {Selection.Profile ?? "none"}";
        yield return $"This machine excludes: {string.Join(", ", Selection.Excludes)}";
        yield return $"This machine overrides: {Selection.Overrides}";
        if (Selection.Preview is { } preview && Selection.Profile is { } name && preview.Profiles.TryGetValue(name, out var groups))
        {
            foreach (var group in groups)
            {
                yield return $"{group}: {preview.Items.Count(i => i.Groups.Contains(group))} items";
            }

            yield return $"{preview.Items.Count} unique items. Stopping checks leaves files and installations in place.";
            foreach (var item in preview.Items)
            {
                yield return $"{item.Key} = {item.Value} ({string.Join(", ", item.Groups)}) {item.Override}".TrimEnd();
            }
        }

        foreach (var change in Changes)
        {
            yield return change;
        }
    }
}

/// <summary>Read only local data. Even chezmoi data can evaluate a repository's templates.</summary>
public static partial class MachineAssignment
{
    private const string LocalKey = "hermitcrabAssignment";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<AssignedProfile> ReadAsync(ITransport transport, string source, CancellationToken ct = default) =>
        (await PlanAsync(transport, source, ct: ct).ConfigureAwait(false)).Current;

    public static async Task<AssignedProfile> ReadSnapshotAsync(ITransport transport, string source, string yaml, CancellationToken ct = default) =>
        (await BuildAsync(transport, source, null, null, null, yaml, ct).ConfigureAwait(false)).Current;

    public static Task<AssignmentPlan> PlanAsync(ITransport transport, string source, string? profile = null,
        IReadOnlyList<string>? excludes = null, string? overrides = null, CancellationToken ct = default) =>
        BuildAsync(transport, source, profile, excludes, overrides, null, ct);

    private static async Task<AssignmentPlan> BuildAsync(ITransport transport, string source, string? profile,
        IReadOnlyList<string>? excludes, string? overrides, string? snapshot, CancellationToken ct)
    {
        var empty = new AssignedProfile(null, [], "{}", null, null);
        try
        {
            ct.ThrowIfCancellationRequested();
            var target = snapshot is null ? await transport.DescribeAsync(ct).ConfigureAwait(false)
                : await Workspace.DescribeForEditingAsync(transport, ct).ConfigureAwait(false);
            if (transport is LocalTransport)
            {
                source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            }

            string At(string root, string name) => BackendResults.Combine(root, name, target);
            var home = target.HomeDirectory;
            var config = At(home, ".config");
            var directory = At(config, "chezmoi");
            var path = At(directory, "chezmoi.toml");
            var spec = At(source, SpecLoader.FileName);
            if (string.IsNullOrWhiteSpace(home) || string.IsNullOrWhiteSpace(source) || source.Any(char.IsControl)
                || source.Replace('\\', '/').Split('/').Contains("..")
                || path.StartsWith(source.TrimEnd('/', '\\') + (target.Os == TargetOs.Windows ? "\\" : "/"), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Choose a source outside the machine config and use a safe home directory.");
            }

            if (await transport.GetPathKindAsync(home, ct).ConfigureAwait(false) is PathKind.Link or PathKind.File)
            {
                throw new InvalidDataException($"Expected an ordinary folder at {home}.");
            }

            if (await transport.GetPathKindAsync(source, ct).ConfigureAwait(false) is PathKind.Link or PathKind.File ||
                await transport.GetPathKindAsync(spec, ct).ConfigureAwait(false) is PathKind.Link or PathKind.Directory)
            {
                throw new InvalidDataException($"Expected an ordinary source and file at {spec}.");
            }

            var yaml = snapshot ?? (transport is LocalTransport
                ? await ProfileEditor.ReadSourceAsync(transport, source, target.Os, ct).ConfigureAwait(false)
                : await transport.ReadFileAsync(spec, ct).ConfigureAwait(false))
                ?? throw new InvalidDataException($"No {SpecLoader.FileName} at {source}.");
            if (ProfileComposer.IsFlat(yaml))
            {
                if (profile is not null && profile != ProfileComposer.FlatProfile || excludes is { Count: > 0 } ||
                    overrides is not (null or "" or "{}"))
                {
                    throw new InvalidDataException("A flat source has no named profiles or machine exceptions.");
                }

                var flat = Resolve(yaml, ProfileComposer.FlatProfile, target.Os, [], "{}");
                var review = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"flat\0{target.Hostname}\0{target.Os}\0{source}\0{yaml}")));
                return new(flat, flat, review, []) { Source = source, Yaml = yaml, IsFlat = true };
            }

            if (transport is LocalTransport && Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg &&
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(xdg)) != config)
            {
                throw new InvalidDataException("Machine assignment requires the default chezmoi configuration directory. Check XDG_CONFIG_HOME.");
            }

            foreach (var folder in new[] { config, directory })
            {
                if (await transport.GetPathKindAsync(folder, ct).ConfigureAwait(false) is PathKind.Link or PathKind.File)
                {
                    throw new InvalidDataException($"Expected an ordinary folder at {folder}.");
                }
            }

            if (await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) is PathKind.Link or PathKind.Directory)
            {
                throw new InvalidDataException($"Expected an ordinary file at {path}.");
            }

            foreach (var name in new[] { "chezmoi.yaml", "chezmoi.yml", "chezmoi.json", "chezmoi.jsonc" })
            {
                if (await transport.GetPathKindAsync(At(directory, name), ct).ConfigureAwait(false) != PathKind.None)
                {
                    throw new InvalidDataException($"Found {name}. Machine assignment needs a single chezmoi.toml config.");
                }
            }

            var before = await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) == PathKind.None
                ? null : await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            var data = new Config(before ?? "");
            var saved = data.Value(Profiles.DataKey);
            var local = data.Value(LocalKey);
            var active = empty;
            var mismatched = false;
            if (local is not null)
            {
                var fields = Encoding.UTF8.GetString(Convert.FromBase64String(local)).Split('\0');
                if (fields.Length < 3)
                {
                    throw new InvalidDataException($"Invalid {LocalKey} in {path}.");
                }

                // An external profile edit revokes consent. Never inherit exceptions from the stale record.
                mismatched = fields[1] != saved;
                if (!mismatched && fields[0] == source)
                {
                    active = Resolve(yaml, fields[1], target.Os, fields[3..], fields[2]);
                }
            }

            // A legacy .profile alone is not consent to run checks in a new repository.
            profile ??= active.Profile;
            var same = profile == active.Profile;
            var selection = profile is null ? empty : Resolve(yaml, profile, target.Os,
                excludes ?? (same ? active.Excludes : []), overrides ?? (same ? active.Overrides : "{}"));
            var after = before ?? "";
            if (selection is { Profile: { } chosen, Problem: null })
            {
                string[] fields = [source, chosen, selection.Overrides, .. selection.Excludes];
                data.Set(Profiles.DataKey, chosen);
                data.Set(LocalKey, Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join('\0', fields))));
                after = data.Render();
            }

            var changes = Diff(active, selection).ToList();
            if (mismatched)
            {
                changes.Add("The chezmoi profile changed outside HermitCrab. Saving replaces the previous assignment and its exceptions.");
            }
            if (saved is not null && saved != profile)
            {
                changes.Insert(0, $"chezmoi profile: {saved} → {profile}");
            }

            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{target.Hostname}\0{target.Os}\0{source}\0{path}\0{before}\0{yaml}\0{after}")));
            return new(active, selection, hash, changes)
            {
                Source = source, Yaml = yaml, ConfigPath = path, Before = before, After = after,
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException or NotSupportedException or InvalidOperationException)
        {
            var error = empty with { Problem = ex.Message };
            return new(error, error, "", []);
        }
    }

    public static async Task SaveAsync(ITransport transport, AssignmentPlan plan, string review, CancellationToken ct = default)
    {
        if (plan.IsFlat)
        {
            throw new InvalidDataException("A flat source needs no machine assignment.");
        }
        if (plan.Selection.Problem is not null || plan.Selection.Profile is null || review != plan.Review || review.Length == 0)
        {
            throw new InvalidDataException(plan.Selection.Problem ?? "Select a profile and confirm its current preview.");
        }

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await PlanAsync(transport, plan.Source, plan.Selection.Profile, plan.Selection.Excludes,
                plan.Selection.Overrides, ct).ConfigureAwait(false);
            if (current.Review != review || current.Selection.Problem is not null)
            {
                throw new InvalidDataException("The profile or machine config changed. Review the selection again.");
            }

            ct.ThrowIfCancellationRequested();
            if (current.Before != current.After)
            {
                if (transport is LocalTransport && !OperatingSystem.IsWindows())
                {
                    await WritePrivateConfigAsync(transport, current, ct).ConfigureAwait(false);
                }
                else
                {
                    await transport.WriteFileAsync(current.ConfigPath, current.After, ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    // The config may contain secrets. A normal temp-file swap could make it world-readable.
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static async Task WritePrivateConfigAsync(ITransport transport, AssignmentPlan plan, CancellationToken ct)
    {
        var path = plan.ConfigPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(plan.After), ct).ConfigureAwait(false);
            }

            if (await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) is PathKind.Link or PathKind.Directory ||
                await transport.ReadFileAsync(path, ct).ConfigureAwait(false) != plan.Before)
            {
                throw new InvalidDataException("The machine config changed. Review the selection again.");
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: plan.Before is not null);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static AssignedProfile Resolve(string yaml, string name, TargetOs os, IReadOnlyList<string> excludes, string overrides)
    {
        if (!Profiles.IsValidName(name) || name.Any(char.IsControl) || name.EndsWith('.') ||
            overrides.Contains('\0') || excludes.Any(key => key.Any(char.IsControl)))
        {
            return new(name, excludes, overrides, null, "Invalid profile name or machine exception.");
        }

        var keys = excludes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var preview = ProfileComposer.PreviewForMachine(yaml, name, os, keys, overrides);
        var problem = preview.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            ? string.Join("\n", preview.Diagnostics) : null;
        return new(name, keys, overrides, preview, problem);
    }

    private static IEnumerable<string> Diff(AssignedProfile from, AssignedProfile to)
    {
        var previous = (from.Preview?.Items ?? []).ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal);
        foreach (var item in to.Preview?.Items ?? [])
        {
            if (!previous.Remove(item.Key, out var value))
            {
                yield return $"+ {item.Key} = {item.Value}";
            }
            else if (value != item.Value)
            {
                yield return $"~ {item.Key}: {value} → {item.Value}";
            }
        }

        foreach (var key in previous.Keys)
        {
            yield return $"- {key} (stop checking, keep installed)";
        }
    }

    // Edit only two simple string values, preserving comments, indentation and every other line.
    private sealed class Config
    {
        private readonly List<string> _lines;
        private readonly string _newline;
        private readonly Dictionary<string, (int Index, Group Text)> _values = new(StringComparer.Ordinal);
        private int _data = -1;

        public Config(string text)
        {
            _newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            _lines = [.. text.Split('\n')];
            var table = "";
            for (var i = 0; i < _lines.Count; i++)
            {
                var line = _lines[i].Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                if (line[0] == '[' && Header().Match(line) is { Success: true } header)
                {
                    table = header.Groups[1].Value;
                    if (table == "data" && _data < 0)
                    {
                        _data = i;
                    }
                    else if (table.Equals("data", StringComparison.OrdinalIgnoreCase))
                    {
                        throw UnsafeConfig();
                    }

                    continue;
                }

                if (line.Contains("\"\"\"", StringComparison.Ordinal) || line.Contains("'''", StringComparison.Ordinal)
                    || Field().Match(line) is not { Success: true } field)
                {
                    throw UnsafeConfig();
                }

                var key = field.Groups[1].Value;
                if (table == "" && key.Equals("data", StringComparison.OrdinalIgnoreCase))
                {
                    throw UnsafeConfig();
                }

                if (table == "data" && (key.Equals(Profiles.DataKey, StringComparison.OrdinalIgnoreCase)
                    || key.Equals(LocalKey, StringComparison.OrdinalIgnoreCase)))
                {
                    var value = ValueLine().Match(_lines[i]);
                    if (!value.Success || key is not (Profiles.DataKey or LocalKey) || !_values.TryAdd(key, (i, value.Groups[1])))
                    {
                        throw UnsafeConfig();
                    }
                }
            }
        }

        private static InvalidDataException UnsafeConfig() => new("Cannot safely edit chezmoi.toml. Use simple [data] string fields and one assignment per line.");

        internal string? Value(string key) => _values.TryGetValue(key, out var entry) ? entry.Text.Value[1..^1] : null;

        internal void Set(string key, string value)
        {
            if (_values.TryGetValue(key, out var entry))
            {
                var line = _lines[entry.Index];
                _lines[entry.Index] = line[..entry.Text.Index] + "\"" + value + "\"" + line[(entry.Text.Index + entry.Text.Length)..];
            }
            else
            {
                if (_data < 0)
                {
                    _data = _lines.Count;
                    if (_lines[^1].Length == 0)
                    {
                        _data--;
                    }

                    _lines.Insert(_data, "[data]" + _newline[..^1]);
                }

                _lines.Insert(_data + 1, $"{key} = \"{value}\"" + _newline[..^1]);
            }
        }

        internal string Render() => string.Join('\n', _lines);
    }

    [GeneratedRegex(@"^\[([A-Za-z0-9_.-]+)\]\s*(?:#.*)?$")]
    private static partial Regex Header();

    [GeneratedRegex(@"^([A-Za-z0-9_-]+)\s*=\s*\S")]
    private static partial Regex Field();

    [GeneratedRegex("""^\s*[A-Za-z0-9_-]+\s*=\s*("[A-Za-z0-9_.+/=-]*"|'[A-Za-z0-9_.+/=-]*')\s*(?:#.*)?$""")]
    private static partial Regex ValueLine();
}
