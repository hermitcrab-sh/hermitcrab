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

            void RequireSelection()
            {
                if (SelectedItem != row || Find(row.Id) != row || row.Result?.State.IsFixable() != true)
                {
                    throw new InvalidOperationException("The selection changed. Review the fix again.");
                }
            }

            void RequireBackends()
            {
                var blocked = ApplyBlockReason(Workspace.Context.DisabledBackends, matches)
                    ?? (savedDisabledBackends is null ? null : ApplyBlockReason(savedDisabledBackends(), matches));
                if (blocked is { } reason)
                {
                    throw new InvalidOperationException(reason);
                }
            }

            row.IsBusy = true;
            try
            {
                var (result, outcome) = await active.FixBuiltInSettingAsync(runtime, item, approved,
                    RequireSelection, RequireBackends);
                if (outcome is { Output.Length: > 0 })
                {
                    Log.Append(ToolText.Clean(outcome.Output));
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
                    { Ok: false } when result.State == ItemState.CheckFailed =>
                        $"Change failed and could not be verified. {outcome.Summary} {result.Summary}",
                    { Ok: false } => $"Change failed. {outcome.Summary}",
                    _ when result.State == ItemState.Ok => "Setting applied and verified.",
                    _ => $"Could not verify the setting. {result.Summary}",
                });
                Log.Append($"{row.Id} · {Message}");
            }
            finally
            {
                row.IsBusy = false;
            }
        });
}
