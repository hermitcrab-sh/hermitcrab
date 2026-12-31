using HermitCrab.Engine;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

public sealed partial class ShellViewModel
{
    public Func<Task>? OpenTasks { get; init; }
    public Func<Task>? OpenProfiles { get; init; }
    public Func<Task>? ReloadSpec { get; init; }
    public Func<string, Task>? PreviewProfile { get; init; }

    public Func<string, Task>? StartReviewedSetup { get; init; }
    public Func<IReadOnlyList<string>, ReviewedChecks, string?, Task>? StartReviewedFix { get; init; }

    private bool CanReviewFix(ItemViewModel? item) => StartReviewedFix is not null && !Status.IsChecking &&
        item is { Stage: null, Kind: ItemKind.Package or ItemKind.Setting or ItemKind.Dotfile,
            Result.State: Engine.Status.ItemState.Missing or Engine.Status.ItemState.Drifted };

    private bool CanApply(IEnumerable<CatalogItem> items)
    {
        if (StatusViewModel.ApplyBlockReason(Status.Workspace.Context.DisabledBackends, items) is not { } reason)
        {
            return true;
        }
        Status.Message = reason;
        return false;
    }

    private async Task ReviewFixAsync(ItemViewModel item)
    {
        var runtime = await Status.LoadRuntimeAsync(null, CancellationToken.None);
        var active = runtime.Composition!;
        var matches = runtime.Items.Where(entry => Status.Workspace.EditingKeyFor(entry) == item.Id).ToList();
        if (!StatusViewModel.CompleteMapping(item.Item, matches))
        {
            Status.Message = "No unambiguous set of runtime items. Review the active configuration again.";
            return;
        }

        if (!CanApply(matches))
        {
            return;
        }

        var ids = matches.Select(entry => entry.Id).ToList();
        if (item.Result?.State == Engine.Status.ItemState.Missing && active.SimpleCaskName(ids) is { } name)
        {
            await StartReviewedFix!(ids, Status.CaptureChecks(runtime), name);
            return;
        }

        Ask(new Question($"Fix {item.Id}?", $"Only {string.Join(", ", ids)}", "fix", async () =>
        {
            var current = await Status.LoadRuntimeAsync(active.Review, CancellationToken.None);
            var latest = current.Items.Where(entry => Status.Workspace.EditingKeyFor(entry) == item.Id).ToList();
            if (!StatusViewModel.CompleteMapping(item.Item, latest) || !latest.Select(entry => entry.Id).SequenceEqual(ids))
            {
                throw new InvalidOperationException("Runtime items changed. Review the fix again.");
            }
            if (CanApply(latest))
            {
                await StartReviewedFix!(ids, Status.CaptureChecks(current), null);
            }
        })
        {
            Details = active.Details,
            ShowsDetails = true,
            Footer = "Only the selected declaration is requested.",
        });
    }

    private Task ReviewPinsAsync() => ReviewPinsAsync(null);

