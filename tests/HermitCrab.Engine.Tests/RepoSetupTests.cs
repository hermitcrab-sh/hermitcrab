using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoSetupTests
{
    private const string Source = "/Users/tester/.local/share/chezmoi";

    [TestMethod]
    [DataRow(" /repo\n", "/repo")]
    [DataRow("  \n", null)]
    public async Task The_source_directory_is_what_chezmoi_reports(string output, string? expected)
    {
        var transport = new FakeTransport().Expect("chezmoi", ["--no-tty", "source-path"], Results.Ok(output));

        (await RepoSetup.SourceDirectoryAsync(transport, transport.Target)).Should().Be(expected);

        transport.Calls.Single().Arguments.Should().Equal("--no-tty", "source-path");
        transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task An_unsuccessful_source_query_returns_no_directory()
    {
        var transport = new FakeTransport().Expect("chezmoi", ["--no-tty", "source-path"], Results.Fail("failed"));

        (await RepoSetup.SourceDirectoryAsync(transport, transport.Target)).Should().BeNull();
    }

    [TestMethod]
    public async Task A_repo_is_identified_by_its_git_head()
    {
        var transport = new FakeTransport();

        (await RepoSetup.IsRepoAsync(transport, transport.Target, Source)).Should().BeFalse();
        transport.WithFile($"{Source}/.git/HEAD", "ref: refs/heads/main\n");
        (await RepoSetup.IsRepoAsync(transport, transport.Target, Source)).Should().BeTrue();
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void A_repo_urls_credentials_are_left_out_of_what_is_shown()
    {
        RepoSetup.Shown("https://me:token@github.com/me/dots.git").Should().Be("https://github.com/me/dots.git");
        RepoSetup.Shown("octocat").Should().Be("octocat");
    }

    [TestMethod]
    public void A_generated_winget_configuration_is_readable_by_the_catalog()
    {
        var yaml = RepoSetup.WingetConfiguration([("Git.Git", "winget"), ("jqlang.jq", "winget")]);

        var parsed = WingetConfigurationParser.Parse(yaml);

        parsed.Diagnostics.Should().BeEmpty();
        parsed.ToNativeSource("configuration.dsc.yaml").Entries.Select(e => e.Id).Should().Equal("Git.Git", "jqlang.jq");
    }

    [TestMethod]
    [DataRow("Microsoft.VCLibs.140.00.UWPDesktop", true, "a family, whatever its version")]
    [DataRow("microsoft.windowsappruntime.1.6", true, "ids are case-insensitive")]
    [DataRow("Microsoft.UI.Xaml.2.7", true, "")]
    [DataRow("Microsoft.EDGE", true, "")]
    [DataRow("Microsoft.Edge.Beta", false, "Edge's other channels are installed on purpose")]
    [DataRow("Microsoft.VCRedist.2015+.x64", false, "a Visual C++ redistributable is installed on purpose")]
    [DataRow("Microsoft.DotNet.Runtime.8", false, "")]
    [DataRow("Microsoft.DotNet.SDK.10", false, "")]
    [DataRow("Microsoft.PowerShell", false, "")]
    [DataRow("Microsoft.WindowsTerminal", false, "")]
    [DataRow("Microsoft.VCLibsExtra", false, "a family is the id and a dot")]
    public void Only_the_listed_parts_of_windows_are_left_out(string id, bool left, string because) =>
        RepoSetup.IsPartOfWindows(id).Should().Be(left, because);

    [TestMethod]
    public void The_install_script_runs_the_shared_brewfile_and_the_machines_profiles()
    {
        var script = RepoSetup.BrewScript;
        script.Should().Contain("brew bundle --file=\"{{ .chezmoi.sourceDir }}/Brewfile\" --no-upgrade")
            .And.Contain("brew bundle --file=\"{{ .chezmoi.sourceDir }}/Brewfile.{{ .profile }}\" --no-upgrade")
            .And.Contain("{{ include (printf \"Brewfile.%s\" .profile) | sha256sum }}", "a change to the profile's file runs it again");
    }

    /// <summary>cubic on #13: chezmoi records a script that exits 0 as done, so a failed shared install followed by a
    /// working profile one must still fail, or the run_onchange_ script never runs again.</summary>
    [TestMethod]
    public void Either_install_failing_fails_the_script()
    {
        RepoSetup.BrewScript.Should().Contain("/Brewfile\" --no-upgrade || status=1")
            .And.Contain("/Brewfile.{{ .profile }}\" --no-upgrade || status=1")
            .And.Contain("exit $status");
        RepoSetup.WingetScript.Split("if ($LASTEXITCODE -ne 0) { $failed = $true }").Should().HaveCount(3, "checked after both");
        RepoSetup.WingetScript.Should().Contain("if ($failed) { exit 1 }");
    }
}
