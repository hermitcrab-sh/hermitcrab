using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Runs a tool that may not be on PATH. An SSH login's PATH usually lacks Homebrew's prefix and
/// <c>~/.local/bin</c>, so <c>brew</c> or <c>chezmoi</c> alone can fail to start on a machine that has them.
/// Each candidate is tried in turn until one starts; the result of the first that started is returned, or the
/// last "not started" when none did.
/// </summary>
internal static class ToolLocator
{
    public static IReadOnlyList<string> Brew { get; } =
        ["brew", "/opt/homebrew/bin/brew", "/usr/local/bin/brew", "/home/linuxbrew/.linuxbrew/bin/brew"];

    public static IReadOnlyList<string> Chezmoi(TargetInfo target) => target.Os == TargetOs.Windows
        ? ["chezmoi"]
        : ["chezmoi", "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi",
            $"{target.HomeDirectory}/.local/bin/chezmoi", $"{target.HomeDirectory}/bin/chezmoi"];

    public static IReadOnlyList<string> Gh(TargetInfo target) => target.Os == TargetOs.Windows
        ? ["gh"]
        : ["gh", "/opt/homebrew/bin/gh", "/usr/local/bin/gh", "/home/linuxbrew/.linuxbrew/bin/gh"];

    public static async Task<CliResult> RunAsync(
        ITransport transport, IReadOnlyList<string> candidates, Func<string, CommandRequest> request, CancellationToken ct)
    {
        CliResult result = default;
        foreach (var exe in candidates)
        {
            result = await transport.RunAsync(request(exe), ct).ConfigureAwait(false);
            if (result.Failure != CliFailure.NotStarted)
            {
                break;
            }
        }

        return result;
    }
}
