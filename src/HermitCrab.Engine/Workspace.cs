using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine;

/// <summary>
/// One machine and its spec repo, loaded and ready to check: the spec, the catalog merged from the native
/// files, and this machine's fleet state. This is what the CLI and the TUI start from.
///
/// <para>It lives as long as a TUI session, so its fleet state stays current: every write (a check's results,
/// a manual tick) updates <see cref="Context"/>, and writes happen one at a time, so a tick and a check finishing
/// together can't overwrite each other's change to the fleet file.</para>
/// </summary>
public sealed class Workspace
{
    private readonly SemaphoreSlim _fleetGate = new(1, 1);
    private readonly SemaphoreSlim _fixGate = new(1, 1);

    /// <param name="context">What checks and fixes run against.</param>
    /// <param name="items">Every item, from the spec and the native files.</param>
    /// <param name="diagnostics">Warnings from loading: spec warnings, items no native file lists, a native file
    /// that couldn't be read. Errors stop the load, so a loaded workspace has none.</param>
    /// <param name="revision">The spec repo's branch and commit, when it's a git repo.</param>
    /// <param name="checker">The checker <see cref="CheckAsync"/> uses; <see cref="Checker.Default"/> when null.
    /// Tests pass one with scripted backends.</param>
    public Workspace(
        CheckContext context,
        IReadOnlyList<CatalogItem> items,
        IReadOnlyList<SpecDiagnostic> diagnostics,
        SourceRevision? revision = null,
        Checker? checker = null)
    {
        Context = context;
        Items = items;
        Diagnostics = diagnostics;
        Revision = revision;
        _checker = checker ?? Checker.Default();
    }

    private readonly Checker _checker;

    /// <summary>The spec repo's <c>branch@sha</c>, as of loading; null when it isn't a git repo.</summary>
    public SourceRevision? Revision { get; }

    /// <summary>What checks and fixes run against, including this machine's fleet state as last written.</summary>
    public CheckContext Context { get; private set; }

    /// <summary>One item per app: what the status screen lists, checks and records. Another OS's package the Brewfile
    /// links to this OS's isn't one of them; it's that item's <see cref="CatalogItem.Linked"/>.</summary>
    public IReadOnlyList<CatalogItem> Items { get; }

    /// <summary><see cref="Items"/> and the packages linked to them: everything the repo's files list, for what asks
    /// whether the repo has something (a package already listed, an id the spec has).</summary>
    public IReadOnlyList<CatalogItem> AllItems => _all ??= [.. Items, .. Items.Select(i => i.Linked).OfType<CatalogItem>()];

    private IReadOnlyList<CatalogItem>? _all;

    public IReadOnlyList<SpecDiagnostic> Diagnostics { get; }

    /// <summary>This machine's profile, from the saved assignment; null when it has none.</summary>
    public string? Profile => Context.Profile;

    public ProfileProvisioning? Composition { get; init; }
    internal bool IsStaged { get; init; }

    public Task<T> InSourceAsync<T>(Func<Workspace, Task<T>> action, CancellationToken ct = default) =>
        Composition is not null && !IsStaged ? Composition.InSourceAsync(this, action, ct) : action(this);

    /// <summary>The profiles declared in the source.</summary>
    public IReadOnlyList<string> RepoProfiles { get; init; } = [];

    /// <summary>The repo has profiles, or this machine has one: whether a profile is worth showing.</summary>
    public bool HasProfiles => RepoProfiles.Count > 0 || Profile is not null || Items.Any(i => i.Item.Profiles.Count > 0);

    public const string BrewfileName = "Brewfile";
    public const string WingetConfigurationName = "configuration.dsc.yaml";

