using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed record SettingFixReview(Tweak? BuiltIn, bool Direct, string Check, string? Change, bool Administrator,
    string? ExpectedOutput = null)
{
    public bool Automatic => BuiltIn is { HasScript: true } && !Administrator && Change is not null;
}

/// <summary>A machine review never publishes the local plan to the repository.</summary>
public sealed partial class ProfileProvisioning
{
    private readonly ITransport _transport;
    private readonly ProfileStage _stage;
    private readonly TargetInfo _target;
    private readonly ItemCatalogResult _catalog;
    private readonly string? _lockHash;
    private (ProfileStage Stage, string Directory)? StagedSource { get; init; }

    private ProfileProvisioning(ITransport transport, TargetInfo target, AssignmentPlan plan, ProfileStage stage,
        ItemCatalogResult catalog, IReadOnlyList<string> details, string? lockHash)
    {
        _transport = transport;
        _target = target;
        Assignment = plan;
        _stage = stage;
        _catalog = catalog;
        _lockHash = lockHash;
        Details = details;
        Review = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\0', stage.Inputs().Prepend(plan.Review).Append(lockHash).Concat(details)))));
    }

    public AssignmentPlan Assignment { get; }
    public IReadOnlyList<string> Details { get; }
    public string Review { get; }
    public IReadOnlyList<string> MissingPins { get; private init; } = [];
    public bool IsFlat => Assignment.IsFlat;
    public string Source => Assignment.Source;
    public string Profile => Assignment.Selection.Profile!;
    public bool Active => Assignment.Selection.Profile == Assignment.Current.Profile &&
        Assignment.Selection.Excludes.SequenceEqual(Assignment.Current.Excludes) &&
        Assignment.Selection.Overrides == Assignment.Current.Overrides;

    public IEnumerable<string> CheckFiles(ProfileEntry entry, CatalogItem item) => _stage.CheckFiles(entry, item);

    private IEnumerable<ProfileEntry> SettingEntries(IReadOnlyList<CatalogItem> items)
    {
        var keys = items.Where(item => item.Kind == ItemKind.Setting)
            .Select(item => $"settings.{Toolchains.RuntimeCatalog.OsName(_target.Os)}.{item.Id}").ToHashSet(StringComparer.Ordinal);
        return Assignment.Selection.Preview!.Items.Where(entry => keys.Contains(entry.Key));
    }

    // A custom setting runs just its check script. A single dotfile check can evaluate every staged template.
    public Task<IReadOnlyDictionary<string, string>> CheckSourcesAsync(IReadOnlyList<CatalogItem> items, CancellationToken ct)
    {
        var scripts = SettingEntries(items).Select(entry => entry.Choice)
            .OfType<ProfileComposer.CustomSetting>().Select(setting => setting.Check);
        return _stage.CheckSourcesAsync(scripts, items.Any(item => item.Kind == ItemKind.Dotfile), ct);
    }

    public bool CanCheckWithoutReview(CatalogItem item) =>
        item.Item.Check is null && item.SetupCheck is null && item.Kind switch
        {
            ItemKind.Package or ItemKind.Toolchain or ItemKind.Manual or ItemKind.Wish or ItemKind.Font or ItemKind.Folder => true,
            ItemKind.Dotfile => !_stage.HasTemplates,
            _ => false,
        };

    // Only the restricted backend can substitute a direct preference read for a command.
    // Setup and explicit command checks still use the full stage and the original consent rules.
    public bool CanCheckOnLaunch(CatalogItem item) =>
        CanCheckWithoutReview(item) || _target.Os == TargetOs.MacOS &&
        item is { Kind: ItemKind.Setting, Item.PreferenceRead: not null, SetupCheck: null, SetupLaunch: null } &&
        _catalog.Items.Contains(item, ReferenceEqualityComparer.Instance);

