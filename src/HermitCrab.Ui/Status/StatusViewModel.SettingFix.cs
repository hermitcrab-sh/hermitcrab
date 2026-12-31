using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Status;

namespace HermitCrab.Ui.Status;

public sealed partial class StatusViewModel
{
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

            // Staging and process calls can resume on worker threads. Check the live UI before proceeding.
            Task ValidateAsync(bool requireSelection)
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ui.Post(() =>
                {
                    try
                    {
                        if (requireSelection && (SelectedItem != row || Find(row.Id) != row || row.Result?.State.IsFixable() != true))
                        {
                            throw new InvalidOperationException("The selection changed. Review the fix again.");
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

            row.Fix = null;
            row.IsBusy = true;
            try
            {
                var (result, outcome) = await active.FixBuiltInSettingAsync(runtime, item, approved,
                    () => ValidateAsync(requireSelection: true), () => ValidateAsync(requireSelection: false));
                if (outcome is { Output.Length: > 0 })
                {
                    Log.Append(outcome.Output);
                }
                var selected = SelectedItem == row;
                var at = _clock.GetUtcNow();
                ShowResult(runtime, [item], result with { Item = row.Item }, at);
                if (selected)
                {
                    Select(row);
                }
                _checkedAt = at;
                OnPropertyChanged(nameof(CheckedAgo));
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
