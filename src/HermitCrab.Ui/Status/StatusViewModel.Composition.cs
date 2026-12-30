using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Ui.Status;

public sealed partial class StatusViewModel
{
    internal Func<IReadOnlyList<ItemViewModel>, bool, CancellationToken, Task>? ReviewChecks { get; set; }

    internal async Task<Workspace> LoadRuntimeAsync(string? review, CancellationToken ct)
    {
        var context = Workspace.Context;
        var source = context.SourceDirectory;
        if (Workspace.CompositionIsFresh ||
            await ProfileEditor.ReadSourceAsync(context.Transport, source, context.Target.Os, ct) != Workspace.CompositionYaml)
        {
            throw new InvalidOperationException("Save or reload the configuration before checking.");
        }

        var load = await Engine.Workspace.LoadAsync(context.Transport, source, ct, allowComposition: true);
        if (load.Workspace is not { Composition: { Active: true } active } runtime)
        {
            throw new InvalidOperationException(load.Diagnostics.FirstOrDefault()?.Message ?? "Review the active selection first.");
        }

        if (!MatchesPreview(Workspace, runtime) || review is not null && active.Review != review)
        {
            throw new InvalidOperationException("The active configuration differs from this preview. Review the selection again.");
        }
        await runtime.SetDisabledBackendsAsync(context.DisabledBackends, ct);
        return runtime;
    }

    // The setup host reopens the source without the editor's switches. Check the
    // reviewed items before handing over, even when a previous check reported Missing.
    internal static string? ApplyBlockReason(IReadOnlySet<string> disabled, IEnumerable<CatalogItem> items)
    {
        var blocked = disabled.Contains(BackendSwitches.Chezmoi) ? BackendSwitches.Chezmoi
            : items.Select(BackendSwitches.NameFor).FirstOrDefault(name => name is not null && disabled.Contains(name));
        return blocked is null ? null : $"Turn on {blocked} in Settings › Backends before applying changes.";
    }

    internal static bool MatchesPreview(Workspace preview, Workspace runtime) =>
        runtime.Context.SourceDirectory == preview.Context.SourceDirectory && runtime.Profile == preview.Profile &&
        runtime.CompositionYaml == preview.CompositionYaml;

    internal sealed record CheckSelection(IReadOnlyList<CatalogItem> Items,
        IReadOnlyDictionary<string, List<CatalogItem>> ByKey, bool CoversRuntime);

    internal CheckSelection MatchingChecks(Workspace runtime, IReadOnlyList<ItemViewModel> wanted)
    {
        var mapped = runtime.Items.ToLookup(Workspace.EditingKeyFor);
        var matches = wanted.ToDictionary(item => item.Id, item => mapped[item.Id].ToList(), StringComparer.Ordinal);
        var complete = wanted.Where(item => CompleteMapping(item.Item, matches[item.Id])).ToList();
        var selected = complete.SelectMany(item => matches[item.Id]).ToList();
        return new(selected, matches, complete.Count == wanted.Count && selected.Count == runtime.Items.Count);
    }

    // FleetState.WithResults replaces the snapshot. A selection (even the only row),
    // an unmapped generated tool or a missing/duplicate result must never truncate it.
    internal static bool CompleteResults(IReadOnlyList<CatalogItem> items, IReadOnlyList<ItemResult> results)
    {
        if (items.Count == 0 || items.Count != results.Count ||
            items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != items.Count)
        {
            return false;
        }
        var byItem = results.ToLookup(result => result.Item);
        return items.All(item => byItem[item].Count() == 1);
    }

    internal async Task CheckReviewedAsync(IReadOnlyList<ItemViewModel> wanted, IReadOnlyList<string> ids,
        bool record, string review, CancellationToken ct)
    {
        IsChecking = true;
        try
        {
            var runtime = await LoadRuntimeAsync(review, ct);
            var selection = MatchingChecks(runtime, wanted);
            if (!selection.Items.Select(item => item.Id).SequenceEqual(ids))
            {
                throw new InvalidOperationException("The selected checks changed. Review them again.");
            }
            var results = new List<ItemResult>();
            await foreach (var result in runtime.CheckAsync(selection.Items, ct))
            {
                results.Add(result);
            }

            var complete = record && selection.CoversRuntime && CompleteResults(runtime.Items, results);
            if (complete)
            {
                await runtime.RecordAsync(results, _clock.GetUtcNow(), ct);
            }

            var byItem = results.ToLookup(r => r.Item);
            foreach (var item in wanted)
            {
                var result = AggregateResults(item.Item, selection.ByKey[item.Id], byItem);
                Apply(result);
                Log.Append($"{item.Id} · {result.State.Label()} · {result.Summary}");
            }
            Message = complete
                ? $"{results.Count} checked · Fleet snapshot up to date · L for details"
                : $"{results.Count} results · Memory only · Fleet snapshot unchanged · L for details";
        }
        finally
        {
            IsChecking = false;
        }
    }

    internal static bool CompleteMapping(CatalogItem item, IReadOnlyList<CatalogItem> matches)
    {
        if (matches.Count == 0 || matches.Any(m => m.Kind != item.Kind) ||
            matches.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != matches.Count)
        {
            return false;
        }
        if (item.Kind != ItemKind.Toolchain)
        {
            return matches.Count == 1;
        }
        var versions = item.Native?.Requested;
        return versions is { Count: > 0 } && matches.Count == versions.Count &&
            versions.All(v => matches.Count(m => m.Item.Runtime == item.Item.Runtime && m.Item.Version == v) == 1);
    }

    internal static ItemResult AggregateResults(CatalogItem item, IReadOnlyList<CatalogItem> expected,
        ILookup<CatalogItem, ItemResult> results)
    {
        if (!CompleteMapping(item, expected) || expected.Any(entry => results[entry].Count() != 1))
        {
            return new(item, ItemState.CheckFailed, "No complete set of matching checks for this entry.");
        }

        var rows = expected.Select(entry => results[entry].Single()).ToList();
        if (rows.Count == 1)
        {
            return rows[0] with { Item = item };
        }
        var worst = ItemStates.DisplayOrder.First(state => rows.Any(row => row.State == state));
        return new(item, worst, string.Join(" · ", rows.Select(row => $"{row.Id} {row.State.Label()}")))
        {
            Detail = string.Join("\n", rows.Select(row => $"{row.Id} · {row.Summary}")),
        };
    }
}
