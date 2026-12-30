using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

internal static class ProfileTasksCommand
{
    private const string Usage = """
        usage: hermitcrab tasks [list] [--source DIR] [--profile NAME]
               hermitcrab tasks tick|untick manual.ID|wishes.ID [--source DIR]

        List manual steps and wishes for this machine. Defaults to the current directory
        and active profile, or previews the first profile if unassigned.
        Only the active profile can record progress. No commands or checks are run.
        """;

    public static async Task<int> RunAsync(ITransport transport, string[] args)
    {
        if (args is ["-h"] or ["--help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        string? source = null, profile = null;
        var words = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith('-'))
            {
                words.Add(arg);
                continue;
            }

            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
            {
                return Invalid();
            }

            switch (arg)
            {
                case "--source" when source is null: source = args[i]; break;
                case "--profile" when profile is null: profile = args[i]; break;
                default: return Invalid();
            }
        }

        var edit = words is ["tick" or "untick", _];
        if (edit ? profile is not null : words is not ([] or ["list"]))
        {
            return Invalid();
        }

        try
        {
            var list = await ProfileChecklist.OpenAsync(transport, source ?? ".", profile);
            foreach (var diagnostic in list.Preview.Diagnostics)
            {
                Console.Error.WriteLine(ToolText.Detail(diagnostic.ToString()));
            }

            if (list.Problem is { } problem)
            {
                Console.Error.WriteLine(ToolText.Detail(problem));
            }

            if (edit)
            {
                if (!list.CanEdit)
                {
                    Console.Error.WriteLine("Only a valid active profile can record progress. Check the assignment for this source.");
                    return 1;
                }

                list = await list.SetAsync(words[1], words[0] == "tick");
            }

            Print($"{list.Target.Hostname} · {list.Target.Os} · Active {list.ActiveProfile ?? "none"}");
            Print($"{(list.CanEdit ? "Tasks" : "Read only")} · {list.Preview.SelectedProfile ?? "none"} · {list.Completed}/{list.Items.Count} done");
            foreach (var group in list.Groups)
            {
                Print($"{group.Name} · {group.Completed}/{group.Items.Count}");
                foreach (var item in group.Items)
                {
                    var date = item.Tick?.On is { } on ? FormattableString.Invariant($" · {on:yyyy-MM-dd}") : "";
                    Print($"  [{(item.Done ? 'x' : ' ')}] {item.Entry.Key} · {item.Entry.Value}{date}");
                    if (item.Origin.Length > 0)
                    {
                        Print($"      {item.Origin}");
                    }
                }
            }

            return list.HasErrors || list.Problem is not null ? 1 : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(ToolText.Detail(ex.Message));
            return ex is InvalidOperationException or InvalidDataException ? 1 : 2;
        }

        static void Print(string text) => Console.WriteLine(ToolText.Printable(text).Replace('\n', ' '));

        static int Invalid()
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
    }
}
