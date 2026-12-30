using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsTests
{
    [TestMethod]
    [DataRow(" M fleet/mac.yaml", true)]
    [DataRow("?? fleet/", true)]
    [DataRow(" M \"fleet/my mac.yaml\"", true)]
    [DataRow(" M dot_zshrc", false)]
    public void Fleet_files_are_identified_in_git_status(string line, bool fleet) =>
        RepoActions.IsFleetFile(line).Should().Be(fleet);

    private const string Octo = """{"login":"octo","id":42,"name":"Octo Cat","email":null}""";

    [TestMethod]
    public async Task The_github_account_is_who_gh_is_signed_in_as()
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "gh", Results.Ok(Octo + "\n"));

        var account = await GitHub.AccountAsync(transport, transport.Target);

        account.Should().Be(new GitHubAccount(true, "octo") { Gh = "gh", Id = 42, Name = "Octo Cat" });
        account.NoreplyEmail.Should().Be("42+octo@users.noreply.github.com", "a private email gets GitHub's noreply address");
        transport.Calls.Single().Arguments.Should().Equal("api", "user");
        transport.Calls.Single().Environment!["GH_PROMPT_DISABLED"].Should().Be("1");
    }

    [TestMethod]
    public async Task Gh_installed_but_signed_out_has_no_login()
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "gh", Results.Fail("not logged in"));

        (await GitHub.AccountAsync(transport, transport.Target)).Should().Be(new GitHubAccount(true, null) { Gh = "gh" });
    }

    [TestMethod]
    public async Task Without_gh_it_says_it_isnt_installed()
    {
        var transport = new FakeTransport().Expect(c => c.Executable.EndsWith("gh", StringComparison.Ordinal), Results.NotStarted());

        (await GitHub.AccountAsync(transport, transport.Target)).Should().Be(new GitHubAccount(false, null));
    }

    [TestMethod]
    public void A_set_command_on_a_mac_is_a_sh_script_limited_to_macos()
    {
        RepoActions.SetScript("defaults write x y", TargetOs.MacOS).Should()
            .StartWith("{{ if eq .chezmoi.os \"darwin\" -}}\n#!/bin/sh\nset -e\ndefaults write x y\n{{ end -}}");
    }

    [TestMethod]
    public void A_set_command_on_windows_is_a_powershell_script_that_prefers_pwsh()
    {
        RepoActions.SetScript("Set-ItemProperty a b 1", TargetOs.Windows).Should()
            .StartWith("{{ if eq .chezmoi.os \"windows\" -}}").And.Contain("& pwsh -NoProfile -File $PSCommandPath").And.Contain("Set-ItemProperty a b 1");
    }

    [TestMethod]
    public void Template_braces_in_a_command_stay_literal()
    {
        RepoActions.SetScript("echo {{x}}", TargetOs.Linux).Should().Contain("echo {{ \"{{\" }}x}}");
    }

    /// <summary>A setting's script is LF, whatever line endings its template or a pasted command came with: a Mac or
    /// Linux can't run <c>#!/bin/sh</c> and a carriage return.</summary>
    [TestMethod]
    [DataRow(TargetOs.Linux)]
    [DataRow(TargetOs.Windows)]
    public void A_setting_script_is_lf_even_from_a_crlf_command(TargetOs os)
    {
        var script = RepoActions.SetScript("defaults write a b 1\r\nkillall Dock", os);

        script.Should().NotContain("\r").And.Contain("defaults write a b 1\nkillall Dock\n");
    }
}
