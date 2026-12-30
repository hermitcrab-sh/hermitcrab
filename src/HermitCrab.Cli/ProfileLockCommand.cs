using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

internal static class ProfileLockCommand
{
    private const string Usage = """
        usage: hermitcrab profile-lock [--source DIR] [--update] [--accept HASH]

        Review missing profile settings in the current directory or DIR (--repo is an alias).
        --update also proposes newer library versions. Review the complete definitions and scripts.
        Only --accept with the matching review hash saves the lock and its ignore rule.
        This never runs a script, approves an administrator action or applies a profile.
        """;

    public static async Task<int> RunAsync(ITransport transport, string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        string? source = null, accept = null;
        var update = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--update" && !update)
            {
                update = true;
                continue;
            }

            var flag = args[i];
            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            switch (flag)
            {
                case "--source" or "--repo" when source is null:
                    source = args[i];
                    break;
                case "--accept" when accept is null:
                    accept = args[i];
                    break;
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }

        try
        {
            var root = Path.GetFullPath(source ?? ".");
            var plan = await ProfileSettings.PlanAsync(transport, root, update);
            foreach (var diagnostic in plan.Diagnostics)
            {
                Console.Error.WriteLine(ToolText.Printable(diagnostic.ToString()));
            }

            foreach (var change in plan.Changes)
            {
                var profiles = change.Profiles.Count == 0 ? "(no active profiles)" : string.Join(", ", change.Profiles);
                Show($"{change.Choice}  {change.Before?.Ref.ToString() ?? "missing"} -> {change.After.Ref}");
                Show($"Profiles: {profiles}   Session: {change.Session}   Approval: {change.Approval}");
            }

            foreach (var (path, content) in plan.Scripts)
            {
                Show($"--- {path}\n{content}");
            }

            if (plan.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                return 1;
            }

            if (plan.LockJson != plan.PreviousLock)
            {
                Show($"--- {ProfileSettings.FileName}\n{plan.PreviousLock ?? "(absent)"}");
                Show($"+++ {ProfileSettings.FileName}\n{plan.LockJson}");
            }

            if (plan.IgnoreText != plan.PreviousIgnore)
            {
                Show($"--- .chezmoiignore\n{plan.PreviousIgnore ?? "(absent)"}");
                Show($"+++ .chezmoiignore\n{plan.IgnoreText}");
            }

            if (accept is not null)
            {
                await ProfileSettings.AcceptAsync(transport, root, accept, update);
                Show("Saved the reviewed settings lock and ignore rule.");
            }
            else if (plan.ReviewHash is { } hash)
            {
                Show($"No files written. To accept, repeat this command with --accept {hash}");
            }
            else
            {
                Show("No settings lock changes.");
            }

            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(ToolText.Printable(e.Message));
            return 2;
        }
    }

    private static void Show(string text) => Console.WriteLine(ToolText.Printable(text));
}
