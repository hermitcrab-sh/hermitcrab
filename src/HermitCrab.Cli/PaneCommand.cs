using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab --run-in-pane REQUEST RESULT</c>: what the TUI runs in its terminal pane, a pseudo-terminal it draws.
/// Only explicitly requested profile setup may run. Return a result to the pane even on refusal.
/// </summary>
internal static class PaneCommand
{
    public static async Task<int> RunAsync(ITransport transport, string requestFile, string resultFile)
    {
        var (request, problem) = HandoffFile.Take(requestFile);
        if (request is null)
        {
            await Console.Error.WriteLineAsync($"Nothing was run: {problem ?? "there was no request"}.");
            return 2;
        }

        if (string.IsNullOrWhiteSpace(request.SetupSource))
        {
            PaneResultFile.Write(resultFile, new TuiStart(null, "No setup was requested. Nothing was run."));
            return 1;
        }

        var handoffs = new Handoffs(transport, waitForEnter: false);
        var start = await new HandoffLoop((_, _) => Task.FromResult(0), handoffs, Console.Error).HandOverAsync(null, request);
        PaneResultFile.Write(resultFile, start);
        return handoffs.ExitCode;
    }
}
