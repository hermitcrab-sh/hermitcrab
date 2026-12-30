using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileComposerTests
{
    private const string Example = """
        groups:
          base:
            apps: [vscode, chrome]
            cli: [git]

          development:
            apps: [docker]
            cli: [ripgrep, jq]
            toolchains:
              node: { version: "24", via: fnm }
              python: { version: "3.14", via: mise }
            fonts: ["fonts/JetBrains Mono"]
            dotfiles: [.gitconfig]
            settings:
              windows:
                show-file-extensions: true
              macos:
                show-hidden-files: true

          dotnet:
            apps: [rider]
            toolchains:
              dotnet: { version: "10", via: official }

          privacy:
            settings:
              windows:
                advertising-id: false

          work:
            apps: [teams, slack]
            folders:
              documents: 'C:\Work\Documents'
            manual:
              vpn-login: Sign in to the company VPN
            wishes:
              vpn-automation: Automate VPN setup

        profiles:
          personal:
            includes: [base, development, dotnet, privacy]
          office:
            includes: [base, development, dotnet, privacy, work]
            overrides:
              toolchains:
                node: { version: "22", via: fnm }
          lightweight:
            includes: [base]
            excludes: [apps.chrome]
        """;

    private static ProfilePreview Preview(string yaml, string? profile = null, TargetOs os = TargetOs.Windows) =>
        ProfileComposer.Preview(yaml, profile, os);

    private static ProfileEntry Item(ProfilePreview preview, string key) => preview.Items.Single(i => i.Key == key);

    [TestMethod]
    public void Office_on_Windows_includes_every_kind_and_explains_the_Node_override()
    {
        var result = Preview(Example, "office");
        result.Diagnostics.Should().BeEmpty();
        result.SelectedProfile.Should().Be("office");
        result.Groups.Should().Equal("base", "development", "dotnet", "privacy", "work");
        result.Profiles.Keys.Should().Equal("personal", "office", "lightweight");
        result.Profiles["office"].Should().Equal(result.Groups);
        result.Items.Select(i => i.Kind).Distinct().Should().BeEquivalentTo(Enum.GetValues<ItemKind>());
        result.Items.Select(i => i.Key).Should().BeEquivalentTo(
            "apps.vscode", "apps.chrome", "apps.docker", "apps.rider", "apps.teams", "apps.slack",
            "cli.git", "cli.ripgrep", "cli.jq", "toolchains.node", "toolchains.python", "toolchains.dotnet",
            "fonts.fonts/JetBrains Mono", "dotfiles..gitconfig", "settings.windows.show-file-extensions",
            "settings.windows.advertising-id", "folders.documents", "manual.vpn-login", "wishes.vpn-automation");
        Item(result, "folders.documents").Value.Should().Be(@"C:\Work\Documents");
        Item(result, "manual.vpn-login").Value.Should().Be("Sign in to the company VPN");
        Item(result, "wishes.vpn-automation").Value.Should().Be("Automate VPN setup");
        Item(result, "settings.windows.show-file-extensions").Value.Should().Be("true");
        Item(result, "settings.windows.advertising-id").Value.Should().Be("false");
        Item(result, "toolchains.dotnet").Value.Should().Contain("10 via official");
        Item(result, "toolchains.python").Value.Should().Contain("3.14 via mise");
        var node = Item(result, "toolchains.node");
        node.Value.Should().Contain("22 via fnm");
        node.Groups.Should().Equal("development");
        node.Override.Should().Contain("office").And.Contain("22").And.Contain("development").And.Contain("24");
        node.Locations.Should().HaveCount(2);
        var original = result.GroupItems["development"].Single(i => i.Key == node.Key);
        original.Value.Should().Contain("24 via fnm");
        original.Override.Should().BeNull();
        original.Locations.Should().Equal(node.Locations[0]);
    }

    [TestMethod]
    public void Default_preview_is_personal_and_Mac_filters_only_the_effective_items()
    {
        var result = Preview(Example, os: TargetOs.MacOS);
        result.Diagnostics.Should().BeEmpty();
        result.SelectedProfile.Should().Be("personal");
        Item(result, "toolchains.node").Value.Should().Contain("24 via fnm");
        Item(result, "toolchains.node").Override.Should().BeNull();
        Item(result, "dotfiles..gitconfig").Groups.Should().Equal("development");
        result.Items.Where(i => i.Kind == ItemKind.Setting).Select(i => i.Key).Should().Equal("settings.macos.show-hidden-files");
        result.Items.Should().NotContain(i => i.Groups.Contains("work"));
        result.GroupItems["work"].Should().Contain(i => i.Key == "folders.documents");
        result.GroupItems["development"].Where(i => i.Kind == ItemKind.Setting).Select(i => i.Key)
            .Should().Equal("settings.windows.show-file-extensions", "settings.macos.show-hidden-files");
        var office = Preview(Example, "office", TargetOs.MacOS);
        office.Diagnostics.Should().BeEmpty();
        office.Items.Should().NotContain(i => i.Kind == ItemKind.Folder);
        Item(office, "manual.vpn-login").Groups.Should().Equal("work");
        var light = Preview(Example, "lightweight");
        light.Diagnostics.Should().BeEmpty();
        light.Items.Select(i => i.Key).Should().Equal("apps.vscode", "cli.git");
        light.GroupItems["base"].Should().Contain(i => i.Key == "apps.chrome");
    }

    [TestMethod]
    public void Reordering_includes_never_picks_a_winner_and_exclusions_remove_all_contributors()
    {
        const string yaml = """
            groups:
              b: { cli: [git], dotfiles: [.gitconfig], manual: { login: first } }
              a: { cli: [git], dotfiles: [.gitconfig], manual: { login: second } }
            profiles:
              p: { includes: [b, a] }
              r: { includes: [b, a], excludes: [dotfiles..gitconfig, cli.git, manual.login] }
            """;
        var first = Preview(yaml);
        var reordered = Preview(yaml.Replace("p: { includes: [b, a]", "p: { includes: [a, b]", StringComparison.Ordinal));
        first.Items.Should().BeEquivalentTo(reordered.Items, o => o.WithStrictOrdering());
        first.Items.Select(i => i.Key).Should().Equal("cli.git", "dotfiles..gitconfig");
        Item(first, "cli.git").Groups.Should().Equal("a", "b");
        Item(first, "cli.git").Locations.Should().Equal(new SourceLocation(3, 14), new SourceLocation(2, 14));
        first.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("manual.login")
            .And.Contain("a (3:").And.Contain("b (2:").And.Contain("first").And.Contain("second");
        first.Diagnostics.Should().Equal(reordered.Diagnostics);
        var excluded = Preview(yaml, "r");
        excluded.Diagnostics.Should().BeEmpty();
        excluded.Items.Should().BeEmpty();
    }

    [TestMethod]
    public void Typed_choices_merge_by_value_but_strings_and_distinct_large_numbers_stay_distinct()
    {
        const string yaml = """
            groups:
              a:
                settings:
                  windows: { enabled: true, hidden: FALSE, size: 2, ratio: -0.25, count: 9007199254740992 }
              b:
                settings:
                  windows: { enabled: True, hidden: false, size: 2.0, ratio: -25e-2, count: 9007199254740993 }
              text:
                settings:
                  windows: { enabled: "True", size: "2.0" }
            profiles:
              together: { includes: [b, a] }
              strings: { includes: [b, text] }
            """;
        var together = Preview(yaml);
        together.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("count");
        together.Items.Should().HaveCount(4).And.OnlyContain(i => i.Groups.Count == 2);
        Item(together, "settings.windows.enabled").Value.Should().Be("true");
        Item(together, "settings.windows.size").Value.Should().Be("2");
        Item(together, "settings.windows.ratio").Value.Should().Be("-0.25");
        var strings = Preview(yaml, "strings");
        strings.Diagnostics.Should().HaveCount(2);
        strings.Diagnostics.Should().Contain(d => d.Message.Contains("\"True\""));
        strings.Diagnostics.Should().Contain(d => d.Message.Contains("\"2.0\""));
    }

    [TestMethod]
    public void Settings_are_typed_OS_scoped_and_can_be_overridden_one_profile_at_a_time()
    {
        const string yaml = """
            groups:
              a:
                settings:
                  windows: { show: true, size: 2 }
                  linux: { font.size: 12 }
                  macos:
                    company-dock:
                      check: .hermitcrab/settings/check-company-dock.sh
                      apply: .hermitcrab/settings/set-company-dock.sh
                      note: Keep the support tools in the Dock
              b: { settings: { windows: { show: "true", size: "2" } } }
            profiles:
              conflict: { includes: [a, b] }
              chosen:
                includes: [a, b]
                excludes: [settings.windows.size, settings.linux.font.size]
                overrides: { settings: { windows: { show: false } } }
            """;
        var conflicts = Preview(yaml);
        conflicts.Items.Should().BeEmpty();
        conflicts.Diagnostics.Should().HaveCount(2);
        conflicts.Diagnostics.Should().Contain(d => d.Message.Contains("\"true\"") && d.Message.Contains("= true"));
        var result = Preview(yaml, "chosen");
        result.Diagnostics.Should().BeEmpty();
        var show = result.Items.Should().ContainSingle().Which;
        show.Value.Should().Be("false");
        show.Groups.Should().Equal("a", "b");
        show.Override.Should().Contain("chosen");
        var mac = Preview(yaml, os: TargetOs.MacOS);
        mac.Diagnostics.Should().BeEmpty();
        mac.Items.Should().ContainSingle().Which.Value.Should().Contain(".hermitcrab/settings/check-company-dock.sh")
            .And.Contain(".hermitcrab/settings/set-company-dock.sh").And.Contain("Keep the support tools in the Dock");
        Preview(yaml, os: TargetOs.Linux).Items.Should().ContainSingle().Which.Value.Should().Be("12");
        Preview(yaml, "chosen", TargetOs.Linux).Items.Should().BeEmpty();
    }

    [TestMethod]
    public void Target_checks_run_only_on_effective_toolchains()
    {
        const string yaml = """
            groups:
              g:
                toolchains:
                  node: { version: "22", via: official }
                  python: { version: 3.14.1, via: official }
            profiles:
              original: { includes: [g] }
              fixed:
                includes: [g]
                excludes: [toolchains.python]
                overrides: { toolchains: { node: { version: "24", via: fnm } } }
            """;
        Preview(yaml, os: TargetOs.MacOS).Diagnostics.Should().BeEmpty();
        Preview(yaml).Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("node").And.Contain("Windows");
        var linux = Preview(yaml, os: TargetOs.Linux);
        linux.Diagnostics.Should().HaveCount(2);
        linux.Items.Should().BeEmpty();
        var fixedProfile = Preview(yaml, "fixed", TargetOs.Linux);
        fixedProfile.Diagnostics.Should().BeEmpty();
        fixedProfile.Items.Should().ContainSingle().Which.Value.Should().Contain("24 via fnm").And.Contain("implicit default");
    }

    [TestMethod]
    public void Side_by_side_installs_merge_by_ID_and_check_defaults_after_overrides_and_exclusions()
    {
        const string yaml = """
            groups:
              old: { toolchains: { node-22: { runtime: node, version: "22", via: fnm } } }
              same: { toolchains: { node-22: { via: fnm, version: "22", runtime: node } } }
              current: { toolchains: { node-24: { runtime: node, version: "24", via: fnm, default: true } } }
              other: { toolchains: { node-22: { runtime: node, version: "22", via: mise } } }
              alias: { toolchains: { node: { runtime: node, version: "22", via: fnm, default: true } } }
            profiles:
              pair: { includes: [old, current, same] }
              conflict: { includes: [old, other] }
              replace:
                includes: [old, other, current]
                overrides: { toolchains: { node-22: { runtime: node, version: "20", via: fnm } } }
              excluded: { includes: [old, other, current], excludes: [toolchains.node-22] }
              duplicate: { includes: [old, alias] }
              two: { includes: [current, alias] }
              none:
                includes: [old, current]
                overrides: { toolchains: { node-24: { runtime: node, version: "24", via: fnm } } }
              single: { includes: [old, current], excludes: [toolchains.node-24] }
            """;
        var pair = Preview(yaml);
        pair.Diagnostics.Should().BeEmpty();
        pair.Items.Should().HaveCount(2);
        Item(pair, "toolchains.node-22").Groups.Should().Equal("old", "same");
        Item(pair, "toolchains.node-22").Value.Should().NotContain("default");
        Item(pair, "toolchains.node-24").Value.Should().Contain("default");
        Preview(yaml, "conflict").Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("Conflicting");
        var replaced = Preview(yaml, "replace");
        replaced.Diagnostics.Should().BeEmpty();
        Item(replaced, "toolchains.node-22").Value.Should().Contain("20 via fnm");
        Preview(yaml, "excluded").Diagnostics.Should().BeEmpty();
        Preview(yaml, "duplicate").Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("Duplicate installation");
        Preview(yaml, "two").Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("exactly one");
        Preview(yaml, "none").Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("exactly one");
        Preview(yaml, "single").Items.Should().ContainSingle().Which.Value.Should().Contain("implicit default");
    }

    [TestMethod]
    public void Mixed_installers_across_IDs_name_each_origin_and_can_be_resolved_by_profile()
    {
        const string yaml = """
            groups:
              base: { toolchains: { old: { runtime: node, version: "22", via: mise } } }
              shared: { toolchains: { old: { runtime: node, version: "22", via: mise } } }
              dev: { toolchains: { node: { version: "24", via: fnm, default: true } } }
            profiles:
              mixed: { includes: [dev, shared, base] }
              exclude: { includes: [base, dev], excludes: [toolchains.node] }
              choose:
                includes: [base, dev]
                overrides: { toolchains: { old: { runtime: node, version: "22", via: fnm } } }
              mismatch:
                includes: [base, dev]
                overrides: { toolchains: { node: { version: "20", via: fnm } } }
            """;
        var mixed = Preview(yaml);
        var conflict = mixed.Diagnostics.Should().ContainSingle().Which;
        conflict.Severity.Should().Be(DiagnosticSeverity.Error);
        conflict.Location.Should().Be(Item(mixed, "toolchains.node").Locations.Single());
        conflict.Message.Should().Contain("Conflicting installers").And.Contain("toolchains.old").And.Contain("via mise")
            .And.Contain("base (2:").And.Contain("shared (3:").And.Contain("toolchains.node")
            .And.Contain("via fnm").And.Contain("dev (4:");
        var excluded = Preview(yaml, "exclude");
        excluded.Diagnostics.Should().BeEmpty();
        excluded.Items.Should().ContainSingle().Which.Value.Should().Contain("22 via mise (implicit default)");
        var chosen = Preview(yaml, "choose");
        chosen.Diagnostics.Should().BeEmpty();
        chosen.Items.Should().HaveCount(2).And.OnlyContain(i => i.Value.Contains("via fnm"));
        Item(chosen, "toolchains.old").Override.Should().Contain("base").And.Contain("via mise");
        Preview(yaml, "mismatch").Diagnostics.Should().ContainSingle().Which.Message.Should()
            .Contain("profile mismatch override (").And.Contain("20 via fnm").And.Contain("base (2:");
    }

    [TestMethod]
    public void Mise_defaults_are_independent_per_runtime_after_overrides_and_exclusions()
    {
        const string yaml = """
            groups:
              legacy:
                toolchains:
                  node-22: { runtime: node, version: "22", via: mise, default: false }
                  py-313: { runtime: python, version: "3.13", via: mise, default: true }
              current:
                toolchains:
                  node: { version: "24", via: mise, default: true }
                  python: { version: "3.14", via: mise }
                  dotnet: { version: "10", via: official }
            profiles:
              both: { includes: [legacy, current] }
              single: { includes: [legacy, current], excludes: [toolchains.node, toolchains.py-313] }
              invalid:
                includes: [legacy, current]
                overrides:
                  toolchains:
                    node: { version: "24", via: mise }
                    python: { version: "3.14", via: mise, default: true }
            """;
        var both = Preview(yaml);
        both.Diagnostics.Should().BeEmpty();
        both.Items.Where(i => i.Value.Contains("default")).Select(i => i.Key)
            .Should().Equal("toolchains.node", "toolchains.py-313");
        var single = Preview(yaml, "single");
        single.Diagnostics.Should().BeEmpty();
        single.Items.Where(i => i.Value.Contains("implicit default")).Select(i => i.Key)
            .Should().Equal("toolchains.node-22", "toolchains.python");
        Item(single, "toolchains.dotnet").Value.Should().NotContain("default");
        var invalid = Preview(yaml, "invalid");
        invalid.Diagnostics.Should().HaveCount(2);
        invalid.Diagnostics.Should().OnlyContain(d => d.Message.Contains("via mise") && d.Message.Contains("exactly one")
            && d.Message.Contains("profile invalid override") && d.Message.Contains("legacy ("));
        invalid.Diagnostics.Should().Contain(d => d.Message.Contains("toolchains.node-22") && d.Message.Contains("node versions"));
        invalid.Diagnostics.Should().Contain(d => d.Message.Contains("toolchains.py-313") && d.Message.Contains("python versions"));
    }

    [TestMethod]
    public void Official_Go_requires_one_system_version_after_profile_exceptions_but_mise_allows_several()
    {
        const string yaml = """
            groups:
              base: { toolchains: { go: { version: "1.26", via: official } } }
              dev: { toolchains: { go-next: { runtime: go, version: 1.27.1, via: official } } }
            profiles:
              both: { includes: [dev, base] }
              reversed: { includes: [base, dev] }
              exclude: { includes: [base, dev], excludes: [toolchains.go] }
              managed:
                includes: [base, dev]
                overrides:
                  toolchains:
                    go: { version: "1.26", via: mise }
                    go-next: { runtime: go, version: latest, via: mise, default: true }
            """;
        var both = Preview(yaml);
        both.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("one official Go")
            .And.Contain("toolchains.go ").And.Contain("toolchains.go-next").And.Contain("base (2:").And.Contain("dev (3:");
        Preview(yaml, "reversed").Diagnostics.Should().Equal(both.Diagnostics);
        var excluded = Preview(yaml, "exclude");
        excluded.Diagnostics.Should().BeEmpty();
        excluded.Items.Should().ContainSingle().Which.Value.Should().Contain("1.27.1");
        var managed = Preview(yaml, "managed");
        managed.Diagnostics.Should().BeEmpty();
        managed.Items.Should().HaveCount(2);
        Item(managed, "toolchains.go-next").Value.Should().Contain("latest via mise (default)");
    }

    private const string OfficialRust = """
        groups:
          base: { toolchains: { rust: { version: stable, via: official } } }
          dev: { toolchains: { rust-next: { runtime: rust, version: nightly, via: official } } }
        profiles:
          both: { includes: [dev, base] }
          reversed: { includes: [base, dev] }
          exclude: { includes: [base, dev], excludes: [toolchains.rust-next] }
          replace:
            includes: [base, dev]
            overrides: { toolchains: { rust-next: { runtime: go, version: "1.26", via: mise } } }
        """;

    [TestMethod]
    [DataRow(TargetOs.MacOS)]
    [DataRow(TargetOs.Linux)]
    public void Official_Rust_allows_one_effective_version_regardless_of_group_order(TargetOs os)
    {
        var both = Preview(OfficialRust, "both", os);
        var conflict = both.Diagnostics.Should().ContainSingle().Which;
        conflict.Severity.Should().Be(DiagnosticSeverity.Error);
        conflict.Location.Should().Be(Item(both, "toolchains.rust").Locations.Single());
        conflict.Message.Should().Contain("one official Rust version")
            .And.Contain("toolchains.rust = rust stable").And.Contain("base (2:")
            .And.Contain("toolchains.rust-next = rust nightly").And.Contain("dev (3:");
        Preview(OfficialRust, "reversed", os).Diagnostics.Should().Equal(both.Diagnostics);

        var excluded = Preview(OfficialRust, "exclude", os);
        excluded.Diagnostics.Should().BeEmpty();
        excluded.Items.Should().ContainSingle().Which.Value.Should().Contain("rust stable");
        var replaced = Preview(OfficialRust, "replace", os);
        replaced.Diagnostics.Should().BeEmpty();
        Item(replaced, "toolchains.rust-next").Value.Should().Contain("go 1.26 via mise");
        Item(replaced, "toolchains.rust").Value.Should().Contain("rust stable");
    }

    [TestMethod]
    public void Windows_official_Rust_still_requires_stable()
    {
        var result = Preview(OfficialRust);
        result.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("nightly").And.Contain("Windows");
        result.Items.Should().ContainSingle().Which.Value.Should().Contain("rust stable");
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS)]
    [DataRow(TargetOs.Linux)]
    [DataRow(TargetOs.Windows)]
    public void Mise_Rust_and_official_dotnet_still_allow_side_by_side_versions(TargetOs os)
    {
        const string yaml = """
            groups:
              dev:
                toolchains:
                  rust: { version: stable, via: mise, default: true }
                  rust-next: { runtime: rust, version: nightly, via: mise }
                  dotnet: { version: "10", via: official }
                  dotnet-9: { runtime: dotnet, version: "9", via: official }
            profiles:
              all: { includes: [dev] }
            """;
        var result = Preview(yaml, os: os);
        result.Diagnostics.Should().BeEmpty();
        result.Items.Should().HaveCount(4);
        Item(result, "toolchains.rust").Value.Should().Contain("default");
        Item(result, "toolchains.rust-next").Value.Should().NotContain("default");
    }

    [TestMethod]
    public void Unmatched_exclusions_warn_at_the_typo_but_other_OS_declarations_still_match()
    {
        const string yaml = """
            groups:
              base: { apps: [chrome], settings: { windows: { show: true } } }
              unused: { apps: [chrom] }
            profiles:
              p:
                includes: [base]
                excludes: [apps.chrom, settings.windows.show]
            """;
        var result = Preview(yaml, os: TargetOs.MacOS);
        var warning = result.Diagnostics.Should().ContainSingle().Which;
        warning.Severity.Should().Be(DiagnosticSeverity.Warning);
        warning.Message.Should().Contain("apps.chrom");
        warning.Location.Should().Be(new SourceLocation(7, 16));
        result.Items.Should().ContainSingle().Which.Key.Should().Be("apps.chrome");
    }

    [TestMethod]
    public void Unknown_names_are_diagnosed_without_falling_back_to_a_different_profile()
    {
        const string yaml = """
            profiles:
              first: { includes: [missing] }
            groups: {}
            """;
        var result = Preview(yaml);
        var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Location.Should().Be(new SourceLocation(2, 23));
        diagnostic.Message.Should().Contain("missing").And.Contain("first");
        var unknown = Preview(Example, "absent");
        unknown.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("absent");
        unknown.SelectedProfile.Should().BeNull();
        unknown.Items.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("groups: {}", true)]
    [DataRow("{'profiles': []}", true)]
    [DataRow("items: []\n# groups: {}", false)]
    [DataRow("x: { profiles: {} }", false)]
    [DataRow("groups: [", true)]
    [DataRow("notes: [\ngroups: {}", true)]
    [DataRow("{\"groups\":{\"dev\":{}}", true)]
    [DataRow("{\n  \"profiles\": {\"p\": {\"includes\": []}}\n", true)]
    [DataRow("{\"meta\":{\"items\":[1,2]},\"profiles\":{", true)]
    [DataRow("{\"meta\":{\"groups\":{}}", false)]
    [DataRow("{\"items\":[{\"profiles\":{}}", false)]
    [DataRow("{\"name\":\"groups\",\"other\":{", false)]
    [DataRow("profiles:\n  broken: [", true)]
    [DataRow("---\n'groups':\n  base: { cli: [git", true)]
    [DataRow("\"profiles\": [", true)]
    [DataRow("items:\n  - groups: [", false)]
    [DataRow("items: [\n# profiles: {}", false)]
    [DataRow("items: [\n{\"groups\":{\"bad\":\"unfinished", false)]
    [DataRow("metadata:\n  groups: [", false)]
    [DataRow("", false)]
    public void Routing_looks_only_at_top_level_keys(string yaml, bool expected) =>
        ProfileComposer.IsComposition(yaml).Should().Be(expected);

    [TestMethod]
    [DataRow("""{"groups":{"base":{"cli":["git]}}}""")]
    [DataRow(" notes: x\ngroups: {}\nprofiles: {}")]
    [DataRow(" notes: x\nprofiles: {}")]
    public void Broken_composition_still_routes_to_preview_diagnostics(string yaml)
    {
        ProfileComposer.IsComposition(yaml).Should().BeTrue();
        HasError(yaml);
    }

    [TestMethod]
    [DataRow("go: { version: latest, via: official }")]
    [DataRow("go-next: { runtime: go, version: '1.27.1.2', via: official }")]
    [DataRow("python: { version: '3.14; rm x', via: mise }")]
    [DataRow("rust: { version: '-nightly', via: official }")]
    [DataRow("node: { version: 24, via: fnm }")]
    [DataRow("python: { version: 3.14, via: mise }")]
    [DataRow("node: { runtime: go, version: '22', via: fnm }")]
    [DataRow("node-22: { version: '22', via: fnm }")]
    [DataRow("x: { runtime: unknown, version: '22', via: mise }")]
    [DataRow("python: { version: '3.14', via: fnm }")]
    [DataRow("node: { version: '24', via: nvm }")]
    [DataRow("node: { version: '24', via: mise, default: 'false' }")]
    [DataRow("python: { version: '3.14', via: official, default: false }")]
    [DataRow("python: { version: '3.14', via: official, default: true }")]
    [DataRow("node: { version: '24', via: fnm, default: 'true' }")]
    [DataRow("node: { version: '24', via: fnm, stage: 1 }")]
    [DataRow("node: { version: '24' }")]
    [DataRow("node: { via: fnm }")]
    public void Toolchain_fields_are_checked_at_source(string fields) =>
        HasError("groups:\n  g:\n    toolchains:\n      " + fields + "\nprofiles: { p: { includes: [g] } }");

    [TestMethod]
    [DataRow("")]
    [DataRow("[]")]
    [DataRow("groups: [")]
    [DataRow("notes: [\ngroups: {}")]
    [DataRow("groups: {}\n---\nprofiles: {}")]
    [DataRow("items: []")]
    [DataRow("groups: {}\nprofiles: {}")]
    [DataRow("groups: {}\nprofiles: { p: { includes: [] } }\nitems: []")]
    [DataRow("groups: { g: {}, g: {} }\nprofiles: { p: { includes: [] } }")]
    [DataRow("groups: { g: { typo: [] } }\nprofiles: { p: { includes: [] } }")]
    [DataRow("groups: { g: { apps: [null] } }\nprofiles: { p: { includes: [g] } }")]
    [DataRow("groups: { g: { cli: git } }\nprofiles: { p: { includes: [g] } }")]
    [DataRow("groups: { g: { settings: { win: {} } } }\nprofiles: { p: { includes: [g] } }")]
    [DataRow("groups: { g: { settings: { windows: { x: { check: file } } } } }\nprofiles: { p: { includes: [g] } }")]
    [DataRow("groups: { g: { settings: { windows: { x: { check: a, apply: b, run: c } } } } }\nprofiles: { p: { includes: [g] } }")]
    [DataRow("groups: { g: { manual: { x: 1 } } }\nprofiles: { p: { includes: [g] } }")]
    [DataRow("groups: {}\nprofiles: { p: { includes: [], typo: [] } }")]
    [DataRow("groups: {}\nprofiles: { p: { excludes: [apps.foo] } }")]
    [DataRow("groups: {}\nprofiles: { p: { includes: [], excludes: [settings.show] } }")]
    [DataRow("groups: {}\nprofiles: { p: { includes: [], excludes: [apps.x], overrides: { apps: [x] } } }")]
    public void Invalid_input_yields_source_errors(string yaml) => HasError(yaml);

    private static void HasError(string yaml)
    {
        var diagnostics = Preview(yaml).Diagnostics;
        diagnostics.Should().NotBeEmpty();
        diagnostics.Should().OnlyContain(d => d.Severity == DiagnosticSeverity.Error && d.Location != null);
    }
}
