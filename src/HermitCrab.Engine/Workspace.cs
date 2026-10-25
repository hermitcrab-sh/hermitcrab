using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine;

/// <summary>
/// One machine and its spec repo, loaded and ready to check: the spec, the catalog merged from the native
/// files, and this machine's fleet state. This is what the CLI, and later the TUI, start from.
/// </summary>
/// <param name="Context">What checks and fixes run against.</param>
/// <param name="Items">Every item, from the spec and the native files.</param>
/// <param name="Diagnostics">Warnings from loading: spec warnings, items no native file lists, a native file
/// that couldn't be read. Errors stop the load, so a loaded workspace has none.</param>
public sealed record Workspace(CheckContext Context, IReadOnlyList<CatalogItem> Items, IReadOnlyList<SpecDiagnostic> Diagnostics)
{
    public const string BrewfileName = "Brewfile";
    public const string WingetConfigurationName = "configuration.dsc.yaml";

    /// <summary>Load the workspace for <paramref name="transport"/>'s target. <paramref name="sourceDirectory"/> is
    /// the spec repo (chezmoi's source); null asks chezmoi where it is.</summary>
    public static async Task<WorkspaceLoad> LoadAsync(ITransport transport, string? sourceDirectory = null, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        var diagnostics = new List<SpecDiagnostic>();

        if (sourceDirectory is null)
        {
            var found = await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
                exe => new CommandRequest(exe, ["--no-tty", "source-path"]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
            if (!found.Ok || found.Stdout.Trim() is not { Length: > 0 } path)
            {
                return Failed($"Couldn't find the spec repo: {(found.Failure == CliFailure.NotStarted ? "chezmoi isn't installed." : BackendResults.FirstLine(found.Message("chezmoi source-path gave no answer.")))} Pass --source to name it.");
            }

            sourceDirectory = path;
        }

        // The spec. A repo without one still has native files worth showing, so that's a warning, not an error.
        var specPath = BackendResults.Combine(sourceDirectory, SpecLoader.FileName, target);
        var spec = new MachineSpec([]);
        if (await transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) is { } yaml)
        {
            var loaded = SpecLoader.Parse(yaml, specPath);
            diagnostics.AddRange(loaded.Diagnostics);
            if (loaded.Spec is null)
            {
                return new WorkspaceLoad(null, diagnostics, specPath);
            }

            spec = loaded.Spec;
        }
        else
        {
            diagnostics.Add(Warning($"No {SpecLoader.FileName} in {sourceDirectory}; showing only what the native files list."));
        }

        // This machine's fleet file. An unreadable one stops the load: carrying on would overwrite its ticks.
        var fleet = await FleetFile.LoadAsync(transport, sourceDirectory, ct).ConfigureAwait(false);
        diagnostics.AddRange(fleet.Diagnostics);
        if (fleet.State is null)
        {
            return new WorkspaceLoad(null, diagnostics, fleet.Source);
        }

        var context = new CheckContext(transport, target, sourceDirectory, fleet.State);
        var sources = new List<NativeSource>();

        var (managed, managedFailure) = await ChezmoiBackend.LoadManagedAsync(context, ct).ConfigureAwait(false);
        if (managed is not null)
        {
            // HermitCrab's own files live in the source repo, so unless .chezmoiignore lists them chezmoi copies
            // them into the home directory as dotfiles. Leave them out of the items and say how to stop it.
            var own = managed.Entries.Where(e => IsHermitCrabFile(e.Id)).ToList();
            if (own.Count > 0)
            {
                diagnostics.Add(Warning(
                    $"chezmoi manages HermitCrab's own files as dotfiles ({string.Join(", ", own.Select(e => e.Id))}). " +
                    $"Add {string.Join(", ", HermitCrabFiles)} and {FleetFile.DirectoryName}/** to .chezmoiignore."));
                managed = managed with { Entries = [.. managed.Entries.Except(own)] };
            }

            sources.Add(managed);
        }
        else
        {
            diagnostics.Add(Warning($"Dotfiles aren't listed: {managedFailure}"));
        }

        // Both package files are read on every OS: one spec repo serves Macs and Windows boxes, and the other
        // OS's packages then show as "can't check here" rather than vanishing.
        if (await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, BrewfileName, target), ct).ConfigureAwait(false) is { } brewfile)
        {
            sources.Add(BrewfileParser.Parse(brewfile, BrewfileName));
        }

        if (await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, WingetConfigurationName, target), ct).ConfigureAwait(false) is { } winget)
        {
            var configuration = WingetConfigurationParser.Parse(winget);
            diagnostics.AddRange(configuration.Diagnostics.Select(d => d with { Message = $"{WingetConfigurationName}: {d.Message}" }));
            sources.Add(configuration.ToNativeSource(WingetConfigurationName));
        }

        var catalog = ItemCatalog.Build(spec, sources);
        diagnostics.AddRange(catalog.Diagnostics);
        return new WorkspaceLoad(new Workspace(context, catalog.Items, diagnostics), diagnostics, specPath);

        WorkspaceLoad Failed(string message) =>
            new(null, [new SpecDiagnostic(DiagnosticSeverity.Error, message, null)], sourceDirectory ?? "");
    }

    /// <summary>Record a check's results in this machine's fleet file, unless only the timestamp would change —
    /// so checking repeatedly doesn't leave a commit's worth of noise each time. Returns whether it wrote.</summary>
    public async Task<bool> RecordAsync(IEnumerable<ItemResult> results, DateTimeOffset at, CancellationToken ct = default)
    {
        var updated = Context.Fleet.WithResults(results, at);
        if (updated.SameAs(Context.Fleet))
        {
            return false;
        }

        await FleetFile.SaveAsync(Context.Transport, Context.SourceDirectory, updated, ct).ConfigureAwait(false);
        return true;
    }

    private static readonly string[] HermitCrabFiles = [SpecLoader.FileName, BrewfileName, WingetConfigurationName];

    private static bool IsHermitCrabFile(string path) =>
        HermitCrabFiles.Contains(path, StringComparer.OrdinalIgnoreCase)
        || path.StartsWith(FleetFile.DirectoryName + "/", StringComparison.OrdinalIgnoreCase);

    private static SpecDiagnostic Warning(string message) => new(DiagnosticSeverity.Warning, message, null);
}

/// <summary>A workspace, or why there isn't one. <see cref="Source"/> names the file the diagnostics are about.</summary>
public sealed record WorkspaceLoad(Workspace? Workspace, IReadOnlyList<SpecDiagnostic> Diagnostics, string Source);
