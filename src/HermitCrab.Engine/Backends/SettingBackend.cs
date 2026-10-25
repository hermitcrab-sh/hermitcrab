using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks a <c>setting</c> by running its own <c>check</c> command from the spec repo: exit 0 means the setting
/// is in place, any other exit code means it has drifted. A check that can't run at all (no shell, a timeout)
/// is <see cref="ItemState.CheckFailed"/>, never drift. The check must actually compare: a bare
/// <c>hidutil property --get UserKeyMapping</c> exits 0 whatever the mapping is.
/// </summary>
public sealed class SettingBackend : IBackend
{
    /// <summary>Settings are quick queries; one that takes longer than this is hung.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    public string Name => "setting";

    public bool Handles(CatalogItem item) => item.Kind == ItemKind.Setting;

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        // One at a time: settings checks are cheap, and several `defaults` or registry writers racing each other
        // is a worse failure than a slower check.
        var results = new List<ItemResult>(items.Count);
        foreach (var item in items)
        {
            results.Add(await CheckOneAsync(item, context, ct).ConfigureAwait(false));
        }

        return results;
    }

    private static async Task<ItemResult> CheckOneAsync(CatalogItem item, CheckContext context, CancellationToken ct)
    {
        var script = item.Item.Check!;
        var request = ShellCommand.For(context.Target, script) with
        {
            WorkingDirectory = context.SourceDirectory,
            Timeout = CheckTimeout,
        };

        var result = await context.Transport.RunAsync(request, ct).ConfigureAwait(false);
        if (result.Failure == CliFailure.NotStarted && context.Target.Os == Transport.TargetOs.Windows)
        {
            result = await context.Transport.RunAsync(
                ShellCommand.WindowsPowerShellFallback(script) with { WorkingDirectory = request.WorkingDirectory, Timeout = request.Timeout },
                ct).ConfigureAwait(false);
        }

        var output = string.Join('\n', new[] { result.Stdout.Trim(), result.Stderr.Trim() }.Where(s => s.Length > 0));
        var detail = output.Length > 0 ? $"$ {script}\n{output}" : $"$ {script}";

        return result.Failure switch
        {
            CliFailure.None => new ItemResult(item, ItemState.Ok, "The check passed.") { Detail = detail },
            CliFailure.ExitCode => new ItemResult(item, ItemState.Drifted,
                BackendResults.FirstLine(output) is { Length: > 0 } said
                    ? $"The check exited {result.ExitCode}: {said}"
                    : $"The check exited {result.ExitCode}.") { Detail = detail },
            _ => new ItemResult(item, ItemState.CheckFailed, BackendResults.Why(result, "The check")) { Detail = detail },
        };
    }
}
