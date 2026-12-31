using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Setup;

public sealed partial class ProfileProvisioning
{
    private void RequireSettingStage(Workspace staged, CatalogItem item)
    {
        if (!staged.IsStaged || staged.Composition != this || item.Kind != Spec.ItemKind.Setting ||
            !_catalog.Items.Contains(item, ReferenceEqualityComparer.Instance))
        {
            throw new InvalidOperationException("Use the staged setting from the reviewed source.");
        }
    }

    public async Task<ItemResult> CheckSettingAsync(Workspace staged, CatalogItem item)
    {
        RequireSettingStage(staged, item);
        if (CanReadSettingDirectly(item, SettingEntry(item)))
        {
            return (await staged.CheckBuiltInsAsync([item], CancellationToken.None).ConfigureAwait(false)).Single();
        }
        await RequireCurrentAsync().ConfigureAwait(false);
        var results = await Checker.Default().CheckAllAsync([item], staged.Context).ConfigureAwait(false);
        await RequireCurrentAsync().ConfigureAwait(false);
        return results.Single();
    }

    public async Task<(FixPlan? Plan, string? Refusal)> PlanSettingFixAsync(Workspace staged, ItemResult before)
    {
        RequireSettingStage(staged, before.Item);
        if (before.NeedsPerson is not null || before.Item.Item.Stage.HasValue || before.Item.Item.Apply is null)
        {
            return (null, "Review this setting in setup.");
        }
        var plan = await new Fixer().PlanAsync([before], staged.Context).ConfigureAwait(false);
        if (plan.Refused.Count > 0 || plan.Actions is not [{ Items: [var target] }] || target != before.Item)
        {
            return (null, ToolText.Line(plan.Refused.FirstOrDefault()?.Summary ?? "Cannot isolate this setting."));
        }
        return (plan, null);
    }

    // Only an in-process decision on the exact reviewed setting can use this path.
    public async Task<(ItemResult Result, FixOutcome? Outcome)> FixBuiltInSettingAsync(Workspace runtime,
        CatalogItem item, SettingFixReview approved, Func<Task> requireSelection, Func<Task> requireBackends)
    {
        var current = await ReviewSettingFixAsync(item).ConfigureAwait(false);
        if (!current.Automatic || current != approved)
        {
            throw new InvalidOperationException("The setting changed. Review the fix again.");
        }

        await requireSelection().ConfigureAwait(false);
        return await InSettingSourceAsync<(ItemResult, FixOutcome?)>(runtime, item, async staged =>
        {
            var source = staged.Composition!;
            await requireSelection().ConfigureAwait(false);
            var before = await source.CheckSettingAsync(staged, item).ConfigureAwait(false);
            if (!before.State.IsFixable() || before.NeedsPerson is not null)
            {
                return (before, null);
            }

            await requireSelection().ConfigureAwait(false);
            var (plan, refusal) = await source.PlanSettingFixAsync(staged, before).ConfigureAwait(false);
            if (plan is null)
            {
                throw new InvalidOperationException(refusal);
            }
            await source.RequireCurrentAsync().ConfigureAwait(false);
            await requireSelection().ConfigureAwait(false);
            var outcome = await new Fixer().ApplyAsync(plan, staged.Context).ConfigureAwait(false);
            try
            {
                await requireBackends().ConfigureAwait(false);
                return (await source.CheckSettingAsync(staged, item).ConfigureAwait(false), outcome);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (new ItemResult(item, ItemState.CheckFailed, ToolText.Line(ex.Message)), outcome);
            }
        }).ConfigureAwait(false);
    }
}
