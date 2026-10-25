using HermitCrab.Engine.Backends;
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
        if (options.Error is { } error || options.Json || options.All == options.Ids.Count > 0)
        {
            Console.Error.WriteLine(options.Error ?? "fix takes item ids or --all (not both), plus --source, --dry-run and --yes.");
            return 2;
        }

        var workspace = await StatusCommand.LoadAsync(transport, options.Source);
        if (workspace is null)
        {
            return 2;
        }

        var checker = Checker.Default();
        var results = await checker.CheckAllAsync(workspace.Items, workspace.Context);

        var unknown = options.Ids.Where(id => !results.Any(r => r.Id == id)).ToList();
        if (unknown.Count > 0)
        {
            Console.Error.WriteLine($"No item named {string.Join(", ", unknown)}.");
            return 2;
        }

        var selected = options.All ? results : [.. results.Where(r => options.Ids.Contains(r.Id))];
        foreach (var settled in selected.Where(r => !options.All && !r.State.IsFixable()))
        {
            Console.WriteLine($"{settled.Id} is {settled.State.Label()}: there's nothing for a fix to do. {settled.Summary}");
        }

        var fixer = new Fixer();
        var plan = await fixer.PlanAsync(selected, workspace.Context);
        foreach (var refused in plan.Refused)
        {
            Console.WriteLine($"{refused.Id}: {refused.Summary}");
        }

        if (plan.IsEmpty)
        {
            Console.WriteLine("Nothing to fix.");
            return plan.Refused.Count > 0 ? 1 : 0;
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
            return 0;
        }

        if (!options.Yes && !Confirm())
        {
            Console.WriteLine("Nothing changed.");
            return 1;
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
        Console.WriteLine();
        foreach (var result in after)
        {
            Console.WriteLine($"  {result.Id}: {result.State.Label()}. {result.Summary}");
        }

        var recheckedIds = after.Select(r => r.Id).ToHashSet();
        await workspace.RecordAsync([.. results.Where(r => !recheckedIds.Contains(r.Id)), .. after], DateTimeOffset.UtcNow);

        return outcome.Ok && after.All(r => r.State == ItemState.Ok) ? 0 : 1;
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
