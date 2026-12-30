using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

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

        var workspace = await StatusCommand.LoadAsync(transport, options.Source);
        if (workspace is null)
        {
            return 2;
        }

        if (workspace.Composition is not { } profile)
        {
            Console.Error.WriteLine("Assign a profile before running fix.");
            return 2;
        }

        if (options.Ids.FirstOrDefault(id => workspace.Items.All(i => i.Id != id)) is { } unknown)
        {
            Console.Error.WriteLine(ToolText.Line($"No item named {unknown}."));
            return 2;
        }

        if (options.All && !options.DryRun)
        {
            return await SetupCommand.ApplyProfileAsync(workspace, options.Yes);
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

        return await workspace.InSourceAsync(w => FixAsync(w, options));
    }

    private static async Task<int> FixAsync(Workspace workspace, Options options)
    {
        var checker = Checker.Default();
        var results = await checker.CheckAllAsync(workspace.Items, workspace.Context);

        var profile = workspace.Composition!;
        await profile.RequireCurrentAsync();
        var selected = results.Where(r => options.Ids.Contains(r.Id)).ToList();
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
            if (approval.Execute is null || Console.IsInputRedirected || !Confirm())
            {
                return 1;
            }
            await profile.RequireCurrentAsync();
            var applied = await approval.Execute();
            Console.WriteLine(applied.Problem ?? applied.Summary);
            var afterApproval = await checker.CheckAllAsync(workspace.Items, workspace.Context);
            await workspace.RecordAsync(afterApproval, DateTimeOffset.UtcNow);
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

            Console.WriteLine($"Install missing packages from {profile.Profile}: {string.Join(", ", options.Ids)}");
            if (!options.Yes && !Confirm())
            {
                return 1;
            }
            var installed = await profile.InstallPackagesAsync(workspace, selected, !Console.IsInputRedirected);
            Console.WriteLine(installed.Summary);
            var rechecked = await checker.CheckAllAsync(workspace.Items, workspace.Context);
            await workspace.RecordAsync(rechecked, DateTimeOffset.UtcNow);
            return installed.Ok && !rechecked.Any(r => options.Ids.Contains(r.Id) && r.State.IsProblem()) ? 0 : 1;
        }

        var unanswered = Fixer.Unanswered(selected);
        foreach (var settled in selected.Where(r => !r.State.IsFixable() && !unanswered.Contains(r)))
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

        if (!options.Yes && !Confirm())
        {
            Console.WriteLine("Nothing changed.");
            return Finish(succeeded: false, spaced: false, remind: false);
        }

        if (options.Yes && selected.Any(r => r.Item.Kind == ItemKind.Dotfile && r.State == ItemState.Drifted))
        {
            Console.Error.WriteLine("Review changed dotfiles interactively without --yes.");
            return 1;
        }
        await profile.RequireCurrentAsync();

        var outcome = await fixer.ApplyAsync(plan, workspace.Context);
        if (outcome.Output.Length > 0)
        {
            Console.WriteLine(outcome.Output);
        }

        Console.WriteLine(outcome.Summary);

        // Check the fixed items again: chezmoi succeeding isn't the same as the machine now matching.
        var fixedItems = plan.Actions.SelectMany(a => a.Items).Distinct().ToList();
        var after = await checker.CheckAllAsync(fixedItems, workspace.Context);
        await profile.RequireCurrentAsync();
        Console.WriteLine();
        foreach (var result in after)
        {
            Console.WriteLine($"  {result.Id}: {result.State.Label()}. {result.Summary}");
        }

        var recheckedIds = after.Select(r => r.Id).ToHashSet();
        await workspace.RecordAsync([.. results.Where(r => !recheckedIds.Contains(r.Id)), .. after], DateTimeOffset.UtcNow);

        return Finish(outcome.Ok && after.All(r => r.State == ItemState.Ok), spaced: true, remind: true);
    }

    private static bool Confirm()
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Not applying without a terminal to confirm in; pass --yes to apply anyway.");
            return false;
        }

        Console.Write("Apply? [y/N] ");
        return Console.ReadLine()?.Trim() is "y" or "Y" or "yes";
    }
}
