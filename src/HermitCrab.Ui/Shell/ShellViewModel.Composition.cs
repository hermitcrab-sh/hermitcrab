using System.Globalization;
using System.Text;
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

    private Task ReviewPinsAsync() => ReviewPinsAsync(null, null);

    private async Task ReviewPinsAsync(string? checkScope, Func<Task>? reviewChecks)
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

        List<string> review = [.. plan.Diagnostics.Select(d => d.ToString())];
        List<string> details = [];
        if (plan.PreviousLock != plan.LockJson)
        {
            details.Add($"Save definitions in {ProfileSettings.FileName}");
        }
        if (plan.PreviousIgnore != plan.IgnoreText)
        {
            details.Add("Update .chezmoiignore so chezmoi skips the settings file");
        }
        foreach (var change in plan.Changes)
        {
            var profiles = Status.IsFlat ? "" : $" · {string.Join(", ", change.Profiles)}";
            var setting = change.After;
            var approval = change.Approval switch
            {
                "administrator" => " · requires separate administrator approval",
                "manual" => " · change by hand",
                _ => "",
            };
            var os = setting.Os == "macos" ? "macOS" : "Windows";
            review.Add($"• {SettingDescription(setting.Title)} · {os}{profiles}{approval}");
            details.Add($"{change.Choice} → {setting.Ref} · {change.Session} · {change.Approval}{profiles}");
            details.Add($"Check\n{setting.Check}");
            if (setting.HasScript)
            {
                details.Add($"Set\n{setting.Set}");
            }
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

        var invalid = plan.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
        var title = hash is null ? "Setting instructions" : plan.Changes.Count == 0
            ? "Keep the settings file out of your home folder?" : "Save setting instructions?";
        var what = hash is null ? invalid ? "Cannot save these instructions." : "No changes needed."
            : plan.Changes.Count == 0 ? "Only the ignore rule needs updating."
            : plan.PreviousIgnore != plan.IgnoreText
                ? "Record which instructions to use. The saved file stays in your repo."
                : "Record which instructions to use for these settings.";
        if (hash is not null)
        {
            review.Add("Saving runs no commands and changes no system preferences.");
            review.Add(checkScope is null
                ? "To check later, return to Status and press r on a setting or R for all."
                : $"Next, review {checkScope} separately.");
            review.Add("Choose No to leave the files unchanged.");
        }
        Ask(new Question(title, what, hash is null ? null : "save", hash is null ? null : AcceptAsync)
        {
            Review = ReviewLines(review),
            Details = ReviewLines(details),
        });
    }

    private static string[] ReviewLines(IEnumerable<string> lines) =>
        [.. lines.SelectMany(line => ReviewText(line).Split('\n'))];

    // Normalize ordinary whitespace only. Stripping an escape sequence can swallow later lines of a script.
    private static string ReviewText(string text)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\t", "    ", StringComparison.Ordinal);
        var visible = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value != '\n' && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                visible.Append($"<U+{rune.Value:X4}>");
            }
            else
            {
                visible.Append(rune);
            }
        }
        return visible.ToString();
    }

    // Use the reviewed title, including the value from that version of the definition.
    private static string SettingDescription(string title)
    {
        var parts = title.Split([" · ", ": "], 2, StringSplitOptions.None);
        if (parts.Length != 2)
        {
            return title;
        }
        var name = parts[0] switch
        {
            "Delay until repeat" => "Keyboard repeat delay",
            "Autohide" => "Dock auto-hide",
            _ => parts[0],
        };
        var value = parts[1] switch { "true" => "On", "false" => "Off", _ => parts[1] };
        return $"{name} · {value}";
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
                var scope = all ? "checks for all matching items" : items.Count == 1
                    ? "the selected check" : "the selected checks";
                await ReviewPinsAsync(scope, async () =>
                {
                    var current = await Status.LoadRuntimeAsync(null, ct, forChecks: true);
                    if (current.Composition!.MissingPins is { Count: > 0 } missing)
                    {
                        Status.SetCheckHints(missing);
                        Status.Message = "Settings pins still missing. Press r on a setting or R for all to review them again.";
                        return;
                    }
                    Status.RestoreRows(current);
                    await AskToRunChecksAsync(current, items, Status.MatchingChecks(current, items), all, ct,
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
        await AskToRunChecksAsync(runtime, items, selected, all, ct);
    }

    private async Task AskToRunChecksAsync(Workspace runtime, IReadOnlyList<ItemViewModel> items,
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
        var sources = await active.CheckSourcesAsync(selected.Items, ct);
        Ask(CheckQuestion(selected.Items, sources, active.IsFlat ? null : active.Profile, record, declineMessage,
            () => Status.CheckReviewedAsync(items, ids, record, active.Review, ct)));
    }

    internal static Question CheckQuestion(IReadOnlyList<CatalogItem> selection, IReadOnlyDictionary<string, string> sources,
        string? profileName, bool record, string? declineMessage, Func<Task> onYes)
    {
        var single = selection.Count == 1 ? selection[0] : null;
        var expectedValue = single?.Item.Expected is { } value
            ? SettingDescription(value) : null;
        var name = expectedValue?.Split(" · ", 2)[0];
        var title = single switch
        {
            null when record => $"Check all {selection.Count} items?",
            null => $"Check {selection.Count} matching items?",
            _ when name == "Keyboard repeat delay" => "Check keyboard repeat delay?",
            _ when name is not null => $"Check “{name}”?",
            _ => $"Check {single.Item.Path ?? single.Id}?",
        };
        var profile = profileName is null ? "" : $"Profile {profileName} · ";
        var persistence = record ? "Results are saved only if every item returns one result."
            : "Results stay in this session.";
        var templates = sources.Keys.Any(path => path.EndsWith(".tmpl", StringComparison.OrdinalIgnoreCase));
        var purpose = name == "Keyboard repeat delay"
            ? "Check how long you hold a key before it repeats."
            : "Compare the current value with this setting.";
        List<string> review = [];
        if (templates)
        {
            review.Add("Templates can run commands for other files too. Only approve code you trust.");
            review.Add("chezmoi status --exclude=scripts can evaluate every template listed below.");
        }
        else
        {
            review.Add("Only run commands you trust. Setup is separate.");
        }
        if (expectedValue is not null)
        {
            review.Add($"{purpose} {persistence}");
        }
        if (declineMessage is not null)
        {
            review.Add(single is null ? "Choose No to skip these checks and keep the saved instructions."
                : "Choose No to skip this check and keep the saved instructions.");
        }
        foreach (var item in selection)
        {
            var spec = item.Item;
            if (spec.Kind == ItemKind.Setting)
            {
                if (spec.Expected is { } expected)
                {
                    review.Add(single is null ? SettingDescription(expected) : "Check command");
                }
                else
                {
                    review.Add($"Custom check for {item.Id}" + (spec.Note is null ? "" : $" · {spec.Note}"));
                }
                review.Add(spec.Check!);
            }
            else if (item.Kind == ItemKind.Package && item.SetupCheck is { } check)
            {
                review.Add($"If {item.Id} is installed, check its setup with");
                review.Add(check);
            }
            else
            {
                review.Add($"{item.Kind} · {spec.Path ?? item.Id}");
            }
        }
        foreach (var (path, text) in sources)
        {
            review.Add($"{path}\n{text}");
        }
        var what = expectedValue is null ? persistence : $"Expected · {expectedValue}";
        return new Question(ToolText.Line(ReviewText(title)), ReviewText(profile + what), "check", onYes)
        {
            DeclineMessage = declineMessage,
            Review = ReviewLines(review),
        };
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
