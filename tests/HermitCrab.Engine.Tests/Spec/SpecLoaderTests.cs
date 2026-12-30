using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class SpecLoaderTests
{
    private const string Profiles = """
        groups:
          common:
            apps: [Ghostty]
            manual: {login: Sign in}
            wishes: {screenshots: Automate screenshots}
          dev:
            cli: [{id: jq, os: macos, stage: 2, note: Filter, setup-check: ready, setup-launch: start, setup-wait: true}]
        profiles:
          home: {includes: [common]}
          work: {includes: [common, dev]}
        """;

    [TestMethod]
    public void Validation_lists_profiles_and_preserves_typed_package_choices()
    {
        var result = SpecLoader.Parse(Profiles);
        result.Diagnostics.Should().BeEmpty();
        result.Profiles.Should().Equal("home", "work");
        var work = ProfileComposer.Preview(Profiles, "work", TargetOs.MacOS);
        work.Items.Select(i => i.Kind).Should().BeEquivalentTo(new[] { ItemKind.Package, ItemKind.Manual, ItemKind.Wish, ItemKind.Package });
        var jq = work.Items.Single(i => i.Key == "cli.jq");
        jq.Choice.Should().Be(new ProfileComposer.PackageChoice("jq", 2, "Filter", "ready", "start", true));
        jq.Locations.Single().Line.Should().Be(7);
        ProfileComposer.Preview(Profiles, "home", TargetOs.MacOS).Items.Should().NotContain(i => i.Key == jq.Key);
        ProfileComposer.Preview(Profiles, "work", TargetOs.Windows).Items.Should().NotContain(i => i.Key == jq.Key);
    }

    [TestMethod]
    [DataRow("items:")]
    [DataRow("# old file\nitems: []")]
    [DataRow("{'items': [{id: a, kind: manual}]}")]
    [DataRow("groups: {}\nprofiles: {p: {includes: []}}\nitems: []")]
    public void Legacy_and_mixed_documents_explain_the_required_format(string yaml)
    {
        var result = SpecLoader.Parse(yaml);
        result.Ok.Should().BeFalse();
        result.Profiles.Should().BeEmpty();
        var error = result.Diagnostics.Should().ContainSingle().Which;
        error.Message.Should().Contain("items:").And.Contain("groups:").And.Contain("profiles:").And.Contain("preview");
        error.Location!.Value.Line.Should().Be(yaml.Split('\n').Length);
    }

    [TestMethod]
    [DataRow("setup-launch: start")]
    [DataRow("setup-check: ' '")]
    [DataRow("setup-check: probe, setup-launch: ''")]
    [DataRow("setup-wait: true")]
    [DataRow("setup-check: probe, setup-wait: yes")]
    public void Setup_commands_need_a_check_and_valid_values(string fields)
    {
        var result = SpecLoader.Parse($"groups: {{base: {{apps: [{{id: app, {fields}}}]}}}}\nprofiles: {{p: {{includes: [base]}}}}");
        result.Diagnostics.Should().Contain(d => d.Message.Contains("setup-"));
    }

    [TestMethod]
    public void Unknown_fields_and_missing_groups_are_reported_together_at_their_lines()
    {
        var result = SpecLoader.Parse("""
            groups:
              base:
                cli: [{id: jq, ntoe: typo}]
                manual: {task: {setup-check: probe}}
            profiles:
              home: {includes: [missing]}
            """);
        result.Ok.Should().BeFalse();
        result.Diagnostics.Should().Contain(d => d.Location!.Value.Line == 3 && d.Message.Contains("ntoe"));
        result.Diagnostics.Should().Contain(d => d.Location!.Value.Line == 4 && d.Message.Contains("manual"));
        result.Diagnostics.Should().Contain(d => d.Location!.Value.Line == 6 && d.Message.Contains("missing"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("- just a list")]
    [DataRow("groups: {}\nprofiles: {}")]
    [DataRow("profiles: {demo: {includes: []}}")]
    [DataRow("groups: {}\nprofiles: {demo: {includes: demo}}")]
    [DataRow("groups: {}\nprofiles: {demo: {includes: []}}\n---\ngroups: {}")]
    [DataRow("groups: {}\ngroups: {}\nprofiles: {demo: {includes: []}}")]
    [DataRow("groups: [\nprofiles: {}")]
    public void Structural_mistakes_have_locations(string yaml)
    {
        var result = SpecLoader.Parse(yaml);
        result.Ok.Should().BeFalse();
        result.Diagnostics.Should().Contain(d => d.Severity == DiagnosticSeverity.Error && d.Location != null);
    }

    [TestMethod]
    public void Validation_resolves_even_the_unselected_profiles()
    {
        var result = SpecLoader.Parse("""
            groups:
              home: {manual: {login: Personal}}
              office: {manual: {login: Company}}
            profiles:
              personal: {includes: [home]}
              work: {includes: [home, office]}
            """);
        result.Ok.Should().BeFalse();
        result.Diagnostics.Should().Contain(d => d.Message.Contains("manual.login"));
    }

    [TestMethod]
    public async Task Loads_through_the_transport_and_reports_a_missing_file()
    {
        const string path = "/repo/hermitcrab.yaml";
        var transport = new FakeTransport().WithFile(path, Profiles);
        var result = await SpecLoader.LoadAsync(transport, path);
        result.Source.Should().Be(path);
        result.Profiles.Should().Equal("home", "work");
        var missing = await SpecLoader.LoadAsync(transport, "/elsewhere/hermitcrab.yaml");
        missing.Ok.Should().BeFalse();
        missing.Diagnostics.Single().Message.Should().Contain("/elsewhere/hermitcrab.yaml");
        transport.Calls.Should().BeEmpty();
    }
}
