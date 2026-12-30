using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class MachineAssignmentTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Config = "/Users/tester/.config/chezmoi/chezmoi.toml";
    private const string Yaml = """
        groups:
          common:
            cli: [git]
            manual: { vpn: Sign in }
            toolchains: { node: { via: fnm, versions: ["24"] } }
          work:
            wishes: { vpn: Automate }
        profiles:
          home: { includes: [common] }
          office: { includes: [work, common] }
        """;

    [TestMethod]
    public async Task External_profile_change_revokes_consent_but_an_explicit_review_can_repair_it()
    {
        var t = new FakeTransport().WithFile(Spec, Yaml).WithFile(Config, "[data]\nemail = 'keep'\n");
        var initial = await MachineAssignment.PlanAsync(t, "/repo", "office", ["cli.git"]);
        await MachineAssignment.SaveAsync(t, initial, initial.Review);
        var edited = t.Files[Config].Replace("profile = \"office\"", "profile = \"home\"");
        t.WithFile(Config, edited);
        (await MachineAssignment.ReadAsync(t, "/repo")).Profile.Should().BeNull();
        var next = await MachineAssignment.PlanAsync(t, "/repo", "office");
        next.Selection.Problem.Should().BeNull();
        next.Selection.Excludes.Should().BeEmpty();
        next.Changes.Should().Contain(c => c.Contains("outside HermitCrab"));
        t.Files[Config].Should().Be(edited);
        await Assert.ThrowsAsync<InvalidDataException>(() => MachineAssignment.SaveAsync(t, next, initial.Review));
        await MachineAssignment.SaveAsync(t, next, next.Review);
        (await MachineAssignment.ReadAsync(t, "/repo")).Profile.Should().Be("office");
        t.Files[Config].Should().Contain("email = 'keep'");
        t.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task First_run_requires_review_and_keeps_shared_file_and_unrelated_config()
    {
        const string original = "editor = 'vim'\r\n[data]\r\n  profile = 'legacy' # keep\r\n  email = 'abc'\r\n[git]\r\n  autoCommit = false\r\n";
        var t = new FakeTransport().WithFile(Spec, Yaml).WithFile(Config, original);
        var plan = await MachineAssignment.PlanAsync(t, "/repo", "office", ["cli.git"],
            """{toolchains: {node: {via: fnm, versions: ["22"]}}, manual: {vpn: Connect}}""");
        plan.Current.Profile.Should().BeNull();
        plan.Selection.Problem.Should().BeNull();
        plan.Selection.Preview!.Items.Select(i => i.Key).Should().BeEquivalentTo("manual.vpn", "toolchains.node", "wishes.vpn");
        plan.Changes.Should().Contain(c => c.Contains("Connect"));
        t.Files[Config].Should().Be(original);
        await MachineAssignment.SaveAsync(t, plan, plan.Review);
        t.Files[Config].Should().Contain("  profile = \"office\" # keep\r\n  email = 'abc'\r\n[git]\r\n  autoCommit = false\r\n");
        var active = await MachineAssignment.ReadAsync(t, "/repo");
        active.Profile.Should().Be("office");
        active.Excludes.Should().Equal("cli.git");
        active.Preview!.Items.Single(i => i.Key == "toolchains.node").Override.Should().Contain("22").And.Contain("24");
        var next = await MachineAssignment.PlanAsync(t, "/repo", "home");
        next.Changes.Should().Contain(c => c.StartsWith("- wishes.vpn")).And.Contain(c => c.StartsWith("+ cli.git"));
        (await MachineAssignment.ReadAsync(t, "/repo")).Profile.Should().Be("office");
        await MachineAssignment.SaveAsync(t, next, next.Review);
        (await MachineAssignment.ReadAsync(t, "/repo")).Profile.Should().Be("home");
        t.Files[Spec].Should().Be(Yaml);
        t.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Creates_no_config_before_confirmation_and_leaves_other_sources_unassigned()
    {
        var t = new FakeTransport().WithFile(Spec, Yaml).WithFile("/other/hermitcrab.yaml", Yaml);
        var plan = await MachineAssignment.PlanAsync(t, "/repo", "home");
        t.Files.Should().NotContainKey(Config);
        await MachineAssignment.SaveAsync(t, plan, plan.Review);
        t.Files[Config].Should().Contain("[data]\n").And.Contain("profile = \"home\"");
        (await MachineAssignment.ReadAsync(t, "/other")).Profile.Should().BeNull();
        (await MachineAssignment.ReadAsync(t, "/repo")).Profile.Should().Be("home");
        t.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Refuses_conflicts_invalid_names_unknown_exceptions_links_and_ambiguous_configs()
    {
        var t = new FakeTransport().WithFile(Spec, Yaml);
        (await MachineAssignment.PlanAsync(t, "/repo", "home", ["manual.vpn"], "{manual: {vpn: Override}}"))
            .Selection.Problem.Should().Contain("both");
        (await MachineAssignment.PlanAsync(t, "/repo", "../office")).Selection.Problem.Should().NotBeNull();
        (await MachineAssignment.PlanAsync(t, "/repo", "office", ["cli.typo"])).Selection.Problem.Should().NotBeNull();
        t.WithFile(Config, "[data]\nprofile = 'a'\nprofile = 'b'");
        (await MachineAssignment.PlanAsync(t, "/repo", "office")).Selection.Problem.Should().Contain("safely");
        t.WithLink(Config);
        (await MachineAssignment.PlanAsync(t, "/repo", "office")).Selection.Problem.Should().Contain("ordinary");
        t.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Stale_cancelled_and_failed_saves_cannot_change_the_machine()
    {
        var t = new FakeTransport().WithFile(Spec, Yaml);
        var plan = await MachineAssignment.PlanAsync(t, "/repo", "office");
        t.WithFile(Spec, Yaml + "\n# edited");
        await Assert.ThrowsAsync<InvalidDataException>(() => MachineAssignment.SaveAsync(t, plan, plan.Review));
        t.WithFile(Spec, Yaml).WithFile(Config, "# concurrent edit");
        await Assert.ThrowsAsync<InvalidDataException>(() => MachineAssignment.SaveAsync(t, plan, plan.Review));
        plan = await MachineAssignment.PlanAsync(t, "/repo", "office");
        await Assert.ThrowsAsync<OperationCanceledException>(() => MachineAssignment.SaveAsync(t, plan, plan.Review, new(true)));
        t.FailWrite = _ => true;
        await Assert.ThrowsAsync<IOException>(() => MachineAssignment.SaveAsync(t, plan, plan.Review));
        t.Files[Config].Should().Be("# concurrent edit");
        t.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Machine_exceptions_resolve_conflicts_before_validation_but_do_not_hide_syntax_errors()
    {
        const string conflicting = """
            groups:
              one: {toolchains: {node: {via: fnm, versions: ["20"], default: "20"}}}
              two: {toolchains: {node: {via: fnm, versions: ["22"], default: "22"}}}
            profiles:
              home: {includes: [one, two]}
            """;
        var t = new FakeTransport().WithFile(Spec, conflicting);
        (await MachineAssignment.PlanAsync(t, "/repo", "home")).Selection.Problem.Should().NotBeNull();
        var replacement = await MachineAssignment.PlanAsync(t, "/repo", "home", [],
            """{toolchains: {node: {via: fnm, versions: ["24"]}}}""");
        replacement.Selection.Problem.Should().BeNull();
        replacement.Selection.Preview!.Items.Single().Override.Should().Contain("one").And.Contain("two").And.Contain("24");
        var excluded = await MachineAssignment.PlanAsync(t, "/repo", "home", ["toolchains.node"]);
        excluded.Selection.Problem.Should().BeNull();
        excluded.Selection.Preview!.Items.Should().BeEmpty();
        t.WithFile(Spec, conflicting + "\nbroken: [");
        (await MachineAssignment.PlanAsync(t, "/repo", "home", ["toolchains.node"])).Selection.Problem.Should().NotBeNull();
        t.Files.Should().NotContainKey(Config);
        t.Calls.Should().BeEmpty();
    }
}
