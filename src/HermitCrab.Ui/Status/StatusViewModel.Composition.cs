using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Status;

public sealed record ReviewedFixResult(string Review, string Id, ItemState State, DateTimeOffset At);

// The review fixes the editor keys. Only states in ordinal key order and their context cross the boundary.
public sealed record ReviewedChecks(string Review, DateTimeOffset At, ItemState?[] States)
{
    public string? Context { get; init; }
}

public sealed partial class StatusViewModel
{
    internal Func<IReadOnlyList<ItemViewModel>, bool, CancellationToken, Task>? ReviewChecks { get; set; }

    private const string ReviewPins = "Press ] for Spec, then K to review settings pins.";
    private const string PinHint = ReviewPins + " Return to Status and press r to review the check.";
    private const string CommandHint = "Press r to review the check command.";

    internal async Task<Workspace> LoadRuntimeAsync(string? review, CancellationToken ct, bool forChecks = false)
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
        if (!forChecks && review is null && assignment.IsFlat && assignment.Selection.Preview is { } preview &&
            (await ProfileSettings.MissingPinsAsync(context.Transport, source, preview, context.Target.Os, ct)).Count > 0)
        {
            throw new InvalidOperationException($"Settings pins required before applying changes. {ReviewPins}");
        }
        var active = forChecks && review is null
            ? await ProfileProvisioning.ReviewForChecksAsync(context.Transport, assignment, ct)
            : await ProfileProvisioning.ReviewAsync(context.Transport, assignment, ct);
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

