using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Spec;

public sealed partial class ProfileChecklist
{
    private static readonly SemaphoreSlim SaveGate = new(1, 1);

    public static Task<ProfileChecklist> OpenAsync(ITransport transport, string source, string? profile = null,
        CancellationToken ct = default) => OpenAsync(transport, source, profile,
            transport is LocalTransport ? LocalTargetProbe.DetectHostnameAsync : null, ct);

    internal static async Task<ProfileChecklist> OpenAsync(ITransport transport, string source, string? profile,
        Func<CancellationToken, Task<string>>? hostname, CancellationToken ct)
    {
        var target = await Workspace.DescribeForEditingAsync(transport, ct).ConfigureAwait(false);
        // Fleet paths use the stable macOS LocalHostName. No session or OS version probes are needed.
        if (hostname is not null)
        {
            target = target with { Hostname = await hostname(ct).ConfigureAwait(false) };
        }
        await CheckPathsAsync(transport, source, target, ct).ConfigureAwait(false);
        if (transport is LocalTransport)
        {
            source = Path.GetFullPath(source);
        }
        var yaml = await ProfileEditor.ReadSourceAsync(transport, source, target.Os, ct).ConfigureAwait(false)
            ?? throw new IOException($"Missing {SpecLoader.FileName} in {source}.");
        var flat = ProfileComposer.IsFlat(yaml);
        var assignment = await MachineAssignment.ReadSnapshotAsync(transport, source, yaml, ct).ConfigureAwait(false);
        var (active, effective, problem) = (assignment.Profile, assignment.Preview, assignment.Problem);
        if (flat && profile is not null)
        {
            problem = "A flat source has no named profiles.";
        }
        var selected = flat ? null : profile ?? active;
        if (active is not null && effective?.SelectedProfile != active)
        {
            problem ??= "The machine assignment doesn't match the saved profile.";
        }

        var preview = effective;
        if (problem is not null || active is null || selected != active || preview is null)
        {
            preview = ProfileComposer.Preview(yaml, selected, target.Os);
        }

        var fleetPath = FleetFile.PathFor(source, target);
        var text = await transport.ReadFileAsync(fleetPath, ct).ConfigureAwait(false);
        var host = FleetFile.NormalizeHost(target.Hostname);
        var fleet = text is null ? new FleetState(host) : ReadFleet(text, host, fleetPath);
        return new(transport, source, target, active, preview, fleet, text, problem, flat, hostname);
    }

    // Status tolerates hand-edit mistakes. Never save a partial interpretation of such a file.
    private static FleetState ReadFleet(string text, string host, string path)
    {
        var load = FleetFile.Parse(text, host, path);
        if (load.Diagnostics.Count > 0 || load.State is null)
        {
            throw new InvalidDataException($"{path}: {string.Join(" ", load.Diagnostics)}");
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            var root = ProfileParser.Root(text, []);
            if (root is null ||
                root.Children.TryGetValue("host", out var name) &&
                    (name is not YamlScalarNode { Value: { } id } || FleetFile.NormalizeHost(id) != host) ||
                root.Children.TryGetValue("manual", out var manual) && manual is YamlMappingNode ticks &&
                    ticks.Children.Count != load.State.Manual.Count ||
                root.Children.TryGetValue("results", out var results) && results is YamlMappingNode states &&
                    states.Children.Count != load.State.Results.Count ||
                root.Children.TryGetValue(FleetFile.LeftOutKey, out var leftOut) && leftOut is YamlMappingNode kinds &&
                    kinds.Children.Values.OfType<YamlSequenceNode>().Sum(names => names.Children.Count) != load.State.LeftOut.Count)
            {
                throw new InvalidDataException($"Check the host and contents of {path} before updating tasks.");
            }
        }

        return load.State;
    }

    private static async Task CheckPathsAsync(ITransport transport, string source, TargetInfo target, CancellationToken ct)
    {
        var windows = target.Os == TargetOs.Windows;
        var root = source.TrimEnd('/', '\\');
        var normalized = root.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(root) || source.Any(char.IsControl) || normalized.Split('/').Contains("..") ||
            !windows && source.Contains('\\') || windows && (normalized.StartsWith("//", StringComparison.Ordinal) ||
                normalized.Contains(':') && (normalized is not [_, ':', '/', ..] || !char.IsAsciiLetter(normalized[0]) ||
                    normalized.LastIndexOf(':') != 1)))
        {
            throw new IOException("Choose a source directory without parent traversal or device paths.");
        }

