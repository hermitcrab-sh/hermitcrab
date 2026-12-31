using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Setup;

public sealed partial class ProfileProvisioning
{
    // Only an in-process decision on the exact reviewed setting can use this path.
    public async Task<(ItemResult Result, FixOutcome? Outcome)> FixBuiltInSettingAsync(Workspace runtime,
        CatalogItem item, SettingFixReview approved, Action requireSelection, Action requireBackends)
    {
        var current = await ReviewSettingFixAsync(item).ConfigureAwait(false);
        if (!current.Automatic || current != approved)
        {
            throw new InvalidOperationException("The setting changed. Review the fix again.");
        }

        requireSelection();
        requireBackends();
        return await InSettingSourceAsync<(ItemResult, FixOutcome?)>(runtime, item, async staged =>
        {
            var source = staged.Composition!;
            async Task<ItemResult> CheckAsync()
            {
                requireBackends();
                if (current.Direct)
                {
                    return (await staged.CheckBuiltInsAsync([item], CancellationToken.None).ConfigureAwait(false)).Single();
                }
                await source.RequireCurrentAsync().ConfigureAwait(false);
                var results = await Checker.Default().CheckAllAsync([item], staged.Context).ConfigureAwait(false);
                await source.RequireCurrentAsync().ConfigureAwait(false);
                return results.Single();
            }

            requireSelection();
            var before = await CheckAsync().ConfigureAwait(false);
            if (!before.State.IsFixable() || before.NeedsPerson is not null)
            {
                return (before, null);
            }

            requireSelection();
            requireBackends();
            var fixer = new Fixer();
            var plan = await fixer.PlanAsync([before], staged.Context).ConfigureAwait(false);
            if (plan.Refused.Count > 0 || plan.Actions is not [{ Items: [var target] }] || target != item)
            {
                throw new InvalidOperationException(plan.Refused.FirstOrDefault()?.Summary ?? "Cannot isolate this setting.");
            }
            await source.RequireCurrentAsync().ConfigureAwait(false);
            requireSelection();
            requireBackends();
            var outcome = await fixer.ApplyAsync(plan, staged.Context).ConfigureAwait(false);
            try
            {
                return (await CheckAsync().ConfigureAwait(false), outcome);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (new ItemResult(item, ItemState.CheckFailed, ToolText.Line(ex.Message)), outcome);
            }
        }).ConfigureAwait(false);
    }
}