    /// <summary>Load the assigned profile without running any item checks. An implicit source asks chezmoi for its path.</summary>
    public static async Task<WorkspaceLoad> LoadAsync(ITransport transport, string? sourceDirectory = null, CancellationToken ct = default)
    {
        var target = transport is LocalTransport ? null : await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (sourceDirectory is null)
        {
            var executables = target is null
                ? ToolLocator.Chezmoi(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
                : ToolLocator.Chezmoi(target);
            var found = await ToolLocator.RunAsync(transport, executables,
                exe => new CommandRequest(exe, ["--no-tty", "source-path"]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
            if (!found.Ok || found.Stdout.Trim() is not { Length: > 0 } path)
            {
                return Failed($"Couldn't find the spec repo: {(found.Failure == CliFailure.NotStarted ? "chezmoi isn't installed." : BackendResults.FirstLine(found.Message("chezmoi source-path gave no answer.")))} Pass --source to name it.")
                    with { ChezmoiNotFound = found.Failure == CliFailure.NotStarted };
            }

            sourceDirectory = path;
        }

        var specPath = target is null ? Path.Combine(sourceDirectory, SpecLoader.FileName) : BackendResults.Combine(sourceDirectory, SpecLoader.FileName, target);
        try
        {
            var assignment = await MachineAssignment.PlanAsync(transport, sourceDirectory, ct: ct).ConfigureAwait(false);
            var reviewed = await ProfileProvisioning.ReviewAsync(transport, assignment, ct).ConfigureAwait(false);
            var active = await reviewed.LoadAsync(ct).ConfigureAwait(false);
            return new WorkspaceLoad(active, active.Diagnostics, specPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return Failed(ToolText.Clean(ex.Message)) with { Source = specPath };
        }

        WorkspaceLoad Failed(string message) =>
            new(null, [new SpecDiagnostic(DiagnosticSeverity.Error, message, null)], sourceDirectory ?? "");
    }

    /// <summary>Record a check's results in this machine's fleet file, unless only the timestamp would change —
    /// so checking repeatedly doesn't leave a commit's worth of noise each time. Returns whether it wrote.</summary>
    public Task<bool> RecordAsync(IEnumerable<ItemResult> results, DateTimeOffset at, CancellationToken ct = default) =>
        UpdateFleetAsync(fleet => fleet.WithResults(results, at), ct);

    /// <summary>Tick a manual step or wish as done on this machine, today, and save the fleet file.</summary>
    public Task<bool> TickAsync(string id, DateOnly on, CancellationToken ct = default)
    {
        RequireManual(id);
        return UpdateFleetAsync(fleet => fleet.Tick(id, on), ct);
    }

    /// <summary>Clear a manual step's or wish's tick on this machine, and save the fleet file.</summary>
    public Task<bool> UntickAsync(string id, CancellationToken ct = default)
    {
        RequireManual(id);
        return UpdateFleetAsync(fleet => fleet.Untick(id), ct);
    }

    /// <summary>Leave a package that isn't in the setup out of "not in setup" on this machine, or bring it back
    /// (<paramref name="leave"/> false), and save the fleet file. <paramref name="key"/> is <c>NotInSetup.KeyOf</c>'s.</summary>
    public Task<bool> SetLeftOutAsync(string key, bool leave, CancellationToken ct = default) =>
        UpdateFleetAsync(fleet => leave ? fleet.LeaveOut(key) : fleet.BringBack(key), ct);

    /// <summary>Say which tools are turned off (Settings › Backends). Later checks and fixes honour it; recheck the
    /// items it changes to show them.</summary>
    public async Task SetDisabledBackendsAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        await _fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Context = Context with { DisabledBackends = names.ToHashSet(StringComparer.OrdinalIgnoreCase) };
        }
        finally
        {
            _fleetGate.Release();
        }
    }

    /// <summary>Commit this machine's fleet file to the spec repo, and only that file: anything else staged stays
    /// staged. Never pushes. A failure is reported rather than thrown, because the file is saved either way.</summary>
    public async Task<FleetCommit> CommitFleetAsync(string message, CancellationToken ct = default)
    {
        var file = FleetFile.RepoPath(FleetFile.NormalizeHost(Context.Target.Hostname));
        await _fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var added = await GitAsync(["add", "--", file], ct).ConfigureAwait(false);
            if (!added.Ok)
            {
                return new FleetCommit(false, BackendResults.FirstLine(added.Message("git add failed.")));
            }

            var status = await GitAsync(["status", "--porcelain", "--", file], ct).ConfigureAwait(false);
            if (status.Ok && status.Stdout.Trim().Length == 0)
            {
                return new FleetCommit(false, null);   // already committed as it stands
            }

            var committed = await GitAsync(["commit", "-m", message, "--only", "--", file], ct).ConfigureAwait(false);
            return committed.Ok
                ? new FleetCommit(true, null)
                : new FleetCommit(false, BackendResults.FirstLine(committed.Message("git commit failed.")));
        }
        finally
        {
            _fleetGate.Release();
        }
    }

    private Task<CliResult> GitAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
        Context.Transport.RunAsync(
            new CommandRequest("git", ["-C", Context.SourceDirectory, .. arguments]) { Timeout = TimeSpan.FromSeconds(30) }, ct);

    /// <summary>Check <paramref name="items"/> (all of them when null) against this workspace as it is now,
    /// streaming results as they arrive. "As it is now" matters: a manual step ticked a moment ago rechecks as
    /// ok, because the check reads the current fleet state, not the one loaded at startup.</summary>
    public IAsyncEnumerable<ItemResult> CheckAsync(IEnumerable<CatalogItem>? items = null, CancellationToken ct = default) =>
        Composition is not null && !IsStaged ? CheckProfileAsync(items, ct) : _checker.CheckAsync(items?.ToList() ?? Items, Context, ct);

    private async IAsyncEnumerable<ItemResult> CheckProfileAsync(IEnumerable<CatalogItem>? items,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var checkedItems = await InSourceAsync(w => _checker.CheckAllAsync(items?.ToList() ?? Items, w.Context, ct), ct).ConfigureAwait(false);
        await Composition!.RequireCurrentAsync(ct).ConfigureAwait(false);
        foreach (var item in checkedItems)
        {
            yield return item;
        }
    }

    /// <summary>
    /// Apply a fix plan, one fix at a time: a second fix asked for while one runs waits for it, because two
    /// <c>chezmoi apply</c> runs must never overlap (they share chezmoi's state file and the user's dotfiles).
    /// <paramref name="onOutputLine"/> gets every line chezmoi and its scripts print, as they print it.
    /// </summary>
    public async Task<FixOutcome> ApplyFixAsync(FixPlan plan, Action<string>? onOutputLine = null, CancellationToken ct = default)
    {
        if (Composition is not null)
        {
            return new FixOutcome(false, "Review and apply fixes from the active profile setup.", "");
        }

        await _fixGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await new Fixer().ApplyAsync(plan, Context, onOutputLine, ct).ConfigureAwait(false);
        }
        finally
        {
            _fixGate.Release();
        }
    }

    /// <summary>The item's last recorded result and when, from the fleet file: what a "can't check here" item
    /// shows as its last local result.</summary>
    public (ItemState State, DateTimeOffset? At)? LastResult(string id) => Context.Fleet.LastResult(id);

    // Read, change and write the fleet file as one step, and keep Context in step with what's on disk.
    private async Task<bool> UpdateFleetAsync(Func<FleetState, FleetState> change, CancellationToken ct)
    {
        await _fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = Context.Fleet;
            var updated = change(current);
            if (updated.SameAs(current))
            {
                // No save will run its freshness check. Stale results must still stay off screen.
                if (Composition is { } active)
                {
                    await active.RequireCurrentAsync(ct).ConfigureAwait(false);
                }
                return false;
            }

            if (Composition is { } profile)
            {
                await profile.SaveFleetAsync(current, updated, ct).ConfigureAwait(false);
            }
            else
            {
                await FleetFile.SaveAsync(Context.Transport, Context.SourceDirectory, updated, ct).ConfigureAwait(false);
            }
            Context = Context with { Fleet = updated };
            return true;
        }
        finally
        {
            _fleetGate.Release();
        }
    }

