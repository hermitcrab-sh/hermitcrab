using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Status;

namespace HermitCrab.Ui.Status;

public sealed partial class StatusViewModel
{
    // Staging and process calls can resume on worker threads. Check the live UI before proceeding.
    private Task ValidateAsync(IReadOnlyList<Engine.Catalog.CatalogItem> matches, Func<bool>? selected,
        Func<IReadOnlySet<string>>? savedDisabledBackends)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            try
            {
                if (selected?.Invoke() == false)
                {
                    throw new InvalidOperationException("The selection changed. Review the setting again.");
                }
                var blocked = ApplyBlockReason(Workspace.Context.DisabledBackends, matches)
                    ?? (savedDisabledBackends is null ? null : ApplyBlockReason(savedDisabledBackends(), matches));
                if (blocked is not null)
                {
                    throw new InvalidOperationException(blocked);
                }
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    private void ShowSettingResult(Engine.Workspace runtime, ItemViewModel row, ItemResult result)
    {
        var selected = SelectedItem == row;
        var at = _clock.GetUtcNow();
        ShowResult(runtime, [result.Item], result with { Item = row.Item }, at);
        if (selected)
        {
            Select(row);
        }
        _checkedAt = at;
        OnPropertyChanged(nameof(CheckedAgo));
    }

    internal Task UndoSettingAsync(ItemViewModel row, string review, SavedSettingReview approved, Func<bool> selected,
        Func<IReadOnlySet<string>>? savedDisabledBackends) =>
        WithCheckAsync(async () =>
        {
            if (!selected() || row.IsBusy)
            {
                throw new InvalidOperationException("The selection changed. Review Undo again.");
            }
            row.Fix = null;
            row.IsBusy = true;
            try
            {
                var runtime = await LoadRuntimeAsync(review, CancellationToken.None);
                var matches = MatchingChecks(runtime, [row]).Items;
                if (matches is not [var item] || item.Id != approved.Plan.ItemId)
                {
                    throw new InvalidOperationException("The setting changed. Review Undo again.");
                }
                var (result, outcome) = await runtime.Composition!.UndoBuiltInSettingAsync(runtime, item, approved,
                    () => ValidateAsync(matches, selected, savedDisabledBackends),
                    () => ValidateAsync(matches, null, savedDisabledBackends));
                ShowSettingResult(runtime, row, result);
                if (outcome.Output.Length > 0)
                {
                    Log.Append(outcome.Output);
                }
                var restore = outcome.Ok ? "Original restored." : "Undo failed.";
                if (outcome.RecoveryPath is { } recovery)
                {
                    restore += " Saved original kept separately. See Log (L).";
                    Log.Append($"Saved original kept at {recovery}");
                }
                if (outcome.CleanupWarning is { } warning)
                {
                    restore += $" {warning}";
                }
                if (outcome.RestartWarning is { } restart)
                {
                    restore += $" {restart}";
                }
                var check = result.State switch
                {
                    ItemState.Ok => "Matches the profile.",
                    ItemState.Drifted or ItemState.Missing => "Differs from the profile. Press f to apply it again.",
                    _ => $"Could not check the profile. {result.Summary}",
                };
                var full = $"{restore} {check} {outcome.Summary}";
                Message = ToolText.Line(full);
                Log.Append($"{row.Id} · {full}");
            }
            finally
            {
                row.IsBusy = false;
            }
        });

    internal Task FixSettingAsync(ItemViewModel row, string id, string review, SettingFixReview approved,
        Func<IReadOnlySet<string>>? savedDisabledBackends) =>
        WithCheckAsync(async () =>
        {
            var runtime = await LoadRuntimeAsync(review, CancellationToken.None);
            var active = runtime.Composition!;
            var matches = MatchingChecks(runtime, [row]).Items;
            if (matches is not [var item] || item.Id != id)
            {
                throw new InvalidOperationException("The setting changed. Review the fix again.");
            }

            bool Selected() => SelectedItem == row && Find(row.Id) == row && row.Result?.State.IsFixable() == true;
            row.Fix = null;
            row.IsBusy = true;
            try
            {
                var (result, outcome) = await active.FixBuiltInSettingAsync(runtime, item, approved,
                    () => ValidateAsync(matches, Selected, savedDisabledBackends), () => ValidateAsync(matches, null, savedDisabledBackends));
                if (outcome is { Output.Length: > 0 })
                {
                    Log.Append(outcome.Output);
                }
                ShowSettingResult(runtime, row, result);
                Message = ToolText.Line(outcome switch
                {
                    null when result.State == ItemState.Ok => "Already set. Nothing changed.",
                    null => result.Summary,
                    { Ok: false } when result.State == ItemState.Ok => $"It checks ok now. {outcome.Summary}",
                    { Ok: false } when result.State == ItemState.CheckFailed =>
                        $"Change failed and could not be verified. {outcome.Summary} {result.Summary}",
                    { Ok: false } => $"Change failed. {outcome.Summary}",
                    _ when result.State == ItemState.Ok => "Setting applied and verified.",
                    _ => $"Could not verify the setting. {result.Summary}",
                });
                var stage = (outcome?.Ok, result.State) switch
                {
                    (_, ItemState.Ok) => FixStage.Fixed,
                    (false, _) or (_, ItemState.CheckFailed) => FixStage.Failed,
                    (null, _) => FixStage.CantFix,
                    _ => FixStage.StillWrong,
                };
                row.Fix = new FixProgress(stage, Message)
                {
                    Output = stage == FixStage.Failed && outcome is not null
                        ? [.. outcome.Output.Replace("\r\n", "\n").Split('\n').Where(line => !string.IsNullOrWhiteSpace(line))
                            .TakeLast(FixProgress.OutputLines)]
                        : [],
                };
                Log.Append($"{row.Id} · {Message}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                row.Fix = new FixProgress(FixStage.Failed, $"The fix stopped: {ToolText.Line(ex.Message)}");
                throw;
            }
            finally
            {
                row.IsBusy = false;
            }
        });
}