    // The pane derives the same offer again from the reopened source. A handoff never carries consent.
    public string? SimpleCaskName(IReadOnlyList<string> ids)
    {
        if (!IsFlat || MissingPins.Count > 0 || _target.Os != TargetOs.MacOS ||
            ids is not [var id] || string.IsNullOrEmpty(id) || id.Contains('/') ||
            _catalog.Items.Where(i => i.Id == id).ToArray() is not [var item] || item is not
            {
                Kind: ItemKind.Package, Native: { Subtype: "cask" } native,
                Item: { Backend: PackageBackend.Brew, Stage: null, Apply: null, Recipe: null, SetupWait: false },
                SetupLaunch: null,
            } || native.Id != id || !CanCheckWithoutReview(item) ||
            _catalog.Items.Any(i => i.Native?.Id.EndsWith("/" + id, StringComparison.OrdinalIgnoreCase) == true))
        {
            return null;
        }

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Replace('-', ' '));
    }

    internal async Task<IReadOnlyList<ItemResult>> CheckBuiltInsAsync(Checker checker, CheckContext context,
        IReadOnlyList<CatalogItem> items, CancellationToken ct)
    {
        if (items.Any(item => !CanCheckOnLaunch(item)))
        {
            throw new InvalidOperationException("Review check commands before running them.");
        }
        await RequireCurrentAsync(ct).ConfigureAwait(false);
        var restricted = context with { BuiltInsOnly = true };
        var results = items.All(item => item.Kind == ItemKind.Setting)
            ? await checker.CheckAllAsync(items, restricted, ct).ConfigureAwait(false)
            : await _stage.ForBuiltIns().RunAsync(directory =>
                checker.CheckAllAsync(items, restricted with { SourceDirectory = directory }, ct), ct).ConfigureAwait(false);
        await RequireCurrentAsync(ct).ConfigureAwait(false);
        return results;
    }

    public static Task<ProfileProvisioning> ReviewAsync(ITransport transport, AssignmentPlan plan, CancellationToken ct = default) =>
        ReviewAsync(transport, plan, allowPendingPins: false, ct);

    /// <summary>Only built-in status checks may use a selection with missing pins.</summary>
    public static Task<ProfileProvisioning> ReviewForChecksAsync(ITransport transport, AssignmentPlan plan, CancellationToken ct) =>
        ReviewAsync(transport, plan, allowPendingPins: true, ct);

    private static async Task<ProfileProvisioning> ReviewAsync(ITransport transport, AssignmentPlan plan,
        bool allowPendingPins, CancellationToken ct)
    {
        if (plan.Selection.Problem is not null || plan.Selection.Profile is not { } name || plan.Selection.Preview is not { } preview)
        {
            throw new InvalidDataException(plan.Selection.Problem ?? "No active profile here. Review and save a selection with assign NAME first.");
        }

        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        IReadOnlyList<string> missing = allowPendingPins && (plan.IsFlat || target.Os == TargetOs.MacOS)
            ? await ProfileSettings.MissingPinsAsync(transport, plan.Source, preview, target.Os, ct).ConfigureAwait(false)
            : [];
        ProfileGenerationPlan Build(ProfilePreview? selection) => missing.Count > 0
            ? ProfileGeneration.PlanForChecks(plan.Source, plan.Yaml, name, target.Os, selection, missing)
            : selection is null ? ProfileGeneration.Plan(plan.Source, plan.Yaml, name, target.Os)
            : ProfileGeneration.PlanLocal(plan.Source, plan.Yaml, selection, target.Os);
        var shared = plan.IsFlat ? null : Build(null);
        var local = Build(preview);
        if (local.HasErrors)
        {
            throw new InvalidDataException(string.Join("\n", local.Diagnostics));
        }

        // A machine exception can make an otherwise conflicting selection valid. In that case
        // there is no publishable shared plan. Never use a shared payload as a fallback.
        var localOnly = shared is not null && shared.Preview.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            && shared.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).All(shared.Preview.Diagnostics.Contains);
        if (shared is { IsCurrent: false } && !localOnly)
        {
            var changed = shared.Files.Where(f => f.Changed).Select(f => (f.Remove ? "Retire " : "Update ") + f.Path);
            throw new InvalidDataException($"Review generate {name} for {target.Os} and save current outputs before assignment or setup.\n" +
                string.Join("\n", shared.Diagnostics.Select(d => d.ToString()).Concat(changed)));
        }

        var stage = new ProfileStage(transport, target, plan.Source);
        await stage.CheckFleetAsync(ct).ConfigureAwait(false);
        if (Library.Updates.LibraryUpdater.Shared is { } updates && local.Spec.Items.Any(i => i.Recipe is not null))
        {
            await updates.FindMissingAsync(local.Spec.Items, ct).ConfigureAwait(false);
        }
        var catalog = ItemCatalog.Build(local.Spec, local.Sources, plan.IsFlat ? null : name, target.Os);
        var details = plan.Describe().ToList();
        if (missing.Count > 0)
        {
            details.Add($"Built-in checks only · missing pins for {string.Join(", ", missing)}");
        }
        if (localOnly)
        {
            details.Add("Using only the local selection. Shared conflicts remain unresolved.");
        }
        details.AddRange(local.Diagnostics.Concat(catalog.Diagnostics).Select(d => d.ToString()));
        details.Add($"{(plan.IsFlat ? "Flat source" : $"Generation · {name}")} · {target.Os} · {catalog.Items.Count} resolved items");
        foreach (var item in catalog.Items.OrderBy(i => i.Kind == ItemKind.Toolchain ? 0 : i.Item.Stage ?? int.MaxValue))
        {
            var s = item.Item;
            var when = s.Kind == ItemKind.Toolchain ? "Toolchain" : s.Stage is int n ? $"Stage {n}" : "Final";
            details.Add($"{when} · {s.Id} · {s.Kind} {s.Path} {s.Note}".TrimEnd());
            if (s.Check is { } check)
            {
                details.Add($"  Check: {check}");
            }
            if (item.SetupCheck is { } setup)
            {
                details.Add($"  Setup check: {setup}");
            }
            if (item.SetupLaunch is { } launch)
            {
                details.Add($"  Launch: {launch}");
            }
            if (s.Apply is { } apply)
            {
                details.Add($"  Apply: {apply}");
            }
        }

        foreach (var (path, text) in local.Scripts)
        {
            details.Add($"{path}\n{text}");
        }

        foreach (var (path, destination) in local.Assets)
        {
            await stage.AddAssetAsync(path, destination, ct).ConfigureAwait(false);
        }

        // Only selected inputs enter this disposable source. Don't import any hand-written
        // ignore rules (including executable templates), hooks or other profiles' scripts.
        var files = local.Files.Where(f => !f.Remove).ToDictionary(f => f.Path, f => f.Content, StringComparer.Ordinal);
        foreach (var (path, content) in files)
        {
            if (path == ".chezmoiignore")
            {
                continue;
            }

            // Fixer identifies package installers by their contents. In this one-profile
            // source use the actual payload at the normal script path instead of the dispatcher.
            var script = local.OutputDirectory + "/scripts/" + Path.GetFileName(path);
            var text = path.StartsWith(".chezmoiscripts/", StringComparison.Ordinal)
                ? files.GetValueOrDefault(script) ?? throw new InvalidDataException($"Missing script payload for {path}.")
                : content;
            stage.AddText(path, text);
        }

        stage.AddText(".chezmoiignore", "fonts\nfonts/**\nfleet/**\nhermitcrab.yaml\nhermitcrab.lock.json\n.hermitcrab\n.hermitcrab/**\n");
        return new(transport, target, plan, stage, catalog, details, local.Snapshot.GetValueOrDefault(ProfileSettings.FileName))
            { MissingPins = missing };
    }

    /// <summary>Reopen only the reviewed composition. Never fall through to legacy native discovery.</summary>
    public static async Task<Workspace> OpenReviewedAsync(ITransport transport, string source, string review,
        IReadOnlyList<string>? ids = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(review))
        {
            throw new InvalidDataException("Review the source first.");
        }

        var assignment = await MachineAssignment.PlanAsync(transport, source, ct: ct).ConfigureAwait(false);
        var current = await ReviewAsync(transport, assignment, ct).ConfigureAwait(false);
        if (!current.Active || current.Review != review)
        {
            throw new InvalidDataException("The source or machine selection changed. Review it again.");
        }
        var workspace = await current.LoadAsync(ct).ConfigureAwait(false);
        if (ids is not null)
        {
            var editor = await Workspace.LoadForEditingAsync(transport, source, assignment.Yaml, workspace.Profile, ct).ConfigureAwait(false);
            if (editor.Workspace is not { } snapshot || !snapshot.CoversFix(workspace.Items, ids))
            {
                throw new InvalidDataException("Select complete, unambiguous items from the reviewed source.");
            }
        }
        return workspace;
    }

    public async Task SaveAsync(string review, CancellationToken ct = default)
    {
        RequireAllPins();
        if (Review != review)
        {
            throw new InvalidDataException("Review the current assignment before saving.");
        }
        await RequireCurrentAsync(ct).ConfigureAwait(false);
        await MachineAssignment.SaveAsync(_transport, Assignment, Assignment.Review, ct).ConfigureAwait(false);
    }

    public async Task RequireCurrentAsync(CancellationToken ct = default)
    {
        var selection = Assignment.Selection;
        var latest = await MachineAssignment.PlanAsync(_transport, Source, Profile, selection.Excludes, selection.Overrides, ct).ConfigureAwait(false);
        if (latest.Review != Assignment.Review ||
            (await ReviewAsync(_transport, latest, MissingPins.Count > 0, ct).ConfigureAwait(false)).Review != Review)
        {
            throw new InvalidDataException("Machine selection or reviewed inputs changed. Refresh the profile and check again.");
        }
        if (StagedSource is { } staged)
        {
            await staged.Stage.VerifyAsync(staged.Directory, ct).ConfigureAwait(false);
        }
    }

    public async Task<Workspace> LoadAsync(CancellationToken ct)
    {
        if (!Active)
        {
            throw new InvalidDataException("Save this selection before checking it.");
        }

        var fleet = await FleetFile.LoadAsync(_transport, Source, ct).ConfigureAwait(false);
        if (fleet.State is null || fleet.Diagnostics.Count > 0)
        {
            throw new InvalidDataException($"{fleet.Source}: {string.Join(" ", fleet.Diagnostics)}");
        }

        var context = new CheckContext(_transport, _target, Source, fleet.State) { Profile = IsFlat ? null : Profile };
        return new Workspace(context, _catalog.Items, _catalog.Diagnostics)
        {
            Composition = this, CompositionYaml = Assignment.Yaml,
            RepoProfiles = IsFlat ? [] : [.. Assignment.Selection.Preview!.Profiles.Keys],
        };
    }

    private ProfileEntry SettingEntry(CatalogItem item)
    {
        RequireAllPins();
        if (item.Kind != ItemKind.Setting || !_catalog.Items.Contains(item, ReferenceEqualityComparer.Instance))
        {
            throw new InvalidDataException("Select a setting from the reviewed source.");
        }
        return SettingEntries([item]).Single();
    }

    private static bool IsOverride(ProfileEntry entry) => entry.Override is not null && !entry.IsDirect;

    private bool CanReadSettingDirectly(CatalogItem item, ProfileEntry entry) =>
        !IsOverride(entry) && CanCheckOnLaunch(item);

    public async Task<SettingFixReview> ReviewSettingFixAsync(CatalogItem item, CancellationToken ct = default)
    {
        var entry = SettingEntry(item);
        var spec = item.Item;
        var direct = CanReadSettingDirectly(item, entry);
        var read = direct ? spec.PreferenceRead : null;
        var check = read is not null
            ? $"/usr/bin/defaults read {read.Domain} {read.Key}"
            : spec.Check!;
        if (entry.Choice is ProfileComposer.CustomSetting custom)
        {
            var sources = await _stage.CheckSourcesAsync([custom.Check], false, ct).ConfigureAwait(false);
            check += $"\n{sources[custom.Check]}";
        }
        var change = spec.Apply is { } apply ? $"{apply}\n{_stage.Script(apply)}" : null;
        var known = IsOverride(entry) || spec.Stage.HasValue ? null : spec.BuiltInSetting;
        return new(known, direct, check, change, MachineSetting.Matches(spec, _target.Os), read?.Expected);
    }

    public Task<T> InSettingSourceAsync<T>(Workspace workspace, CatalogItem item, Func<Workspace, Task<T>> run,
        CancellationToken ct = default)
    {
        if (workspace.Composition != this || workspace.IsStaged)
        {
            throw new InvalidOperationException("Open the reviewed source before fixing a setting.");
        }
        var stage = _stage.ForSetting(item.Item.Apply, SettingEntry(item).Choice as ProfileComposer.CustomSetting);
        return InSourceAsync(workspace, run, ct, stage);
    }

    internal async Task<T> InSourceAsync<T>(Workspace workspace, Func<Workspace, Task<T>> run, CancellationToken ct,
        ProfileStage? selected = null)
    {
        RequireAllPins();
        await RequireCurrentAsync(ct).ConfigureAwait(false);
        var stage = selected ?? _stage;
        return await stage.RunAsync(directory =>
        {
            // Each concurrent check owns a different private stage. Bind verification to this one only.
            var bound = new ProfileProvisioning(_transport, _target, Assignment, _stage, _catalog, Details, _lockHash) { StagedSource = (stage, directory) };
            var staged = new Workspace(workspace.Context with { SourceDirectory = directory }, workspace.Items, workspace.Diagnostics)
            {
                Composition = bound, CompositionYaml = Assignment.Yaml, RepoProfiles = workspace.RepoProfiles, IsStaged = true,
            };
            return run(staged);
        }, ct).ConfigureAwait(false);
    }

    public async Task<Fix.FixOutcome> InstallPackagesAsync(Workspace workspace, IReadOnlyList<ItemResult> selected,
        bool terminal, CancellationToken ct = default)
    {
        if (workspace.Composition != this || !workspace.IsStaged ||
            selected.Any(row => row.Item.Kind != ItemKind.Package || row.Item.Item.Stage.HasValue ||
                row.NeedsPerson is not null || !workspace.Items.Contains(row.Item)))
        {
            throw new InvalidOperationException("Use a reviewed selection of unstaged packages.");
        }
        await RequireCurrentAsync(ct).ConfigureAwait(false);
        return await PackageStage.InstallAsync(workspace.Context, selected.Where(row => row.State.IsFixable()), terminal, ct).ConfigureAwait(false);
    }

    internal async Task SaveFleetAsync(FleetState previous, FleetState updated, CancellationToken ct)
    {
        RequireAllPins();
        await RequireCurrentAsync(ct).ConfigureAwait(false);
        await _stage.CheckFleetAsync(ct).ConfigureAwait(false);
        var disk = await FleetFile.LoadAsync(_transport, Source, ct).ConfigureAwait(false);
        if (disk.Diagnostics.Count != 0 || disk.State is null || disk.State.CheckedAt != previous.CheckedAt || !disk.State.SameAs(previous))
        {
            throw new IOException($"Concurrent change or invalid state in {disk.Source}. Refresh before saving.");
        }
        await FleetFile.SaveAsync(_transport, Source, updated, ct).ConfigureAwait(false);
    }

    private void RequireAllPins()
    {
        if (MissingPins.Count > 0)
        {
            throw new InvalidOperationException("Review settings pins first.");
        }
    }

    // Neither can be run by the generated scripts. Keep them visible as separate work.
    private static bool HasNoBulkAction(ItemResult row) => row.Item.Item is
        { Kind: ItemKind.Setting, Apply: null } or { Kind: ItemKind.Folder, Folder: Folders.WindowsFolders.Dropbox };

    public static string? Blocked(MachineSetupPlan plan)
    {
        if (plan.LocalChangesProblem is { } failed)
        {
            return $"Could not verify local changes: {failed}";
        }

        foreach (var row in plan.Before)
        {
            if (HasNoBulkAction(row))
            {
                continue;
            }
            if (row.NeedsPerson is not null || row.State == ItemState.CantCheckHere ||
                row.State == ItemState.CheckFailed && !row.ManagerMissing)
            {
                return $"{row.Id}: {row.Summary} Resolve this before applying.";
            }
        }
        if (plan.Fix.Refused.FirstOrDefault(r => !HasNoBulkAction(r)) is { } refused)
        {
            return $"{refused.Id}: {refused.Summary}";
        }
        return null;
    }
}
