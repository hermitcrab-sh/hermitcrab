using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Ui.Status;

public sealed record ReviewedFixResult(string Review, string Id, ItemState State, DateTimeOffset At);

// The same review fixes the editor keys. Only states in ordinal key order cross a process boundary.
public sealed record ReviewedChecks(string Review, DateTimeOffset At, ItemState?[] States)
{
    internal ItemResult?[]? Details { get; init; }
}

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

        // Never fall through to legacy native discovery if the source changes between reads.
        var assignment = await MachineAssignment.PlanAsync(context.Transport, source, ct: ct);
        var active = await ProfileProvisioning.ReviewAsync(context.Transport, assignment, ct);
        var runtime = await active.LoadAsync(ct);
        if (!MatchesPreview(Workspace, runtime) || review is not null && active.Review != review)
        {
            throw new InvalidOperationException("The active configuration differs from this preview. Review the selection again.");
        }
        await runtime.SetDisabledBackendsAsync(Workspace.Context.DisabledBackends, ct);
        return runtime;
    }

    // The setup host reopens the source without the editor's switches. Check the
    // reviewed items before handing over, even when a previous check reported Missing.
    public static string? ApplyBlockReason(IReadOnlySet<string> disabled, IEnumerable<CatalogItem> items)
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

    private DateTimeOffset? _checkedAt;
    private string? _checkedReview;

    public ReviewedChecks? CaptureChecks(string review)
    {
        if (_checkedReview != review || _checkedAt is not { } at)
        {
            return null;
        }
        var rows = Items.OrderBy(i => i.Id, StringComparer.Ordinal).Select(i => i.Result).ToArray();
        return new(review, at, [.. rows.Select(r => r?.State)]) { Details = rows };
    }

    public async Task OpenCompositionAsync(bool check, string? setupReview, CancellationToken ct,
        ReviewedFixResult? fixResult = null, string? fixReview = null, ReviewedChecks? previousStatus = null)
    {
        if (Workspace.CompositionIsFresh || Items.Count == 0)
        {
            return;
        }

        // A stale fix must still load the current snapshot. Setup alone requires its review to open.
        check = check && fixReview is null;
        IsChecking = check;
        try
        {
            var runtime = await LoadRuntimeAsync(setupReview, ct);
            ct.ThrowIfCancellationRequested();
            if (!check && (IsChecking || _checkedAt is not null))
            {
                return; // An explicit check started while loading the last snapshot.
            }
            var selection = MatchingChecks(runtime, Items);
            var fleet = runtime.Context.Fleet;
            if (selection.CoversRuntime && fleet.CheckedAt is { } at &&
                fleet.Results.Count == runtime.Items.Count && runtime.Items.All(i => fleet.Results.ContainsKey(i.Id)))
            {
                var previous = runtime.Items.Select(i =>
                {
                    var last = runtime.LastResult(i.Id)!.Value;
                    return new ItemResult(i, last.State, $"Last checked {Ago(last.At)}.");
                }).ToLookup(r => r.Item);
                foreach (var item in Items)
                {
                    Apply(AggregateResults(item.Item, selection.ByKey[item.Id], previous));
                }
                _checkedAt = at;
                _checkedReview = runtime.Composition!.Review;
                OnPropertyChanged(nameof(CheckedAgo));
            }
            if (fixReview is not null)
            {
                if (fixReview != runtime.Composition!.Review)
                {
                    return;
                }

                if (previousStatus is { } prior && prior.Review == fixReview && prior.States.Length == Items.Count &&
                    (_checkedAt is null || prior.At > _checkedAt))
                {
                    var items = Items.OrderBy(i => i.Id, StringComparer.Ordinal).ToArray();
                    for (var i = 0; i < items.Length; i++)
                    {
                        var item = items[i];
                        if (prior.States[i] is { } state && Enum.IsDefined(state) && CompleteMapping(item.Item, selection.ByKey[item.Id]))
                        {
                            Apply(prior.Details?[i] is { } row ? row with { Item = item.Item }
                                : new ItemResult(item.Item, state, "Restored from the previous session."));
                        }
                    }
                    _checkedAt = prior.At;
                    _checkedReview = fixReview;
                    OnPropertyChanged(nameof(CheckedAgo));
                }
            }

            // Return only the reviewed row to memory. Its check may require consent to run again.
            if (fixResult is { } fix && fix.Review == runtime.Composition!.Review && Enum.IsDefined(fix.State) &&
                (_checkedAt is null || fix.At >= _checkedAt) &&
                Items.FirstOrDefault(i => selection.ByKey[i.Id] is [var match] && match.Id == fix.Id &&
                    CompleteMapping(i.Item, selection.ByKey[i.Id])) is { } fixedItem)
            {
                Apply(new ItemResult(fixedItem.Item, fix.State, $"Checked during fix {Ago(fix.At)}."));
                _checkedAt = fix.At;
                _checkedReview = fix.Review;
                OnPropertyChanged(nameof(CheckedAgo));
            }
            if (!check)
            {
                return;
            }

            var safe = Items.Where(item => CompleteMapping(item.Item, selection.ByKey[item.Id]) &&
                selection.ByKey[item.Id].All(runtime.Composition!.CanCheckWithoutReview)).ToList();
            if (safe.Count != 0)
            {
                await RunChecksAsync(runtime, safe, MatchingChecks(runtime, safe), safe.Count == Items.Count, ct);
            }
            if (safe.Count < Items.Count)
            {
                Message = $"{safe.Count} of {Items.Count} items checked · R to check all · commands require approval";
            }
        }
        finally
        {
            if (check)
            {
                IsChecking = false;
            }
        }
    }

    // Include source validation in the busy interval, both before and after consent.
    private async Task WithCheckAsync(Func<Task> check)
    {
        if (IsChecking)
        {
            return;
        }
        IsChecking = true;
        try
        {
            await check();
        }
        finally
        {
            IsChecking = false;
        }
    }

    internal Task CheckReviewedAsync(IReadOnlyList<ItemViewModel> wanted, IReadOnlyList<string> ids,
        bool record, string review, CancellationToken ct) => WithCheckAsync(async () =>
    {
        var runtime = await LoadRuntimeAsync(review, ct);
        var selection = MatchingChecks(runtime, wanted);
        if (!selection.Items.Select(item => item.Id).SequenceEqual(ids))
        {
            throw new InvalidOperationException("The selected checks changed. Review them again.");
        }
        await RunChecksAsync(runtime, wanted, selection, record, ct, approved: true);
    });

    internal async Task RunChecksAsync(Workspace runtime, IReadOnlyList<ItemViewModel> wanted,
        CheckSelection selection, bool record, CancellationToken ct, bool approved = false)
    {
        var checking = wanted.Where(item => CompleteMapping(item.Item, selection.ByKey[item.Id])).ToList();
        foreach (var item in checking)
        {
            item.IsBusy = true;
        }
        try
        {
            var results = new List<ItemResult>();
            if (approved)
            {
                await foreach (var result in runtime.CheckAsync(selection.Items, ct))
                {
                    results.Add(result);
                }
            }
            else
            {
                results.AddRange(await runtime.CheckBuiltInsAsync(selection.Items, ct));
            }

            ct.ThrowIfCancellationRequested();
            var at = _clock.GetUtcNow();
            var complete = record && selection.CoversRuntime && CompleteResults(runtime.Items, results);
            if (complete)
            {
                await runtime.RecordAsync(results, at, ct);
            }

            var byItem = results.ToLookup(r => r.Item);
            foreach (var item in checking)
            {
                var result = AggregateResults(item.Item, selection.ByKey[item.Id], byItem);
                Apply(result);
                Log.Append($"{item.Id} · {result.State.Label()} · {result.Summary}");
            }
            if (results.Count > 0)
            {
                _checkedAt = at;
                _checkedReview = runtime.Composition!.Review;
                OnPropertyChanged(nameof(CheckedAgo));
            }
            Message = complete
                ? $"{checking.Count} checked · Fleet snapshot up to date · L for details"
                : $"{checking.Count} checked · Memory only · Fleet snapshot unchanged · L for details";
        }
        finally
        {
            foreach (var item in checking)
            {
                item.IsBusy = false;
            }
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
