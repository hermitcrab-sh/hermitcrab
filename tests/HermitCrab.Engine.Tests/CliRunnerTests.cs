using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class CliRunnerTests
{
    /// <summary>A command that reads its standard input to the end and prints it.</summary>
    private static (string Exe, string[] Args) Cat() =>
        OperatingSystem.IsWindows() ? ("cmd.exe", ["/c", "sort"]) : ("/bin/sh", ["-c", "cat"]);

    [TestMethod]
    public async Task A_child_with_nothing_to_read_gets_a_closed_stdin_not_the_callers()
    {
        // Sharing the caller's stdin is what let checks flip the TUI's terminal back to echo mode; it would also
        // let a child sit reading the user's keyboard. With stdin closed, a reader finishes at once.
        var (exe, args) = Cat();

        var result = await CliRunner.RunAsync(exe, null, args, timeout: TimeSpan.FromSeconds(10));

        result.Ok.Should().BeTrue(result.Stderr);
        result.Stdout.Trim().Should().BeEmpty();
    }

    [TestMethod]
    public async Task Stdin_given_is_written_and_closed()
    {
        var (exe, args) = Cat();

        var result = await CliRunner.RunAsync(exe, null, args, timeout: TimeSpan.FromSeconds(10), stdin: "hello\n");

        result.Ok.Should().BeTrue(result.Stderr);
        result.Stdout.Trim().Should().Be("hello");
    }
}
