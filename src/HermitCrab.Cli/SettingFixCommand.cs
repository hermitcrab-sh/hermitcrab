using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Status;
using static HermitCrab.Ui.Shell.SettingFixPrompt;

namespace HermitCrab.Cli;

internal static class SettingFixCommand
{
    // The handoff identifies the review, never an answer. Only a restricted read can precede consent.
    internal static async Task<(string Lead, bool Fixed)> RunAsync(Workspace reviewed, CatalogItem item,
        TextReader input, TextWriter output, Action requireBackends, Action<IReadOnlyList<ItemResult>> onChecked,
        Action onDeclined, Func<Task<MachineSettingPlan>>? planAdministrator = null)
    {
        bool Confirm(string question)
        {
            output.Write($"{question} [y/N] ");
            return input.ReadLine()?.Trim() is "y" or "Y" or "yes";
        }

        (string, bool) Cancel()
        {
            onDeclined();
            return ("Cancelled. No change applied.", false);
        }

        requireBackends();
        var profile = reviewed.Composition!;
        var fix = await profile.ReviewSettingFixAsync(item);
        if (item.Item.SetupWait)
        {
            return (ToolText.Line(item.Item.Note ?? "Change this setting by hand."), false);
        }
        if (!fix.Direct)
        {
            if (fix.BuiltIn is null)
            {
                output.WriteLine("Custom commands can make other changes. Run only code you trust.");
            }
            output.WriteLine(ReviewText(fix.Check));
            if (!Confirm("Run this check? Applying is separate."))
            {
                return Cancel();
            }
        }

        return await profile.InSettingSourceAsync(reviewed, item, async staged =>
        {
            var context = staged.Context;
            var active = staged.Composition!;
            async Task<ItemResult> CheckAsync()
            {
                requireBackends();
                if (fix.Direct)
                {
                    return (await staged.CheckBuiltInsAsync([item], CancellationToken.None)).Single();
                }
                await active.RequireCurrentAsync();
                var results = await Checker.Default().CheckAllAsync([item], context);
                await active.RequireCurrentAsync();
                return results.Single();
            }

            var before = await CheckAsync();
            if (!before.State.IsFixable())
            {
                onChecked([before]);
                return before.State == ItemState.Ok ? ("Already set. Nothing changed.", true)
                    : (ToolText.Line(before.Summary), false);
            }

            Func<Task<FixOutcome>> apply;
            string question;
            if (fix.Administrator)
            {
                var approval = await (planAdministrator?.Invoke() ??
                    MachineSetting.PlanAsync(context.Transport, context.Target, item.Item, undo: false));
                if (approval.Execute is null)
                {
                    return (approval.What, false);
                }
                output.WriteLine($"{approval.What} · {MachineSetting.Who(item.Item)}");
                if (approval.Caveat is { } caveat)
                {
                    output.WriteLine(caveat);
                }
                output.WriteLine(approval.Command);
                question = "Apply with administrator approval?";
                apply = async () =>
                {
                    var result = await approval.Execute();
                    return new(result.Ok, result.Problem ?? result.Summary ?? approval.What, "");
                };
            }
            else
            {
                if (before.NeedsPerson is not null || item.Item.Stage.HasValue || fix.Change is null)
                {
                    return ("Review this setting in setup.", false);
                }
                var fixer = new Fixer();
                var plan = await fixer.PlanAsync([before], context);
                if (plan.Refused.Count > 0 || plan.Actions is not [{ Items: [var target] }] || target != item)
                {
                    return (ToolText.Line(plan.Refused.FirstOrDefault()?.Summary ?? "Cannot isolate this setting."), false);
                }
                if (fix.BuiltIn is { } known)
                {
                    output.WriteLine(Effect(known));
                    question = ActionTitle(known);
                }
                else
                {
                    output.WriteLine("Custom change with chezmoi");
                    output.WriteLine(ReviewText(fix.Change));
                    question = "Apply this script and repeat the check?";
                }
                apply = () => fixer.ApplyAsync(plan, context);
            }
            if (!Confirm(question))
            {
                await active.RequireCurrentAsync();
                onChecked([before]);
                return Cancel();
            }
            await active.RequireCurrentAsync();
            requireBackends();
            var outcome = await apply();
            if (outcome.Output.Length > 0)
            {
                output.WriteLine(ToolText.Clean(outcome.Output));
            }

            ItemResult after;
            try
            {
                after = await CheckAsync();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                if (!outcome.Ok)
                {
                    output.WriteLine(ToolText.Clean(outcome.Summary));
                }
                var message = outcome.Ok ? "The setting change ran but could not be verified."
                    : "The setting change failed and could not be verified.";
                return (ToolText.Line($"{message} {ex.Message}"), false);
            }
            onChecked([after]);
            if (!outcome.Ok)
            {
                return (ToolText.Line(outcome.Summary), false);
            }
            return after.State == ItemState.Ok ? ("Setting applied and verified.", true)
                : (ToolText.Line($"Could not verify the setting. {after.Summary}"), false);
        });
    }
}
