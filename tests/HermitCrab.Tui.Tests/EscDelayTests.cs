using HermitCrab.Engine.Processes;
using HermitCrab.Tui.Host;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// The TUI child starts with <c>ESCDELAY=25</c>, so ncurses hands it a lone Esc in 25 ms rather than a second
/// (docs/consolonia-findings.md, finding 3), unless the person set their own; and the host's value is taken out of the
/// environment the TUI's commands get, while a person's own is left for them. Each test puts the process's
/// <c>ESCDELAY</c> and marker back as they were.
/// </summary>
[TestClass]
public sealed class EscDelayTests
{
    private static readonly TuiStart Start = new(Source: null);

    private string? _escDelay;
    private string? _setByHost;

    [TestInitialize]
    public void Save()
    {
        _escDelay = Environment.GetEnvironmentVariable(EscDelay.Variable);
        _setByHost = Environment.GetEnvironmentVariable(EscDelay.SetByHostVariable);
    }

    [TestCleanup]
    public void PutBack()
    {
        Environment.SetEnvironmentVariable(EscDelay.Variable, _escDelay);
        Environment.SetEnvironmentVariable(EscDelay.SetByHostVariable, _setByHost);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    public void The_child_starts_with_a_25_ms_delay_when_the_person_set_none(string? own)
    {
        var env = TuiHost.ChildEnvironment(Start, "/tmp/request", own);

        env.Should().Contain(EscDelay.Variable, "25");
        env.Should().Contain(EscDelay.SetByHostVariable, "1");
    }

    [TestMethod]
    public void A_persons_own_delay_is_not_replaced()
    {
        var env = TuiHost.ChildEnvironment(Start, "/tmp/request", "100");

        env.Should().NotContainKey(EscDelay.Variable, "the child inherits the person's ESCDELAY as it is");
        env.Should().NotContainKey(EscDelay.SetByHostVariable);
    }

    /// <summary>What the child process really starts with, run as the host runs it: its environment plus
    /// <see cref="TuiHost.ChildEnvironment"/>.</summary>
    [TestMethod]
    [DataRow(null, "25")]
    [DataRow("100", "100")]
    public async Task The_child_process_sees_the_delay_and_a_persons_own_is_kept(string? own, string expected)
    {
        UnixOnly();
        Environment.SetEnvironmentVariable(EscDelay.Variable, own);

        var env = TuiHost.ChildEnvironment(Start, "/tmp/request", Environment.GetEnvironmentVariable(EscDelay.Variable));

        (await EnvironmentOfACommand(env)).Should().Contain($"{EscDelay.Variable}={expected}");
    }

    [TestMethod]
    public async Task The_hosts_delay_does_not_reach_what_the_TUI_runs()
    {
        UnixOnly();
        Environment.SetEnvironmentVariable(EscDelay.Variable, "25");
        Environment.SetEnvironmentVariable(EscDelay.SetByHostVariable, "1");

        EscDelay.KeepFromCommands();

        // What CliRunner starts (installers, git, brew) and what the terminal pane passes its command (PtySession builds
        // it from .NET's environment, with InheritEnvironment off).
        var command = await EnvironmentOfACommand(null);
        command.Should().NotContain(line => line.StartsWith(EscDelay.Variable + "=", StringComparison.Ordinal));
        command.Should().NotContain(line => line.StartsWith(EscDelay.SetByHostVariable + "=", StringComparison.Ordinal));
        Environment.GetEnvironmentVariables().Contains(EscDelay.Variable).Should().BeFalse();
    }

    [TestMethod]
    public async Task A_persons_own_delay_still_reaches_what_the_TUI_runs()
    {
        UnixOnly();
        Environment.SetEnvironmentVariable(EscDelay.Variable, "100");
        Environment.SetEnvironmentVariable(EscDelay.SetByHostVariable, null);

        EscDelay.KeepFromCommands();

        (await EnvironmentOfACommand(null)).Should().Contain($"{EscDelay.Variable}=100");
    }

    private static void UnixOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("ESCDELAY is ncurses'; Windows has no env(1) to read it with.");
        }
    }

    private static async Task<string[]> EnvironmentOfACommand(IReadOnlyDictionary<string, string>? env)
    {
        var run = await CliRunner.RunAsync("env", null, [], timeout: TimeSpan.FromSeconds(10), env: env);
        run.Ok.Should().BeTrue(run.Stderr);
        return run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
