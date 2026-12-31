using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Status;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab fix</c>: check, show what chezmoi will do, ask, apply, and check again. Nothing is changed
/// without a yes, and with <c>--dry-run</c> nothing is changed at all.
/// </summary>
internal static class FixCommand
{
    public static async Task<int> RunAsync(ITransport transport, Options options)
    {
        if (options.Error is { } error || options.Json || options.Verbose || options.All == options.Ids.Count > 0)
        {
            Console.Error.WriteLine(options.Error ?? "fix takes item ids or --all (not both), plus --source, --dry-run and --yes.");
            return 2;
        }

        var workspace = await StatusCommand.LoadAsync(transport, options.Source, allowComposition: true);
        if (workspace is null)
        {
            return 2;
        }

        if (workspace.Composition is { } profile)
        {
            if (options.Ids.FirstOrDefault(id => workspace.Items.All(i => i.Id != id)) is { } unknown)
            {
                Console.Error.WriteLine(ToolText.Line($"No item named {unknown}."));
                return 2;
            }

            if (options.All && !options.DryRun)
            {
                return await SetupCommand.ApplyProfileAsync(workspace, options);
            }

            foreach (var line in profile.Details)
            {
                Console.WriteLine(ToolText.Clean(line));
            }
            if (options.DryRun)
            {
                Console.WriteLine("Profile preview only. No check commands or installers ran.");
                return 0;
            }

            if (profile.IsFlat)
            {
                if (options.Yes || Console.IsInputRedirected)
                {
                    Console.Error.WriteLine("Review flat source fixes in a terminal without --yes.");
                    return 1;
                }
                Console.Write("Run the checks above? Apply is separate. [y/N] ");
                if (Console.ReadLine()?.Trim() is not ("y" or "Y" or "yes"))
                {
                    return 1;
                }
            }
            return await workspace.InSourceAsync(w => FixAsync(w, options));
        }
        return await FixAsync(workspace, options);
    }

    private static async Task<int> FixAsync(Workspace workspace, Options options,
        Action<IReadOnlyList<ItemResult>>? onChecked = null, Action? onDeclined = null)
    {
        var checker = Checker.Default();
        var targets = onChecked is not null ? workspace.Items.Where(i => options.Ids.Contains(i.Id)).ToList() : workspace.Items;
        var results = await checker.CheckAllAsync(targets, workspace.Context);

        // A single-item handoff must not replace the full fleet snapshot with one row.
        async Task RecordAsync(IReadOnlyList<ItemResult> rows)
        {
            if (onChecked is not null)
            {
                await workspace.Composition!.RequireCurrentAsync();
                onChecked(rows);
            }
            else
            {
                await workspace.RecordAsync(rows, DateTimeOffset.UtcNow);
            }
        }

        async Task<bool> ConfirmAsync()
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Not applying without a terminal to confirm in; pass --yes to apply anyway.");
                return false;
            }

            Console.Write("Apply? [y/N] ");
            if (Console.ReadLine()?.Trim() is "y" or "Y" or "yes")
            {
                return true;
            }

