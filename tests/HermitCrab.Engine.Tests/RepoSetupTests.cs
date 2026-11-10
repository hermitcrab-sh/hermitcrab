using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>From nothing to a spec repo: cloning one, or drafting one from what's on the machine.</summary>
[TestClass]
public sealed class RepoSetupTests
{
    private const string Source = "/Users/tester/.local/share/chezmoi";
    private const string Dump = "tap \"homebrew/core\"\nbrew \"git\"\ncask \"ghostty\"\n";

    private static FakeTransport Machine()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("init"), Results.Ok())
            .Expect(c => c.Arguments.Contains("bundle"), Results.Ok(Dump));
        transport.Target = transport.Target with { HomeDirectory = "/Users/tester" };
        return transport;
    }

    private static Task<SetupResult> Draft(FakeTransport transport) =>
        RepoSetup.CreateFromMachineAsync(transport, transport.Target, Source);

    [TestMethod]
    public async Task Clone_runs_chezmoi_init_on_the_source_and_never_applies()
    {
        var transport = Machine();

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "  example-user ");

        result.Ok.Should().BeTrue();
        transport.Calls.Single().Arguments.Should().Equal("--source", Source, "--no-tty", "init", "--", "example-user");
    }

    /// <summary>The <c>--</c> matters: without it, what's typed here could be taken as one of chezmoi's own flags.</summary>
    [TestMethod]
    public async Task A_repo_that_looks_like_a_flag_stays_an_argument()
    {
        var transport = Machine();

        await RepoSetup.CloneAsync(transport, transport.Target, Source, "--apply");

        transport.Calls.Single().Arguments.Should().ContainInOrder("--", "--apply");
    }

    [TestMethod]
    public async Task A_clone_that_fails_says_why_in_chezmois_words()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("init"), Results.Fail("fatal: repository not found\nmore"));

        var result = await RepoSetup.CloneAsync(transport, transport.Target, Source, "nobody");

        result.Problem.Should().Be("fatal: repository not found");
    }

    [TestMethod]
    public async Task An_empty_repo_name_runs_nothing()
    {
        var transport = Machine();

        (await RepoSetup.CloneAsync(transport, transport.Target, Source, "   ")).Ok.Should().BeFalse();

        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task The_draft_holds_the_packages_a_fix_needs_and_chezmoi_ignores_its_files()
    {
        var transport = Machine();

        var result = await Draft(transport);

        result.Ok.Should().BeTrue();
        result.Summary.Should().Be("Drafted from this machine: 2 package(s).");
        transport.Files[$"{Source}/Brewfile"].Should().Be(Dump);
        BrewfileParser.Parse(transport.Files[$"{Source}/Brewfile"]).Entries.Should().HaveCount(2);
        transport.Files[$"{Source}/.chezmoiignore"].Should().Be("hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\nfleet/**\n");
        transport.Files[$"{Source}/.chezmoiscripts/run_onchange_install-packages.sh.tmpl"].Should().Contain("brew bundle", "what the fixer looks for");
        SpecLoader.Parse(transport.Files[$"{Source}/hermitcrab.yaml"]).Diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_scan_doesnt_update_homebrew()
    {
        var transport = Machine();

        await Draft(transport);

        transport.Calls.Single(c => c.Arguments.Contains("bundle")).Environment!["HOMEBREW_NO_AUTO_UPDATE"].Should().Be("1");
    }

    /// <summary>A dotfile can hold secrets, so the draft names it and never copies it.</summary>
    [TestMethod]
    public async Task Dotfiles_found_are_named_for_the_user_to_add_and_their_contents_stay_out()
    {
        var transport = Machine().WithFile("/Users/tester/.zshrc", "export TOKEN=hunter2\n");

        var result = await Draft(transport);

        result.Summary.Should().EndWith("Found 1 dotfile(s) you can add.");
        transport.Files[$"{Source}/hermitcrab.yaml"].Should().Contain("#   chezmoi add ~/.zshrc");
        transport.Files.Where(f => f.Key.StartsWith(Source, StringComparison.Ordinal)).Should().NotContain(f => f.Value.Contains("hunter2"));
    }

    [TestMethod]
    public async Task A_file_already_there_is_left_alone()
    {
        var transport = Machine().WithFile($"{Source}/Brewfile", "brew \"mine\"\n");

        await Draft(transport);

        transport.Files[$"{Source}/Brewfile"].Should().Be("brew \"mine\"\n");
    }

    [TestMethod]
    public async Task It_never_applies_or_commits()
    {
        var transport = Machine();

        await Draft(transport);

        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains("commit") || c.Executable == "git");
    }

    /// <summary>Found on a real run: a plain dump also asks cargo and friends, and a broken one fails the lot.</summary>
    [TestMethod]
    public async Task A_scan_asks_homebrew_only_for_what_hermitcrab_reads()
    {
        var transport = Machine();

        await Draft(transport);

        transport.Calls.Single(c => c.Arguments.Contains("bundle")).Arguments.Should().Equal("bundle", "dump", "--file=-", "--formula", "--cask", "--tap", "--mas");
    }

    /// <summary>Also from a real run: a failed scan read as "no packages", and said so.</summary>
    [TestMethod]
    public async Task A_homebrew_that_fails_stops_the_draft_with_its_own_error_and_creates_nothing()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Fail("==> Downloading\nWarning: stale\nError: Failure while executing\nmore\n"));

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, "/repo");

        result.Problem.Should().Be("Homebrew couldn't list what's installed: Failure while executing");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("init"));
        transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task With_no_package_manager_the_spec_is_still_written()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("init"), Results.Ok())
            .Expect(c => c.Arguments.Contains("bundle"), Results.NotStarted());

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, "/repo");

        result.Ok.Should().BeTrue();
        transport.Files.Should().ContainKey("/repo/hermitcrab.yaml").And.NotContainKey("/repo/Brewfile");
    }

    private const string WingetExport = """
        { "Sources": [ { "SourceDetails": { "Name": "winget" }, "Packages": [
          { "PackageIdentifier": "Git.Git" }, { "PackageIdentifier": "jqlang.jq" } ] } ] }
        """;

    [TestMethod]
    public void A_winget_export_becomes_a_configuration_the_catalog_can_read()
    {
        var yaml = RepoSetup.WingetConfiguration(RepoSetup.ParseWingetExport(WingetExport));

        var parsed = WingetConfigurationParser.Parse(yaml);

        parsed.Diagnostics.Should().BeEmpty();
        parsed.ToNativeSource("configuration.dsc.yaml").Entries.Select(e => e.Id).Should().Equal("Git.Git", "jqlang.jq");
    }

    [TestMethod]
    public async Task On_windows_it_asks_winget_and_writes_the_configuration_and_its_script()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\t", TempDirectory = @"C:\t" };
        transport.Expect(c => c.Arguments.Contains("init"), Results.Ok())
            .Expect(c => c.Executable == "winget", c =>
            {
                transport.WithFile(c.Arguments[2], WingetExport);
                return Results.Ok();
            });

        var result = await RepoSetup.CreateFromMachineAsync(transport, transport.Target, @"C:\src");

        result.Summary.Should().Be("Drafted from this machine: 2 package(s).");
        transport.Files[@"C:\src\configuration.dsc.yaml"].Should().Contain("id: Git.Git");
        transport.Files.Keys.Should().Contain(k => k.EndsWith("run_onchange_install-packages.ps1.tmpl", StringComparison.Ordinal));
        transport.Files.Keys.Should().NotContain(k => k.Contains("hermitcrab-export"), "the export is a temporary file");
    }
}