    private async Task ReviewPinsAsync(Func<Task>? reviewChecks)
    {
        var workspace = Status.Workspace;
        var context = workspace.Context;
        var source = context.SourceDirectory;
        var transport = context.Transport;
        var plan = await ProfileSettings.PlanAsync(transport, source);
        if (await ProfileEditor.ReadSourceAsync(transport, source, context.Target.Os) != workspace.CompositionYaml)
        {
            Status.Message = "Configuration changed. Reload Spec first.";
            return;
        }

        List<string> details = [.. plan.Diagnostics.Select(d => d.ToString())];
        foreach (var change in plan.Changes)
        {
            var affected = Status.IsFlat ? "" : $" · {string.Join(", ", change.Profiles)}";
            details.Add($"{change.Choice} → {change.After.Ref} · {change.Session} · {change.Approval}{affected}");
        }
        foreach (var (path, script) in plan.Scripts)
        {
            details.Add($"{path}\n{script}");
        }
        if (plan.PreviousLock != plan.LockJson)
        {
            details.Add($"Before {ProfileSettings.FileName}\n{plan.PreviousLock ?? "(absent)"}");
            details.Add($"After {ProfileSettings.FileName}\n{plan.LockJson}");
        }
        if (plan.PreviousIgnore != plan.IgnoreText)
        {
            details.Add($"Before .chezmoiignore\n{plan.PreviousIgnore ?? "(absent)"}");
            details.Add($"After .chezmoiignore\n{plan.IgnoreText}");
        }

        var hash = plan.ReviewHash;
        async Task SaveAsync()
        {
            await ProfileSettings.AcceptAsync(transport, source, hash!);
            Status.SetCheckHints([]);
            try
            {
                if (reviewChecks is not null)
                {
                    Status.Message = "Saved settings pins. Review check commands separately.";
                    await reviewChecks();
                    return;
                }
                await Status.ResumeChecksAsync(CancellationToken.None);
                Status.Message = "Saved settings pins. No checks or setup ran. Return to Status and press r to review the check.";
            }
            catch (Exception ex)
            {
                Status.Log.Append($"Checks paused · {ToolText.Clean(ex.Message)}");
                Status.Message = $"Saved settings pins. Checks paused · {ToolText.Line(ex.Message)}";
            }
        }

        Task AcceptAsync() => reviewChecks is null ? SaveAsync() : Status.WithCheckAsync(SaveAsync);

        Ask(new Question("Review settings pins", hash is null ? "No changes available." : "Save the reviewed lock and ignore rule?",
            hash is null ? null : "save", hash is null ? null : AcceptAsync)
        {
            ShowsDetails = true,
            Details = [.. details.SelectMany(line => ToolText.Printable(line).Split('\n'))],
            Footer = "Saving does not execute scripts or approve administrator actions.",
        });
    }

    private async Task ReviewSetupAsync()
    {
        if (StartReviewedSetup is not { } start)
        {
            SetUpMachine?.Invoke();
            return;
        }
        var runtime = await Status.LoadRuntimeAsync(null, CancellationToken.None);
        if (!CanApply(runtime.Items))
        {
            return;
        }
        var active = runtime.Composition!;
        if (runtime.Items.All(active.CanCheckWithoutReview))
        {
            await start(active.Review);
            return;
        }

        Ask(new Question("Set up this machine?", RunsInPane
            ? "Open setup in the terminal pane here for the active configuration."
            : "Open setup in the terminal, then return here.", "continue",
            async () =>
            {
                var current = await Status.LoadRuntimeAsync(active.Review, CancellationToken.None);
                if (CanApply(current.Items))
                {
                    await start(active.Review);
                }
            })
        {
            Details = active.Details,
            ShowsDetails = true,
            Footer = "Setup asks before running check commands and before applying changes.",
        });
    }

    private async Task ReviewChecksAsync(IReadOnlyList<ItemViewModel> items, bool all, CancellationToken ct)
    {
        if (items.Count == 0)
        {
            Status.Message = "Add an item before checking.";
            return;
        }
        var runtime = await Status.LoadRuntimeAsync(null, ct, forChecks: true);
        var active = runtime.Composition!;
        Status.SetCheckHints(active.MissingPins);
        Status.RestoreRows(runtime);
        var selected = Status.MatchingChecks(runtime, items);
        if (active.MissingPins.Count > 0)
        {
            await Status.CheckSafeAsync(runtime, items, selected, false, ct);
            if (items.Any(item => item.Kind == ItemKind.Setting))
            {
                // The partial runtime omits unpinned rows and blocks even pinned commands.
                // Rebuild the original selection after saving, without granting permission to run it.
                await ReviewPinsAsync(async () =>
                {
                    var current = await Status.LoadRuntimeAsync(null, ct, forChecks: true);
                    if (current.Composition!.MissingPins is { Count: > 0 } missing)
                    {
                        Status.SetCheckHints(missing);
                        Status.Message = "Settings pins still missing. Press r on a setting or R for all to review them again.";
                        return;
                    }
                    Status.RestoreRows(current);
                    AskToRunChecks(current, items, Status.MatchingChecks(current, items), all, ct,
                        declineMessage: "Settings pins saved. Setting checks skipped.");
                });
            }
            return;
        }

        if (selected.Items.Count > 0 && selected.Items.All(active.CanCheckWithoutReview))
        {
            await Status.RunChecksAsync(runtime, items, selected, all, ct);
            return;
        }
        AskToRunChecks(runtime, items, selected, all, ct);
    }

