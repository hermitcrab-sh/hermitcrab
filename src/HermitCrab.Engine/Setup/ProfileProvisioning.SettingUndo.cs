using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed class SavedSettingReview
{
    internal SavedSettingReview(SettingFixReview setting, TargetInfo target, string snapshot, UndoPlan plan)
    {
        Setting = setting;
        Target = target;
        Snapshot = snapshot;
        Plan = plan;
    }

    public SettingFixReview Setting { get; }
    public UndoPlan Plan { get; }
    internal TargetInfo Target { get; }
    internal string Snapshot { get; }
}

public sealed partial class ProfileProvisioning
{
    public async Task<(bool Eligible, SavedSettingReview? Saved)> ReviewSettingUndoAsync(CatalogItem item)
    {
        if (MissingPins.Count != 0 || item.Item.BuiltInSetting?.Undo is not { } undo ||
            Applicability.CantCheckHere(item, _target, Profile) is not null)
        {
            return (false, null);
        }
        var setting = await ReviewSettingFixAsync(item).ConfigureAwait(false);
        if (!setting.Automatic || setting.BuiltIn?.Undo != undo)
        {
            return (false, null);
        }
        var file = SettingUndo.SavedFile(undo, _target);
        if (await _transport.GetPathKindAsync(SettingUndo.Folder(_target)).ConfigureAwait(false) != PathKind.Directory ||
            await _transport.GetPathKindAsync(file).ConfigureAwait(false) != PathKind.File)
        {
            return (true, null);
        }
        var saved = await _transport.ReadFileAsync(file).ConfigureAwait(false);
        return saved is not null && SettingUndo.SavedPlan(item.Id, undo, _target, saved) is { CanRun: true } plan
            ? (true, new SavedSettingReview(setting, _target, saved, plan)) : (true, null);
    }

    // An interrupted rename and a live writer's claim look identical. Report paths only, never adopt a claim.
    public async Task<IReadOnlyList<string>> PendingSettingFilesAsync(CatalogItem item)
    {
        if (item.Item.BuiltInSetting?.Undo is not { } undo || !(await ReviewSettingFixAsync(item).ConfigureAwait(false)).Automatic)
        {
            return [];
        }
        var folder = SettingUndo.Folder(_target);
        if (await _transport.GetPathKindAsync(folder).ConfigureAwait(false) != PathKind.Directory)
        {
            return [];
        }
        var file = SettingUndo.SavedFile(undo, _target);
        var prefix = file[(folder.Length + 1)..] + ".";
        const string suffix = ".pending";
        List<string> pending = [];
        foreach (var name in await _transport.ListDirectoryAsync(folder).ConfigureAwait(false) ?? [])
        {
            if (name.Length == prefix.Length + 32 + suffix.Length && name.StartsWith(prefix, StringComparison.Ordinal) &&
                name.EndsWith(suffix, StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _))
            {
                var path = BackendResults.Combine(folder, name, _target);
                if (await _transport.GetPathKindAsync(path).ConfigureAwait(false) == PathKind.File)
                {
                    pending.Add(path);
                }
            }
        }
        return pending;
    }

    public Task<(ItemResult Result, UndoOutcome Outcome)> UndoBuiltInSettingAsync(Workspace runtime,
        CatalogItem item, SavedSettingReview approved, Func<Task> requireSelection, Func<Task> requireBackends) =>
        InSettingSourceAsync(runtime, item, async staged =>
        {
            var source = staged.Composition!;
            await requireSelection().ConfigureAwait(false);
            // Rebuild the commands, never execute a plan supplied by the caller.
            var (_, current) = await source.ReviewSettingUndoAsync(item).ConfigureAwait(false);
            if (current is null || current.Setting != approved.Setting || current.Target != approved.Target ||
                current.Plan.ItemId != approved.Plan.ItemId || current.Snapshot != approved.Snapshot)
            {
                throw new InvalidOperationException("The setting or saved original changed. Review Undo again.");
            }
            await source.RequireCurrentAsync().ConfigureAwait(false);
            await requireSelection().ConfigureAwait(false);
            var outcome = await Undoer.RunCoreAsync(_transport, current.Plan, true, CancellationToken.None, current)
                .ConfigureAwait(false);
            try
            {
                await requireBackends().ConfigureAwait(false);
                await source.RequireCurrentAsync().ConfigureAwait(false);
                return (await source.CheckSettingAsync(staged, item).ConfigureAwait(false), outcome);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (new ItemResult(item, ItemState.CheckFailed, ToolText.Line(ex.Message)), outcome);
            }
        });
}