    private void RequireManual(string id)
    {
        if (!Items.Any(i => i.Id == id && i.Kind is ItemKind.Manual or ItemKind.Wish))
        {
            throw new InvalidOperationException($"`{id}` isn't a manual step or wish, so it can't be ticked.");
        }
    }
}

/// <summary>A workspace, or why there isn't one. <see cref="Source"/> names the file the diagnostics are about.</summary>
public sealed record WorkspaceLoad(Workspace? Workspace, IReadOnlyList<SpecDiagnostic> Diagnostics, string Source)
{
    /// <summary>It failed because chezmoi couldn't be started to say where the spec repo is.</summary>
    public bool ChezmoiNotFound { get; init; }
}

/// <summary>What committing the fleet file did.</summary>
/// <param name="Committed">A commit was made. False with no <paramref name="Problem"/> means there was nothing to commit.</param>
/// <param name="Problem">Why it couldn't be committed, in git's words.</param>
public sealed record FleetCommit(bool Committed, string? Problem);

/// <summary>Where the spec repo is in git: what the status bar shows as <c>main@4f2a1c</c>.</summary>
/// <param name="Branch">The checked-out branch; null when HEAD is detached.</param>
/// <param name="Sha">The short commit id.</param>
public sealed record SourceRevision(string? Branch, string Sha)
{
    /// <inheritdoc/>
    public override string ToString() => Branch is null ? Sha : $"{Branch}@{Sha}";

    /// <summary>Ask git, through the transport; null when the directory isn't a git repo or git isn't there.</summary>
    public static async Task<SourceRevision?> ReadAsync(ITransport transport, string directory, CancellationToken ct = default)
    {
        var sha = await transport.RunAsync(
            new CommandRequest("git", ["-C", directory, "rev-parse", "--short", "HEAD"]) { Timeout = TimeSpan.FromSeconds(10) }, ct).ConfigureAwait(false);
        if (!sha.Ok || sha.Stdout.Trim() is not { Length: > 0 } id)
        {
            return null;
        }

        var branch = await transport.RunAsync(
            new CommandRequest("git", ["-C", directory, "branch", "--show-current"]) { Timeout = TimeSpan.FromSeconds(10) }, ct).ConfigureAwait(false);
        return new SourceRevision(branch.Ok && branch.Stdout.Trim() is { Length: > 0 } name ? name : null, id);
    }
}