            // The approved check is still current if nothing was applied.
            if (onChecked is not null)
            {
                await RecordAsync(results);
            }
            onDeclined?.Invoke();
            return false;
        }

        if (workspace.Composition is { } checkedProfile)
        {
            await checkedProfile.RequireCurrentAsync();
        }

        var unknown = options.Ids.Where(id => !results.Any(r => r.Id == id)).ToList();
        if (unknown.Count > 0)
        {
            Console.Error.WriteLine($"No item named {string.Join(", ", unknown)}.");
            return 2;
        }

        var selected = options.All ? results : [.. results.Where(r => options.Ids.Contains(r.Id))];
        StatusCommand.WriteRemovalHint(selected, options.Source);
        if (workspace.Composition is { } profile)
        {
            var target = workspace.Context.Target;
            if (selected.FirstOrDefault(r => r.State.IsFixable() && MachineSetting.Matches(r.Item.Item, target.Os)) is { } admin)
            {
                if (selected.Count != 1 || options.Yes)
                {
                    Console.Error.WriteLine($"Run fix {admin.Id} alone without --yes for separate administrator approval.");
                    return 1;
                }
                var approval = await MachineSetting.PlanAsync(workspace.Context.Transport, target, admin.Item.Item, undo: false);
                Console.WriteLine(approval.What);
                Console.WriteLine(approval.Command);
                if (approval.Execute is null || Console.IsInputRedirected || !await ConfirmAsync())
                {
                    return 1;
                }
                await profile.RequireCurrentAsync();
                var applied = await approval.Execute();
                Console.WriteLine(applied.Problem ?? applied.Summary);
                var afterApproval = await checker.CheckAllAsync(targets, workspace.Context);
                await RecordAsync(afterApproval);
                return applied.Ok && afterApproval.Single(r => r.Id == admin.Id).State == ItemState.Ok ? 0 : 1;
            }

            if (selected.Any(r => r.State.IsFixable() && (r.NeedsPerson is not null ||
                r.Item.Kind is ItemKind.Folder or ItemKind.Toolchain or ItemKind.Font || r.Item.Item.Stage.HasValue)))
            {
                Console.Error.WriteLine("Use setup for grouped scripts, toolchains, moves and staged items so prerequisites and approvals are checked.");
                return 1;
            }
            if (selected.Any(r => r.Item.Kind == ItemKind.Package && r.State.IsFixable()))
            {
                if (selected.Any(r => r.Item.Kind != ItemKind.Package || r.Item.Item.Stage.HasValue || r.NeedsPerson is not null))
                {
                    Console.Error.WriteLine("Fix packages separately or run setup.");
                    return 1;
                }

                Console.WriteLine($"Install missing packages from {workspace.Profile ?? "this source"}: {string.Join(", ", options.Ids)}");
                if (!options.Yes && !await ConfirmAsync())
                {
                    return 1;
                }
                var installed = await profile.InstallPackagesAsync(workspace, selected, !Console.IsInputRedirected);
                Console.WriteLine(installed.Summary);
                var rechecked = await checker.CheckAllAsync(targets, workspace.Context);
                await RecordAsync(rechecked);
                return installed.Ok && !rechecked.Any(r => options.Ids.Contains(r.Id) && r.State.IsProblem()) ? 0 : 1;
            }
        }

        var unanswered = Fixer.Unanswered(selected);
        foreach (var settled in selected.Where(r => !options.All && !r.State.IsFixable() && !unanswered.Contains(r)))
        {
            Console.WriteLine($"{settled.Id} is {settled.State.Label()}: there's nothing for a fix to do. {settled.Summary}");
        }

        var fixer = new Fixer();
        var plan = await fixer.PlanAsync(selected, workspace.Context);
        foreach (var refused in plan.Refused)
        {
            Console.WriteLine($"{refused.Id}: {refused.Summary}");
        }

        // A refused item and a check that gave no answer aren't fixed, so the run exits 1 (Fixer.ExitCode). A check that gave
        // no answer is named with its reason, last. A refusal was shown with its reason before the plan, so it's named again,
        // briefly, only when chezmoi's output or a diff may have pushed that out of sight.
        int Finish(bool succeeded, bool spaced, bool remind)
        {
            IReadOnlyList<ItemResult> notFixed = remind ? plan.Refused : [];
            if (spaced && notFixed.Count + unanswered.Count > 0)
            {
                Console.WriteLine();
            }

            foreach (var refused in notFixed)
            {
                Console.WriteLine($"{refused.Id} is still {refused.State.Label()}: this fix can't do it (the reason is above).");
            }

            foreach (var failed in unanswered)
            {
                Console.WriteLine($"{failed.Id} is {failed.State.Label()}: a fix can't tell what it needs. {failed.Summary}");
            }

            return Fixer.ExitCode(plan, unanswered, succeeded);
        }

        if (plan.IsEmpty)
        {
            if (plan.Refused.Count == 0 && unanswered.Count == 0)
            {
                if (onChecked is not null)
                {
                    await RecordAsync(results);
                }
                Console.WriteLine("Nothing to fix.");
            }

            return Finish(succeeded: true, spaced: false, remind: false);
        }

        Console.WriteLine();
        Console.WriteLine("chezmoi apply will:");
        foreach (var action in plan.Actions)
        {
            Console.WriteLine($"  {action.Description}  (fixes {string.Join(", ", action.Items.Select(i => i.Id))})");
        }

        var preview = await fixer.PreviewAsync(plan, workspace.Context);
        if (preview.Length > 0)
        {
            Console.WriteLine();
            Console.WriteLine(preview.TrimEnd());
        }

        if (options.DryRun)
        {
            return Finish(succeeded: true, spaced: true, remind: preview.Length > 0);
        }

        if (!options.Yes && !await ConfirmAsync())
        {
            Console.WriteLine("Nothing changed.");
            return Finish(succeeded: false, spaced: false, remind: false);
        }

        if (workspace.Composition is { } active)
        {
            if (options.Yes && selected.Any(r => r.Item.Kind == ItemKind.Dotfile && r.State == ItemState.Drifted))
            {
                Console.Error.WriteLine("Review changed dotfiles interactively without --yes.");
                return 1;
            }
            await active.RequireCurrentAsync();
        }

        var outcome = await fixer.ApplyAsync(plan, workspace.Context);
        if (outcome.Output.Length > 0)
        {
            Console.WriteLine(outcome.Output);
        }

        Console.WriteLine(outcome.Summary);

        // Check the fixed items again: chezmoi succeeding isn't the same as the machine now matching.
        var fixedItems = plan.Actions.SelectMany(a => a.Items).Distinct().ToList();
        var after = await checker.CheckAllAsync(fixedItems, workspace.Context);
        if (workspace.Composition is { } afterProfile)
        {
            await afterProfile.RequireCurrentAsync();
        }
        Console.WriteLine();
        foreach (var result in after)
        {
            Console.WriteLine($"  {result.Id}: {result.State.Label()}. {result.Summary}");
        }

        var recheckedIds = after.Select(r => r.Id).ToHashSet();
        await RecordAsync([.. results.Where(r => !recheckedIds.Contains(r.Id)), .. after]);

        return Finish(outcome.Ok && after.All(r => r.State == ItemState.Ok), spaced: true, remind: true);
    }

    internal sealed record ReviewTerminal(TextReader Input, TextWriter Output, Func<StatusPreferences?> SavedStatus)
    {
        public void RequireBackends(Workspace workspace, string id)
        {
            var disabled = (SavedStatus()?.DisabledBackends ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (StatusViewModel.ApplyBlockReason(disabled, workspace.Items.Where(i => i.Id == id)) is { } reason)
            {
                throw new InvalidDataException(reason);
            }
        }
    }

    /// <summary>Check the Enter menu's selection, apply with a terminal and check again. For reviewed
    /// compositions, this process asks before applying. For other fixes, the menu's <c>f</c> is the
    /// go-ahead. Wait for ↵ unless the terminal pane handles the wait.</summary>
    public static async Task<(string Lead, bool Fixed)> RunForTuiAsync(ITransport transport, HandoffFix fix, bool waitForEnter,
        Action<IReadOnlyList<ItemResult>> onChecked, Action onDeclined, ReviewTerminal? terminal = null)
    {
        if (fix.Review is { } review)
        {
            try
            {
                var reviewed = await ProfileProvisioning.OpenReviewedAsync(transport, fix.Source, review, fix.Items);
                var name = reviewed.Composition!.SimpleCaskName(fix.Items);
                var setting = fix.Items is [var id] ? reviewed.Items.SingleOrDefault(i => i.Id == id && i.Kind == ItemKind.Setting) : null;
                if (name is not null || setting is not null)
                {
                    if (terminal is null && !Console.IsInputRedirected && !Console.IsOutputRedirected)
                    {
                        terminal = new(Console.In, Console.Out, TuiCommand.SavedStatus);
                    }
                    if (terminal is null)
                    {
                        return (name is null ? "Review and confirm this fix in a terminal." : "Review and confirm this install in a terminal.", false);
                    }
                    var result = name is not null
                        ? await InstallCaskAsync(transport, reviewed, fix.Items.Single(), name, terminal, onChecked, onDeclined)
                        : await SettingFixCommand.RunAsync(reviewed, setting!, terminal.Input, terminal.Output,
                            () => terminal.RequireBackends(reviewed, setting!.Id), onChecked, onDeclined);
                    terminal.Output.WriteLine(result.Lead);
                    if (waitForEnter)
                    {
                        terminal.Output.Write("Press ↵ to go back to HermitCrab.");
                        terminal.Input.ReadLine();
                    }
                    return result;
                }
                foreach (var line in reviewed.Composition.Details)
                {
                    Console.WriteLine(ToolText.Clean(line));
                }

                var selection = ToolText.Line(string.Join(", ", fix.Items));
                if (Console.IsInputRedirected || Console.IsOutputRedirected)
                {
                    return ("Review and confirm this fix in a terminal.", false);
                }
                Console.Write($"Check only {selection}? Apply is separate. [y/N] ");
                if (Console.ReadLine()?.Trim() is not ("y" or "Y" or "yes"))
                {
                    onDeclined();
                    return ("Nothing changed.", false);
                }

                var options = new Options(fix.Source, false, false, false, false, false, fix.Items, null);
                var code = await reviewed.InSourceAsync(w => FixAsync(w, options, onChecked, onDeclined));
                if (waitForEnter)
                {
                    Console.Write("Press ↵ to go back to HermitCrab.");
                    Console.ReadLine();
                }
                return (code == 0 ? $"Checked {selection}." : $"Fix incomplete for {selection}.", code == 0);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return (ToolText.Line($"Fix stopped: {ex.Message}"), false);
            }
        }

        var workspace = await StatusCommand.LoadAsync(transport, fix.Source, quiet: true);
        if (workspace is null)
        {
            return ("Nothing was fixed: the spec repo couldn't be loaded.", false);
        }

        if (workspace.Composition is not null)
        {
            return ("Review this profile using its setup panel before applying.", false);
        }

        var items = workspace.Items.Where(i => fix.Items.Contains(i.Id)).ToList();
        if (items.Count == 0)
        {
            return ($"Nothing was fixed: no item named {string.Join(", ", fix.Items)}.", false);
        }

        Console.WriteLine();
        Console.WriteLine($"== Fixing {string.Join(", ", items.Select(i => i.Id))}");
        var checker = Checker.Default();
        var results = await checker.CheckAllAsync(items, workspace.Context);
        var fixer = new Fixer { WithTerminal = true };
        var plan = await fixer.PlanAsync([.. results.Where(r => r.State.IsFixable())], workspace.Context);
        foreach (var refused in plan.Refused)
        {
            Console.WriteLine($"{refused.Id}: {refused.Summary}");
        }

        string lead;
        var ok = false;
        if (plan.IsEmpty)
        {
            // Nothing to apply: say what the fresh check found, and call it fixed only when every item is right (an item
            // that couldn't be checked isn't).
            var notOk = results.Where(r => r.State != ItemState.Ok).ToList();
            lead = plan.Refused.FirstOrDefault()?.Summary ?? (notOk.Count == 0
                ? "Nothing to fix: it's already right."
                : string.Join(" ", notOk.Select(r => $"{r.Id}: {r.State.Label()}. {r.Summary}")));
            ok = plan.Refused.Count == 0 && notOk.Count == 0;
            Console.WriteLine(lead);
        }
        else
        {
            Console.WriteLine("chezmoi apply will:");
            foreach (var action in plan.Actions)
            {
                Console.WriteLine($"  {action.Description}");
            }

            Console.WriteLine();
            var outcome = await fixer.ApplyInTerminalAsync(plan, workspace.Context);
            Console.WriteLine();
            Console.WriteLine(outcome.Summary);

            // chezmoi succeeding isn't the machine matching: check the fixed items again. Not recorded here: the fleet file
            // takes a whole check's results at once, and the TUI checks these items again when it's back, and records that.
            var after = await checker.CheckAllAsync(items, workspace.Context);
            foreach (var result in after)
            {
                Console.WriteLine($"  {result.Id}: {result.State.Label()}. {result.Summary}");
            }

            ok = outcome.Ok && after.All(r => r.State == ItemState.Ok);
            lead = outcome.Ok ? $"{outcome.Summary} {string.Join(" ", after.Select(r => $"{r.Id}: {r.State.Label()}."))}" : outcome.Summary;
        }

        if (waitForEnter && !Console.IsInputRedirected)
        {
            Console.Write("Press ↵ to go back to HermitCrab.");
            Console.ReadLine();
        }

        return (lead, ok);
    }

    private static async Task<(string Lead, bool Fixed)> InstallCaskAsync(ITransport transport, Workspace reviewed,
        string id, string name, ReviewTerminal terminal, Action<IReadOnlyList<ItemResult>> onChecked, Action onDeclined)
    {
        terminal.RequireBackends(reviewed, id);
        terminal.Output.WriteLine($"Install {name} using Homebrew?");
        terminal.Output.WriteLine($"Only {name} will be checked, installed if missing, and verified.");
        terminal.Output.Write("y Install / Enter Cancel [y/N] ");
        if (terminal.Input.ReadLine()?.Trim() is not ("y" or "Y" or "yes"))
        {
            onDeclined();
            return ("Cancelled. Nothing changed.", false);
        }

        var profile = reviewed.Composition!;
        var current = await ProfileProvisioning.OpenReviewedAsync(transport, profile.Source, profile.Review, [id]);
        if (current.Composition!.SimpleCaskName([id]) != name)
        {
            throw new InvalidDataException("The selected app changed. Review it again.");
        }
        var item = current.Items.Single(i => i.Id == id);
        terminal.RequireBackends(current, id);
        terminal.Output.WriteLine($"Checking {name}…");
        var before = (await current.CheckBuiltInsAsync([item], CancellationToken.None)).Single();
        if (before.State != ItemState.Missing || before.NeedsPerson is not null)
        {
            onChecked([before]);
            return before.State == ItemState.Ok ? ($"{name} is already installed.", true)
                : ($"{name}: {before.Summary}", false);
        }

        var installed = await current.InSourceAsync(w =>
        {
            terminal.RequireBackends(w, id);
            terminal.Output.WriteLine($"Installing {name}…");
            return w.Composition!.InstallPackagesAsync(w, [before], terminal: true);
        });
        ItemResult after;
        try
        {
            terminal.RequireBackends(current, id);
            after = (await current.CheckBuiltInsAsync([item], CancellationToken.None)).Single();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            var outcome = installed.Ok ? $"The {name} installer finished." : installed.Summary;
            return (ToolText.Line($"{outcome} {name} was not verified. {ex.Message}"), false);
        }
        onChecked([after]);
        if (!installed.Ok)
        {
            return (ToolText.Line(installed.Summary), false);
        }
        return after.State == ItemState.Ok ? ($"{name} installed and verified.", true)
            : ($"Could not verify {name}. {after.Summary}", false);
    }
}