    private void AskToRunChecks(Workspace runtime, IReadOnlyList<ItemViewModel> items,
        StatusViewModel.CheckSelection selected, bool all, CancellationToken ct, string? declineMessage = null)
    {
        if (selected.Items.Count == 0)
        {
            Status.Message = "No complete matching checks for this selection.";
            return;
        }
        var active = runtime.Composition!;
        var ids = selected.Items.Select(item => item.Id).ToList();
        var record = all && selected.CoversRuntime;
        Ask(new Question("Run check commands or templates?", record
            ? "Update the fleet snapshot only if every check returns one result."
            : "Results stay in memory. The fleet snapshot will be unchanged.", "check",
            () => Status.CheckReviewedAsync(items, ids, record, active.Review, ct))
        {
            DeclineMessage = declineMessage,
            Details = [$"Selected checks · {string.Join(", ", ids)}", "Active configuration", .. active.Details],
            ShowsDetails = true,
            Footer = "Only approve commands and templates you trust. Setup is separate.",
        });
    }

    private Task ChoosePreview()
    {
        if (PreviewProfile is not { } preview)
        {
            return Task.CompletedTask;
        }

        ShowChoices("Preview profile · no assignment", Status.RepoProfiles, preview, Status.Profile);
        return Task.CompletedTask;
    }

    public Task ChooseDestination(CatalogItem? item, Func<string?, Task> choose)
    {
        if (Status.IsFlat)
        {
            return choose(null);
        }

        if (Status.Preview is not { } preview || Status.Profile is not { } profile ||
            !preview.Profiles.TryGetValue(profile, out var groups))
        {
            return Say("Choose or create a profile first in Spec with P.");
        }

        if (groups.Count == 0)
        {
            return choose(null);
        }

        if (item is not null)
        {
            var declaration = preview.Items.FirstOrDefault(e => e.Key == item.Id);
            if (declaration is null || declaration.Override is not null)
            {
                return choose(null);
            }
            groups = declaration.Groups;
            if (groups.Count == 1 && preview.Profiles.Count(p => p.Value.Contains(groups[0])) == 1)
            {
                return choose(groups[0]);
            }
            if (groups.Count == 0)
            {
                return choose(null);
            }
        }

        ShowChoices(item is null ? "Add to group" : "Choose group", groups, choose, label: GroupConsumers);
        return Task.CompletedTask;
    }

    private string GroupConsumers(string group) =>
        $"{group} · used by {string.Join(", ", Status.Preview!.Profiles.Keys.Where(p => Status.Preview.Profiles[p].Contains(group)))}";

    private void ShowChoices(string title, IReadOnlyList<string> names, Func<string, Task> select,
        string? selected = null, Func<string, string>? label = null)
    {
        var actions = names.Select((name, index) => new MenuAction(index < 9 ? $"{index + 1}" : "",
            label?.Invoke(name) ?? name, () => select(name))).ToList();
        Menu = new ItemMenuViewModel(null, actions, title)
        {
            SelectedIndex = selected is null ? 0 : Math.Max(0, names.ToList().IndexOf(selected)),
        };
        OnPropertyChanged(nameof(Menu));
        Open(Overlay.Menu);
    }
}
