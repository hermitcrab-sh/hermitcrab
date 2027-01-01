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
