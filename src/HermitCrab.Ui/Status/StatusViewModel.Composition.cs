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

// The review fixes the editor keys. Never put command output, diffs or paths in the restart environment.
public enum CheckFailureReason { NotStarted, TimedOut, Cancelled, PermissionDenied, OnePassword, Incomplete }

public sealed record ReviewedChecks(string Review, DateTimeOffset At, ItemState?[] States)
{
    public string? Context { get; init; }
    // A single-row refresh changes only that row's date. Most runs share one timestamp.
    public Dictionary<int, DateTimeOffset>? RowTimes { get; init; }
    public Dictionary<int, CheckFailureReason>? Failures { get; init; }
}

public sealed partial class StatusViewModel
{
    internal Func<IReadOnlyList<ItemViewModel>, bool, CancellationToken, Task>? ReviewChecks { get; set; }

    internal const string ReviewPins = "Press ] for Spec, then K to review settings pins.";
    private const string PinHint = "Press r on a setting or R for all to review settings pins, then check commands.";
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
        CheckSelection selection, bool onLaunch, CancellationToken ct)
    {
        var active = runtime.Composition!;
        var safe = wanted.Where(item => CompleteMapping(item.Item, selection.ByKey[item.Id]) &&
            selection.ByKey[item.Id].All(onLaunch ? active.CanCheckOnLaunch : active.CanCheckWithoutReview)).ToList();
        if (safe.Count != 0)
        {
            await RunChecksAsync(runtime, safe, MatchingChecks(runtime, safe),
                onLaunch && safe.Count == wanted.Count && active.MissingPins.Count == 0, ct);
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

    internal ReviewedChecks CaptureChecks(Workspace runtime)
    {
        // Use the probed workspace from this fix review. The editor has only a placeholder target.
        var selection = MatchingChecks(runtime, Items);
        var states = new ItemState?[Items.Count];
        Dictionary<int, DateTimeOffset>? times = null;
        Dictionary<int, CheckFailureReason>? failures = null;
        var index = 0;
        foreach (var item in Items.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            if (item.Result is { } result && _checkedRows.TryGetValue(item.Id, out var row) &&
                MatchesInputs(runtime, item, selection.ByKey[item.Id], row))
            {
                states[index] = result.State;
                if (result.State == ItemState.CheckFailed && (row.Failure ?? FailureReason(result)) is { } reason)
                {
                    (failures ??= [])[index] = reason;
                }
                if (row.At != _checkedAt)
                {
                    (times ??= [])[index] = row.At;
                }
            }
            index++;
        }
        return new(runtime.Composition!.Review, _checkedAt.GetValueOrDefault(), states)
        {
            Context = CheckContext(runtime),
            RowTimes = times,
            Failures = failures,
        };
    }

    private static CheckFailureReason? FailureReason(ItemResult result) => result switch
    {
        { NeedsOnePassword: true } => CheckFailureReason.OnePassword,
        _ when result.Summary.StartsWith("The check was cancelled.", StringComparison.Ordinal) => CheckFailureReason.Cancelled,
        { Summary: "No complete set of matching checks for this entry." } => CheckFailureReason.Incomplete,
        _ when result.Summary.Contains("couldn't start it", StringComparison.Ordinal) => CheckFailureReason.NotStarted,
        _ when result.Summary.Contains("didn't answer in time", StringComparison.Ordinal) => CheckFailureReason.TimedOut,
        _ when result.Summary.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
            result.Detail?.Contains("permission denied", StringComparison.OrdinalIgnoreCase) == true => CheckFailureReason.PermissionDenied,
        _ => null,
    };

    private static ItemResult ExplainFailure(ItemResult result, CheckFailureReason? reason, CatalogItem match)
    {
        var tool = BackendSwitches.NameFor(match) ?? "The check";
        var why = reason switch
        {
            CheckFailureReason.NotStarted => $"{tool} couldn't start. Check that it's installed.",
            CheckFailureReason.TimedOut => $"{tool} didn't answer in time.",
            CheckFailureReason.Cancelled => "The check was cancelled.",
            CheckFailureReason.Incomplete => "No complete set of matching checks for this entry.",
            CheckFailureReason.OnePassword => "The check needs access to 1Password.",
            CheckFailureReason.PermissionDenied => $"{tool} reported permission denied.",
            _ => $"{tool} failed. The previous command output was not saved.",
        };
        return result with { Summary = $"{result.Summary} {why}", Detail = $"{why} Press r to retry and see details." };
    }

    // A result belongs to one check, even after r refreshed only a single row. Keep
    // the inputs needed for comparison, never the reviewed workspace or its token.
    private sealed record CheckedRow(DateTimeOffset At, TargetInfo Target, IReadOnlySet<string> Disabled,
        ProfileComposer.Choice? Choice, SpecItem[] Items, string[] Files, bool Ticked, CheckFailureReason? Failure = null);

    private readonly Dictionary<string, CheckedRow> _checkedRows = new(StringComparer.Ordinal);

    private static CheckedRow Inputs(Workspace runtime, string key, List<CatalogItem> matches, DateTimeOffset at)
    {
        var active = runtime.Composition!;
        var entry = active.Assignment.Selection.Preview!.Items.Single(i => i.Key == key);
        // OS and profile are compared separately. Moving a declaration to another
        // line does not change the check. Keep every expanded version and default.
        return new(at, runtime.Context.Target, runtime.Context.DisabledBackends, entry.Choice,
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

    // The editor itself may fail to open. Keep only check data for retry, never the
    // discarded shell, its action callbacks or a review token.
    public sealed class CompositionHistory
    {
        private readonly (ITransport Transport, string Source, TargetInfo Target, string? Profile, bool Flat) _source;
        private readonly Dictionary<string, (ProfileComposer.Choice? Declaration, CheckedRow Inputs, ItemResult Result)> _rows = new(StringComparer.Ordinal);

        internal CompositionHistory(StatusViewModel previous)
        {
            var context = previous.Workspace.Context;
            _source = (context.Transport, context.SourceDirectory, context.Target, previous.Profile, previous.IsFlat);
            foreach (var item in previous.Items)
            {
                var row = item.Result is { } result && previous._checkedRows.TryGetValue(item.Id, out var inputs)
                    ? (Inputs: inputs, Result: result) : previous._paused.GetValueOrDefault(item.Id);
                if (row.Inputs is not null)
                {
                    _rows[item.Id] = (item.Declaration?.Choice, row.Inputs, row.Result);
                }
            }
        }

        internal bool RememberRows(StatusViewModel next, IReadOnlyList<string>? attemptedFix)
        {
            var context = next.Workspace.Context;
            if (context.Transport != _source.Transport || context.SourceDirectory != _source.Source ||
                context.Target != _source.Target || next.Profile != _source.Profile || next.IsFlat != _source.Flat)
            {
                return false;
            }
            foreach (var item in next.Items)
            {
                if (_rows.TryGetValue(item.Id, out var row) && SameChoice(row.Declaration, item.Declaration?.Choice) &&
                    (attemptedFix is null || !row.Inputs.Items.Any(i => attemptedFix.Contains(i.Id))))
                {
                    next._paused[item.Id] = (row.Inputs, row.Result);
                }
            }
            return true;
        }
    }

    public CompositionHistory? CaptureHistory() => IsEditingComposition ? new(this) : null;

    // These rows aren't visible or eligible for handoff until a fresh runtime validates them.
    private readonly Dictionary<string, (CheckedRow Inputs, ItemResult Result)> _paused = new(StringComparer.Ordinal);

    public async Task RestoreCompositionAsync(CompositionHistory? history, CancellationToken ct,
        IReadOnlyList<string>? attemptedFix = null)
    {
        var context = Workspace.Context;
        if (Workspace.CompositionIsFresh || Items.Count == 0 || history?.RememberRows(this, attemptedFix) != true)
        {
            return;
        }

        if ((!IsFlat || _paused.Count == 0) && Items.Any(i => i.Kind == ItemKind.Setting))
        {
            SetCheckHints(await ProfileSettings.MissingPinsAsync(context.Transport, context.SourceDirectory,
                Preview!, context.Target.Os, ct));
        }
        await ResumeChecksAsync(ct);
    }

    internal async Task ResumeChecksAsync(CancellationToken ct)
    {
        if (_paused.Count == 0 || IsChecking)
        {
            return;
        }
        var runtime = await LoadRuntimeAsync(null, ct, forChecks: true);
        ct.ThrowIfCancellationRequested();
        if (IsChecking)
        {
            return;
        }
        SetCheckHints(runtime.Composition!.MissingPins);
        RestoreRows(runtime);
    }

    private static bool MatchesInputs(Workspace runtime, ItemViewModel item, List<CatalogItem> matches, CheckedRow old)
    {
        if (!CompleteMapping(item.Item, matches))
        {
            return false;
        }
        var current = Inputs(runtime, item.Id, matches, old.At);
        return current.Target == old.Target && current.Disabled.SetEquals(old.Disabled) &&
            SameChoice(old.Choice, current.Choice) && current.Items.SequenceEqual(old.Items) &&
            current.Files.SequenceEqual(old.Files) && current.Ticked == old.Ticked;
    }

    internal void RestoreRows(Workspace runtime, CheckSelection? selection = null)
    {
        if (_paused.Count == 0)
        {
            return;
        }
        selection ??= MatchingChecks(runtime, Items);
        foreach (var item in Items)
        {
            var matches = selection.ByKey[item.Id];
            if (item.Result is null && _paused.TryGetValue(item.Id, out var paused) &&
                MatchesInputs(runtime, item, matches, paused.Inputs))
            {
                _checkedRows[item.Id] = paused.Inputs;
                Apply(paused.Result with { Item = item.Item });
            }
        }
        _paused.Clear();
        _checkedAt = _checkedRows.Values.Max(row => (DateTimeOffset?)row.At);
        OnPropertyChanged(nameof(CheckedAgo));
    }

    internal void SetCheckHints(IReadOnlyList<string> missingPins)
    {
        foreach (var item in Items.Where(i => i.Kind == ItemKind.Setting))
        {
            item.CheckHint = missingPins.Count == 0 ? CommandHint : IsFlat ? PinHint : ReviewPins;
        }
        if (SelectedItem is { Kind: ItemKind.Setting } selected)
        {
            _ = Detail.ShowAsync(selected);
        }
    }

    public async Task OpenCompositionAsync(bool check, string? setupReview, CancellationToken ct,
        ReviewedFixResult? fixResult = null, string? fixReview = null, ReviewedChecks? previousChecks = null,
        CompositionHistory? history = null, IReadOnlyList<string>? attemptedFix = null)
    {
        if (Workspace.CompositionIsFresh || Items.Count == 0)
        {
            return;
        }

        var beforeFix = fixReview is null ? null : history;
        if (beforeFix is not null && !beforeFix.RememberRows(this, attemptedFix))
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
            if (beforeFix is not null)
            {
                RestoreRows(runtime, selection);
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
                    var rowAt = matches.Min(m => fleet.Results[m.Id].At ?? at);
                    if (matches.Any(m => BackendSwitches.TurnedOff(m, runtime.Context) is not null) ||
                        beforeFix is not null && (!_checkedRows.TryGetValue(item.Id, out var row) || row.At >= rowAt) ||
                        attemptedFix is not null && matches.Any(m => attemptedFix.Contains(m.Id)))
                    {
                        continue;
                    }
                    ShowResult(runtime, matches, AggregateResults(item.Item, matches, previous), rowAt);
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

                if (previousChecks is { } prior && prior.Review == fixReview && prior.States.Length == Items.Count)
                {
                    var items = Items.OrderBy(i => i.Id, StringComparer.Ordinal).ToArray();
                    for (var i = 0; i < items.Length; i++)
                    {
                        var item = items[i];
                        var matches = selection.ByKey[item.Id];
                        var rowAt = prior.RowTimes?.GetValueOrDefault(i, prior.At) ?? prior.At;
                        if (prior.States[i] is not { } state || !Enum.IsDefined(state) || !CompleteMapping(item.Item, matches) ||
                            item.Kind is ItemKind.Manual or ItemKind.Wish && fleet.IsTicked(item.Id) != (state == ItemState.Ok) ||
                            attemptedFix is not null && matches.Any(m => attemptedFix.Contains(m.Id)))
                        {
                            continue;
                        }
                        if (!_checkedRows.TryGetValue(item.Id, out var saved) || rowAt > saved.At)
                        {
                            ShowResult(runtime, matches, new ItemResult(item.Item, state, $"Last checked {Ago(rowAt)}."), rowAt);
                        }
                        // Enrich an equal-time failure without replacing the snapshot's state or age.
                        if (state == ItemState.CheckFailed && item.Result is { State: ItemState.CheckFailed } failed &&
                            _checkedRows[item.Id].At == rowAt)
                        {
                            CheckFailureReason? reason = prior.Failures?.TryGetValue(i, out var failure) == true ? failure : null;
                            _checkedRows[item.Id] = _checkedRows[item.Id] with { Failure = reason };
                            Apply(ExplainFailure(failed, reason, matches[0]));
                        }
                    }
                    _checkedAt = _checkedRows.Values.Max(row => (DateTimeOffset?)row.At);
                    OnPropertyChanged(nameof(CheckedAgo));
                }
            }

            // Return only the reviewed row to memory. Its check may require consent to run again.
            if (fixResult is { } fix && fix.Review == runtime.Composition!.Review && Enum.IsDefined(fix.State) &&
                Items.FirstOrDefault(i => selection.ByKey[i.Id] is [var match] && match.Id == fix.Id &&
                    BackendSwitches.TurnedOff(match, runtime.Context) is null && CompleteMapping(i.Item, selection.ByKey[i.Id])) is { } fixedItem &&
                (!_checkedRows.TryGetValue(fixedItem.Id, out var checkedItem) || fix.At >= checkedItem.At))
            {
                ShowResult(runtime, selection.ByKey[fixedItem.Id],
                    new ItemResult(fixedItem.Item, fix.State, $"Checked during fix {Ago(fix.At)}."), fix.At);
                _checkedAt = _checkedRows.Values.Max(row => (DateTimeOffset?)row.At);
                OnPropertyChanged(nameof(CheckedAgo));
            }
            if (!check)
            {
                return;
            }

            await CheckSafeAsync(runtime, Items, selection, true, ct);
            // The last automatic read can remove the selected Unchecked header.
            KeepSelectionOnTheList();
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
    internal async Task WithCheckAsync(Func<Task> check)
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
            item.Fix = null;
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
                var matches = selection.ByKey[item.Id];
                var result = AggregateResults(item.Item, matches, byItem);
                ShowResult(runtime, matches, result, at);
                if (result.State == ItemState.CheckFailed && matches.Count > 1)
                {
                    // The aggregate summary lists versions and states, not the backend's reason.
                    var reason = matches.SelectMany(m => byItem[m]).Where(r => r.State == ItemState.CheckFailed)
                        .Select(FailureReason).FirstOrDefault(r => r is not null);
                    _checkedRows[item.Id] = _checkedRows[item.Id] with { Failure = reason };
                }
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
