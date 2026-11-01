using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class BackendProbeTests
{
    [TestMethod]
    public async Task On_a_mac_it_finds_chezmoi_and_brew_with_their_versions_and_paths_and_skips_winget()
    {
        var transport = new FakeTransport()
            .Expect("chezmoi", ["--version"], Results.NotStarted())   // not on an SSH login's PATH
            .Expect("/opt/homebrew/bin/chezmoi", ["--version"], Results.Ok("chezmoi version v2.73.3, commit 1a2b3c, built at 2026-09-01\n"))
            .Expect("brew", ["--version"], Results.Ok("Homebrew 4.4.2\n"))
            .Expect("/bin/sh", ["-c", "command -v brew"], Results.Ok("/opt/homebrew/bin/brew\n"));

        var found = await BackendProbe.ProbeAsync(transport, transport.Target);

        found.Should().Equal(
            new BackendStatus("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
            new BackendStatus("brew", true, "4.4.2", "/opt/homebrew/bin/brew"),
            new BackendStatus("winget", false, null, "not used on macOS"));
        transport.Calls.Should().NotContain(c => c.Executable == "winget", "winget isn't run on a Mac at all");
    }

    [TestMethod]
    public async Task A_tool_that_isnt_anywhere_is_not_found()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        transport.Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var found = await BackendProbe.ProbeAsync(transport, transport.Target);

        found.Single(b => b.Name == "chezmoi").Should().Be(new BackendStatus("chezmoi", true, null, "not found"));
        found.Single(b => b.Name == "winget").Found.Should().BeFalse();
        found.Single(b => b.Name == "brew").Applies.Should().BeFalse("no Homebrew on Windows");
    }
}