        var host = FleetFile.NormalizeHost(target.Hostname);
        if (host == "unknown-host" || target.Hostname.IndexOfAny(['/', '\\']) >= 0 ||
            windows && host.Split('.')[0] is "con" or "prn" or "aux" or "nul" or
                ['c', 'o', 'm', >= '1' and <= '9'] or ['l', 'p', 't', >= '1' and <= '9'])
        {
            throw new IOException("Cannot identify a safe machine name for the fleet file.");
        }

        await RequireAsync(root, PathKind.Directory).ConfigureAwait(false);
        await RequireAsync(BackendResults.Combine(root, SpecLoader.FileName, target), PathKind.File).ConfigureAwait(false);
        await RequireAsync(BackendResults.Combine(root, FleetFile.DirectoryName, target), PathKind.Directory).ConfigureAwait(false);
        await RequireAsync(FleetFile.PathFor(root, target), PathKind.File).ConfigureAwait(false);

        async Task RequireAsync(string path, PathKind expected)
        {
            var kind = await transport.GetPathKindAsync(path, ct).ConfigureAwait(false);
            if (kind != PathKind.None && kind != expected)
            {
                throw new IOException($"Expected a regular {expected.ToString().ToLowerInvariant()} at {path}, found {kind}.");
            }
        }
    }

    /// <summary>Set an explicit value, merging unrelated ticks made since this screen opened.</summary>
    public async Task<ProfileChecklist> SetAsync(string key, bool done, CancellationToken ct = default)
    {
        if (!CanEdit)
        {
            throw new InvalidOperationException(Problem ?? "Only a valid active profile can record progress.");
        }

        var item = Items.FirstOrDefault(i => i.Entry.Key == key)
            ?? throw new InvalidOperationException($"No active task named {key}. Use the full manual. or wishes. key.");
        if (!ToolText.IsPrintable(key) || key.Contains('\n'))
        {
            throw new InvalidOperationException("Use a printable, single-line task ID.");
        }

        await SaveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Holding a named handle excludes another local CLI/TUI save across awaits without
            // requiring thread ownership (the continuation can run on a different thread).
            var created = true;
            using var guard = _transport is LocalTransport ? new Mutex(false, "HermitCrab.ProfileChecklist", out created) : null;
            if (!created)
            {
                throw new IOException("Another checklist is saving. Try again.");
            }

            var current = await OpenAsync(_transport, _source, ActiveProfile, _hostname, ct).ConfigureAwait(false);
            var latest = current.Items.FirstOrDefault(i => i.Entry.Key == key);
            if (!current.CanEdit || current.IsFlat != IsFlat || current.Target != Target || latest is null || latest.Entry.Value != item.Entry.Value)
            {
                throw new InvalidOperationException(current.Problem ?? "Machine, profile or task changed. Reopen the checklist.");
            }

            if (latest.Done == done)
            {
                return current;
            }

            if (latest.Tick != item.Tick)
            {
                throw new InvalidOperationException("Task completion changed. Reopen the checklist.");
            }

            var updated = done ? current._fleet.Tick(key, DateOnly.FromDateTime(DateTime.Today)) : current._fleet.Untick(key);
            var text = FleetFile.Serialize(updated);
            var path = FleetFile.PathFor(_source, Target);
            var roundTrip = FleetFile.Parse(text, updated.Host, path);
            if (roundTrip.Diagnostics.Count > 0 || roundTrip.State is not { } saved ||
                !saved.SameAs(updated) || saved.CheckedAt != updated.CheckedAt)
            {
                throw new InvalidDataException($"Cannot preserve the data in {path}. Nothing was written.");
            }

            await CheckPathsAsync(_transport, _source, Target, ct).ConfigureAwait(false);
            if (await _transport.ReadFileAsync(path, ct).ConfigureAwait(false) != current._fleetText)
            {
                throw new IOException($"Concurrent edit to {path}. Reopen the checklist.");
            }

            await _transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
            return new(_transport, _source, Target, ActiveProfile, current.Preview, updated, text, null, IsFlat, _hostname);
        }
        finally
        {
            SaveGate.Release();
        }
    }
}
