using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Host;

namespace HermitCrab.Cli;

/// <summary>Only explicit profile setup can take over the terminal. Reject requests from an older shell.</summary>
internal sealed class Handoffs(ITransport transport, bool waitForEnter) : IHandoffs
{
    /// <summary>0 when the last one did what it was asked, 1 when it didn't: the pane shows it as the exit code.</summary>
    public int ExitCode { get; private set; }

    public async Task<string> SetUpAsync(string source)
    {
        var (lead, done) = await SetupCommand.SetUpForTuiAsync(transport, source, waitForEnter);
        ExitCode = done ? 0 : 1;
        return lead;
    }

    private string Refuse()
    {
        ExitCode = 1;
        return "This terminal action is no longer supported. Review the active profile and use setup.";
    }

    public Task<(string Lead, bool Uninstalled)> UninstallAsync(UninstallPlan plan) => Task.FromResult((Refuse(), false));
    public Task<(string Lead, bool Undone)> UndoAsync(UndoPlan plan) => Task.FromResult((Refuse(), false));
    public Task<string> EditAsync(EditRequest edit) => Task.FromResult(Refuse());
    public Task<string> InstallMiseAsync(string source) => Task.FromResult(Refuse());
    public Task<string> FixAsync(HandoffFix fix) => Task.FromResult(Refuse());
    public Task<string> SetUpOnePasswordAsync(string? source, string? profile) => Task.FromResult(Refuse());
    public Task<string> SignInToGitHubAsync(bool forClone = false) => Task.FromResult(Refuse());
}