    internal async Task CheckSafeAsync(Workspace runtime, IReadOnlyList<ItemViewModel> wanted,
        CheckSelection selection, bool record, CancellationToken ct)
    {
        var active = runtime.Composition!;
        var safe = wanted.Where(item => CompleteMapping(item.Item, selection.ByKey[item.Id]) &&
            selection.ByKey[item.Id].All(active.CanCheckWithoutReview)).ToList();
        if (safe.Count != 0)
        {
            await RunChecksAsync(runtime, safe, MatchingChecks(runtime, safe),
                record && safe.Count == wanted.Count && active.MissingPins.Count == 0, ct);
        }
        if (safe.Count < wanted.Count)
        {
            Message = active.MissingPins.Count > 0 ? PinHint
                : $"{safe.Count} of {wanted.Count} items checked · R to check all · commands require approval";
        }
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

    private static string CheckContext(Workspace workspace)
    {
        var context = workspace.Context;
        var switches = context.DisabledBackends.Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\0', switches.Prepend(context.Target.ToString())))));
    }

    public ReviewedChecks? CaptureChecks(string review)
    {
        if (_checkedAt is not { } at)
        {
            return null;
        }
        var context = Workspace.Context;
        var states = Items.OrderBy(i => i.Id, StringComparer.Ordinal).Select(item =>
            _checkedRows.TryGetValue(item.Id, out var row) && row.Review == review &&
            row.Target == context.Target && row.Disabled.SetEquals(context.DisabledBackends)
                ? item.Result?.State : null).ToArray();
        return new(review, at, states) { Context = CheckContext(Workspace) };
    }

    // A result belongs to one check, even after r refreshed only a single row. Keep
    // the inputs needed for comparison, never the reviewed workspace or its token.
    private sealed record CheckedRow(DateTimeOffset At, string Review, TargetInfo Target, IReadOnlySet<string> Disabled,
        ProfileComposer.Choice? Choice, SpecItem[] Items, string[] Files, bool Ticked);

    private readonly Dictionary<string, CheckedRow> _checkedRows = new(StringComparer.Ordinal);

    private static CheckedRow Inputs(Workspace runtime, string key, List<CatalogItem> matches, DateTimeOffset at)
    {
        var active = runtime.Composition!;
        var entry = active.Assignment.Selection.Preview!.Items.Single(i => i.Key == key);
        // OS and profile are compared separately. Moving a declaration to another
        // line does not change the check. Keep every expanded version and default.
        return new(at, active.Review, runtime.Context.Target, runtime.Context.DisabledBackends, entry.Choice,
            [.. matches.Select(m => m.Item with { Location = default, Os = [], Profiles = [] })],
            [.. active.CheckFiles(entry, matches[0])], runtime.Context.Fleet.IsTicked(key));
    }

    private void ShowResult(Workspace runtime, List<CatalogItem> matches, ItemResult result, DateTimeOffset at)
    {
        _checkedRows[result.Id] = Inputs(runtime, result.Id, matches, at);
        Apply(result);
    }

    private static bool SameChoice(ProfileComposer.Choice? before, ProfileComposer.Choice? after) =>
        before is ProfileComposer.ToolchainChoice a && after is ProfileComposer.ToolchainChoice b
            ? a.Runtime.Id == b.Runtime.Id && a.Via == b.Via && a.Default == b.Default && a.Versions.SequenceEqual(b.Versions)
            : before == after;

    private bool SameSource(StatusViewModel previous)
    {
        var context = Workspace.Context;
        var before = previous.Workspace.Context;
        return previous.IsEditingComposition && context.Transport == before.Transport &&
            context.SourceDirectory == before.SourceDirectory && context.Target == before.Target &&
            Profile == previous.Profile && IsFlat == previous.IsFlat;
    }

    public async Task RestoreCompositionAsync(StatusViewModel previous, CancellationToken ct)
    {
        var context = Workspace.Context;
        if (Workspace.CompositionIsFresh || Items.Count == 0 || !SameSource(previous))
        {
            return;
        }

        if (previous._checkedRows.Count == 0)
        {
            // No prior checks (including opt-out). Read only the lock for the hint.
            if (IsFlat && Items.Any(i => i.Kind == ItemKind.Setting))
            {
                SetCheckHints(await ProfileSettings.MissingPinsAsync(context.Transport, context.SourceDirectory,
                    Preview!, context.Target.Os, ct));
            }
            return;
        }

        var runtime = await LoadRuntimeAsync(null, ct, forChecks: true);
        ct.ThrowIfCancellationRequested();
        if (IsChecking || _checkedRows.Count != 0)
        {
            return;
        }
        SetCheckHints(runtime.Composition!.MissingPins);
        RestoreRows(previous, runtime, MatchingChecks(runtime, Items));
    }

    private void RestoreRows(StatusViewModel previous, Workspace runtime, CheckSelection selection,
        IReadOnlyList<string>? attemptedFix = null)
    {
        foreach (var item in Items)
        {
            var matches = selection.ByKey[item.Id];
            if (!CompleteMapping(item.Item, matches) ||
                attemptedFix is not null && matches.Any(m => attemptedFix.Contains(m.Id)) ||
                !previous._checkedRows.TryGetValue(item.Id, out var old) ||
                previous.Find(item.Id) is not { Result: { } result } prior ||
                !SameChoice(prior.Declaration?.Choice, item.Declaration?.Choice))
            {
                continue;
            }
            var current = Inputs(runtime, item.Id, matches, old.At);
            if (current.Target == old.Target && current.Disabled.SetEquals(old.Disabled) &&
                SameChoice(old.Choice, current.Choice) && current.Items.SequenceEqual(old.Items) &&
                current.Files.SequenceEqual(old.Files) && current.Ticked == old.Ticked)
            {
                _checkedRows[item.Id] = current;
                Apply(result with { Item = item.Item });
            }
        }
        _checkedAt = _checkedRows.Values.Max(row => (DateTimeOffset?)row.At);
        OnPropertyChanged(nameof(CheckedAgo));
    }

    internal void SetCheckHints(IReadOnlyList<string> missingPins)
    {
        foreach (var item in Items.Where(i => i.Kind == ItemKind.Setting))
        {
            item.CheckHint = missingPins.Count > 0 ? PinHint : CommandHint;
        }
        if (SelectedItem is { Kind: ItemKind.Setting } selected)
        {
            _ = Detail.ShowAsync(selected);
        }
    }

    public async Task OpenCompositionAsync(bool check, string? setupReview, CancellationToken ct,
        ReviewedFixResult? fixResult = null, string? fixReview = null, ReviewedChecks? previousChecks = null,
        StatusViewModel? previousStatus = null, IReadOnlyList<string>? attemptedFix = null)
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
            var runtime = await LoadRuntimeAsync(setupReview, ct, forChecks: true);
            ct.ThrowIfCancellationRequested();
            if (!check && (IsChecking || _checkedAt is not null))
            {
                return; // An explicit check started while loading the last snapshot.
            }
            var selection = MatchingChecks(runtime, Items);
            SetCheckHints(runtime.Composition!.MissingPins);
            var fleet = runtime.Context.Fleet;
            var beforeFix = fixReview is null ? null : previousStatus;
            if (beforeFix is not null)
            {
                if (!SameSource(beforeFix))
                {
                    return;
                }
                RestoreRows(beforeFix, runtime, selection, attemptedFix);
            }

            // A partial check can be newer than the saved snapshot. On a pane return
            // only rows whose inputs still match can take a newer fleet result.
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
                    var matches = selection.ByKey[item.Id];
                    if (matches.Any(m => BackendSwitches.TurnedOff(m, runtime.Context) is not null) ||
                        beforeFix is not null && (!_checkedRows.TryGetValue(item.Id, out var row) || row.At >= at) ||
                        attemptedFix is not null && matches.Any(m => attemptedFix.Contains(m.Id)))
                    {
                        continue;
                    }
                    ShowResult(runtime, matches, AggregateResults(item.Item, matches, previous), at);
                }
                _checkedAt = _checkedRows.Values.Max(row => (DateTimeOffset?)row.At);
                OnPropertyChanged(nameof(CheckedAgo));
            }
            if (fixReview is not null)
            {
                if (fixReview != runtime.Composition!.Review ||
                    previousChecks is not null && previousChecks.Context != CheckContext(runtime))
                {
                    return;
                }

                if (previousChecks is { } prior && prior.Review == fixReview && prior.States.Length == Items.Count &&
                    (_checkedAt is null || prior.At > _checkedAt))
                {
                    var items = Items.OrderBy(i => i.Id, StringComparer.Ordinal).ToArray();
                    for (var i = 0; i < items.Length; i++)
                    {
                        var item = items[i];
                        var matches = selection.ByKey[item.Id];
                        if (prior.States[i] is { } state && Enum.IsDefined(state) && CompleteMapping(item.Item, matches) &&
                            (attemptedFix is null || !matches.Any(m => attemptedFix.Contains(m.Id))))
                        {
                            ShowResult(runtime, matches,
                                new ItemResult(item.Item, state, "Restored from the previous session."), prior.At);
                        }
                    }
                    _checkedAt = _checkedRows.Values.Max(row => (DateTimeOffset?)row.At);
                    OnPropertyChanged(nameof(CheckedAgo));
                }
            }

            // Return only the reviewed row to memory. Its check may require consent to run again.
            if (fixResult is { } fix && fix.Review == runtime.Composition!.Review && Enum.IsDefined(fix.State) &&
                (_checkedAt is null || fix.At >= _checkedAt) &&
                Items.FirstOrDefault(i => selection.ByKey[i.Id] is [var match] && match.Id == fix.Id &&
                    BackendSwitches.TurnedOff(match, runtime.Context) is null && CompleteMapping(i.Item, selection.ByKey[i.Id])) is { } fixedItem)
            {
                ShowResult(runtime, selection.ByKey[fixedItem.Id],
                    new ItemResult(fixedItem.Item, fix.State, $"Checked during fix {Ago(fix.At)}."), fix.At);
                _checkedAt = fix.At;
                OnPropertyChanged(nameof(CheckedAgo));
            }
            if (!check)
            {
                return;
            }

            await CheckSafeAsync(runtime, Items, selection, true, ct);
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
            if (!runtime.Context.DisabledBackends.SetEquals(Workspace.Context.DisabledBackends))
            {
                throw new InvalidOperationException("Backend settings changed. Check again.");
            }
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
                ShowResult(runtime, selection.ByKey[item.Id], result, at);
                Log.Append($"{item.Id} · {result.State.Label()} · {result.Summary}");
            }
            if (results.Count > 0)
            {
                _checkedAt = at;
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
