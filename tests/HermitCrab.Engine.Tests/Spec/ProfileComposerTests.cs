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
              node: { via: fnm, versions: ["24"] }
              python: { via: mise, versions: ["3.14"] }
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
              dotnet: { via: official, versions: ["10"] }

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
                node: { via: fnm, versions: ["22"] }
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
                  node: { via: official, versions: ["22"] }
                  python: { via: official, versions: [3.14.1] }
            profiles:
              original: { includes: [g] }
              fixed:
                includes: [g]
                excludes: [toolchains.python]
                overrides: { toolchains: { node: { via: fnm, versions: ["24"] } } }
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
    public void Merging_unions_versions_and_keeps_all_origins_and_original_declarations()
    {
        const string yaml = """
            groups:
              a: { toolchains: { node: { via: fnm, versions: ["22", "24"], default: "24" } } }
              b: { toolchains: { node: { via: fnm, versions: ["24", "26"], default: "24" } } }
              c: { toolchains: { node: { via: fnm, versions: ["22"] } } }
            profiles:
              all: { includes: [c, b, a, a] }
              reversed: { includes: [a, b, c] }
              sole: { includes: [c] }
            """;
        var result = Preview(yaml);
        result.Diagnostics.Should().BeEmpty();
        var node = result.Items.Should().ContainSingle().Which;
        node.Key.Should().Be("toolchains.node");
        node.Value.Should().Be("22, 24, 26 via fnm (default 24)");
        node.Groups.Should().Equal("a", "b", "c");
        node.Locations.Select(l => l.Line).Should().Equal(2, 3, 4);
        result.GroupItems["b"].Single().Value.Should().Be("24, 26 via fnm (default 24)");
        result.GroupItems["c"].Single().Value.Should().Be("22 via fnm");
        Preview(yaml, "reversed").Items.Should().BeEquivalentTo(result.Items, o => o.WithStrictOrdering());
        Preview(yaml, "sole").Items.Single().Value.Should().Be("22 via fnm (implicit default 22)");
    }

    [TestMethod]
    [DataRow("fnm")]
    [DataRow("mise")]
    public void Defaults_are_checked_only_after_merging_and_exceptions(string via)
    {
        var yaml = """
            groups:
              a: { toolchains: { node: { via: fnm, versions: ["22"] } } }
              b: { toolchains: { node: { via: fnm, versions: ["24"] } } }
              c: { toolchains: { node: { via: fnm, versions: ["22"], default: "22" } } }
              d: { toolchains: { node: { via: fnm, versions: ["24"], default: "24" } } }
              pair: { toolchains: { node: { via: fnm, versions: ["22", "24"] } } }
            profiles:
              missing: { includes: [a, b] }
              single: { includes: [a, c] }
              supplied: { includes: [pair, d] }
              conflict: { includes: [c, d] }
              reversed: { includes: [d, c] }
              excluded: { includes: [c, d], excludes: [toolchains.node] }
              chosen:
                includes: [d, c]
                overrides: { toolchains: { node: { via: fnm, versions: ["20"] } } }
              incomplete:
                includes: [c, d]
                overrides: { toolchains: { node: { via: fnm, versions: ["20", "22"] } } }
            """.Replace("fnm", via, StringComparison.Ordinal);
        var missing = Preview(yaml);
        missing.Items.Should().BeEmpty();
        missing.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("exactly one")
            .And.Contain("a (2:").And.Contain("b (3:").And.Contain(via);
        Preview(yaml, "single").Items.Single().Value.Should().Be($"22 via {via} (default 22)");
        var supplied = Preview(yaml, "supplied");
        supplied.Diagnostics.Should().BeEmpty();
        supplied.Items.Single().Value.Should().Be($"24, 22 via {via} (default 24)");
        var conflict = Preview(yaml, "conflict");
        conflict.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("toolchains.node")
            .And.Contain("c (4:").And.Contain("d (5:").And.Contain("default 22").And.Contain("default 24");
        Preview(yaml, "reversed").Diagnostics.Should().Equal(conflict.Diagnostics);
        var excluded = Preview(yaml, "excluded");
        excluded.Diagnostics.Should().BeEmpty();
        excluded.Items.Should().BeEmpty();
        var chosen = Preview(yaml, "chosen");
        chosen.Diagnostics.Should().BeEmpty();
        var entry = chosen.Items.Single();
        entry.Value.Should().Be($"20 via {via} (implicit default 20)");
        entry.Override.Should().Contain("c = 22").And.Contain("d = 24");
        entry.Locations.Select(l => l.Line).Should().Equal(4, 5, 16);
        Preview(yaml, "incomplete").Diagnostics.Single().Message.Should().Contain("profile incomplete override");
    }

    [TestMethod]
    public void Conflicting_installers_name_both_groups_unless_excluded_or_replaced()
    {
        const string yaml = """
            groups:
              base: { toolchains: { node: { via: fnm, versions: ["22"] } } }
              dev: { toolchains: { node: { via: mise, versions: ["22"] } } }
            profiles:
              mixed: { includes: [base, dev] }
              reversed: { includes: [dev, base] }
              excluded: { includes: [base, dev], excludes: [toolchains.node] }
              chosen:
                includes: [base, dev]
                overrides: { toolchains: { node: { via: mise, versions: ["24"] } } }
            """;
        var mixed = Preview(yaml);
        mixed.Items.Should().BeEmpty();
        mixed.Diagnostics.Single().Message.Should().Contain("Conflicting installers").And.Contain("toolchains.node")
            .And.Contain("base (2:").And.Contain("dev (3:").And.Contain("via fnm").And.Contain("via mise");
        Preview(yaml, "reversed").Diagnostics.Should().Equal(mixed.Diagnostics);
        var excluded = Preview(yaml, "excluded");
        excluded.Diagnostics.Should().BeEmpty();
        excluded.Items.Should().BeEmpty();
        var chosen = Preview(yaml, "chosen");
        chosen.Diagnostics.Should().BeEmpty();
        chosen.Items.Single().Value.Should().Be("24 via mise (implicit default 24)");
        chosen.Items.Single().Groups.Should().Equal("base", "dev");
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS)]
    [DataRow(TargetOs.Linux)]
    [DataRow(TargetOs.Windows)]
    public void Official_Go_and_Rust_limits_apply_to_effective_versions(TargetOs os)
    {
        const string yaml = """
            groups:
              base:
                toolchains:
                  go: { via: official, versions: ["1.26"] }
                  rust: { via: official, versions: [stable] }
              dev:
                toolchains:
                  go: { via: official, versions: [1.27.1] }
                  rust: { via: official, versions: [nightly] }
            profiles:
              both: { includes: [base, dev] }
              reversed: { includes: [dev, base] }
              exclude: { includes: [base, dev], excludes: [toolchains.go, toolchains.rust] }
              chosen:
                includes: [dev, base]
                overrides:
                  toolchains:
                    rust: { via: official, versions: [stable] }
                    go: { via: official, versions: [1.27.1] }
            """;
        var both = Preview(yaml, os: os);
        both.Items.Should().BeEmpty();
        both.Diagnostics.Should().HaveCount(2);
        both.Diagnostics[0].Message.Should().Contain("one official Go").And.Contain("base (4:").And.Contain("dev (8:");
        both.Diagnostics[1].Message.Should().Contain(os == TargetOs.Windows ? "Windows" : "one official Rust")
            .And.Contain("base (5:").And.Contain("dev (9:").And.Contain("nightly");
        Preview(yaml, "reversed", os).Diagnostics.Should().Equal(both.Diagnostics);
        var excluded = Preview(yaml, "exclude", os);
        excluded.Diagnostics.Should().BeEmpty();
        excluded.Items.Should().BeEmpty();
        var chosen = Preview(yaml, "chosen", os);
        chosen.Diagnostics.Should().BeEmpty();
        Item(chosen, "toolchains.rust").Value.Should().Be("stable via official");
        Item(chosen, "toolchains.go").Value.Should().Be("1.27.1 via official");
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS)]
    [DataRow(TargetOs.Linux)]
    [DataRow(TargetOs.Windows)]
    public void Mise_defaults_are_per_runtime_and_official_dotnet_allows_multiple_versions(TargetOs os)
    {
        const string yaml = """
            groups:
              dev:
                toolchains:
                  rust: { via: mise, versions: [stable, nightly], default: stable }
                  go: { via: mise, versions: ["1.27", latest], default: latest }
                  dotnet: { via: official, versions: ["9", "10"] }
                  python: { via: mise, versions: ["3.13", "3.14"], default: "3.14" }
            profiles:
              all: { includes: [dev] }
            """;
        var result = Preview(yaml, os: os);
        result.Diagnostics.Should().BeEmpty();
        result.Items.Should().HaveCount(4);
        Item(result, "toolchains.rust").Value.Should().Be("stable, nightly via mise (default stable)");
        Item(result, "toolchains.go").Value.Should().Be("1.27, latest via mise (default latest)");
        Item(result, "toolchains.dotnet").Value.Should().Be("9, 10 via official");
        Item(result, "toolchains.python").Value.Should().Be("3.13, 3.14 via mise (default 3.14)");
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
    [DataRow("apps: []", true)]
    [DataRow("[]", true)]
    [DataRow("- vscode", true)]
    [DataRow("apps: [", true)]
    [DataRow("[\"unfinished", true)]
    [DataRow("items: [{id: git, kind: package, profiles: [work]}]", false)]
    [DataRow("items: []\n# apps: [vscode]", false)]
    [DataRow("notes: |\n  apps: [git]", false)]
    [DataRow("metadata: {apps: []}", false)]
    [DataRow("metadata:\n  apps: [", false)]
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
    [DataRow("# {\"profiles\":{}\n{\"items\":[\"unfinished", false)]
    [DataRow("metadata:\n  groups: [", false)]
    [DataRow("", false)]
    public void Routing_looks_only_at_top_level_keys(string yaml, bool expected) =>
        ProfileComposer.IsComposition(yaml).Should().Be(expected);

    [TestMethod]
    [DataRow("""{"groups":{"base":{"cli":["git]}}}""")]
    [DataRow("# yaml-language-server: $schema=./hermitcrab.schema.json\n{\"groups\":{\"base\":{\"cli\":[\"git]}}}")]
    [DataRow("\uFEFF  # first\r\n\r\n# second\r\n--- # document\r\n  # third\r\n{\"profiles\":{\"p\":\"unfinished")]
    [DataRow(" notes: x\ngroups: {}\nprofiles: {}")]
    [DataRow(" notes: x\nprofiles: {}")]
    public void Broken_composition_still_routes_to_preview_diagnostics(string yaml)
    {
        ProfileComposer.IsComposition(yaml).Should().BeTrue();
        HasError(yaml);
    }

    [TestMethod]
    public void Default_must_belong_to_its_own_declaration_even_if_another_group_supplies_the_version()
    {
        const string yaml = """
            groups:
              a: { toolchains: { node: { via: fnm, versions: ["22"], default: "24" } } }
              b: { toolchains: { node: { via: fnm, versions: ["24"] } } }
            profiles: { demo: { includes: [a, b] } }
            """;
        var diagnostic = Preview(yaml).Diagnostics.Should().ContainSingle().Which;
        diagnostic.Message.Should().Contain("toolchains.node.default").And.Contain("this declaration");
        diagnostic.Location?.Line.Should().Be(2);
    }

    [TestMethod]
    public void Limits_apply_after_exceptions_even_for_a_single_declaration()
    {
        const string yaml = """
            groups:
              dev:
                toolchains:
                  go: { via: official, versions: ["1.26", "1.27"] }
                  rust: { via: official, versions: [stable, nightly] }
            profiles:
              both: { includes: [dev] }
              fixed:
                includes: [dev]
                excludes: [toolchains.go]
                overrides: { toolchains: { rust: { via: official, versions: [stable] } } }
            """;
        Preview(yaml, os: TargetOs.MacOS).Diagnostics.Should().HaveCount(2);
        var windows = Preview(yaml);
        windows.Diagnostics.Should().Contain(d => d.Message.Contains("nightly") && d.Message.Contains("Windows"));
        var fixedProfile = Preview(yaml, "fixed");
        fixedProfile.Diagnostics.Should().BeEmpty();
        fixedProfile.Items.Single().Value.Should().Be("stable via official");
        fixedProfile.GroupItems["dev"].Should().HaveCount(2);
    }

    [TestMethod]
    [DataRow("go: { via: official, versions: [latest] }")]
    [DataRow("go: { via: official, versions: ['1.27', '1.27.1.2'] }")]
    [DataRow("python: { via: mise, versions: ['3.14; rm x'] }")]
    [DataRow("rust: { via: official, versions: ['-nightly'] }")]
    [DataRow("node: { via: fnm, versions: [24] }")]
    [DataRow("python: { via: mise, versions: [3.14] }")]
    [DataRow("node: { via: fnm, versions: ['24', 25], default: '24' }")]
    [DataRow("node: { via: fnm, versions: [null] }")]
    [DataRow("node: { via: fnm, versions: [''] }")]
    [DataRow("node: { via: fnm, versions: [false] }")]
    [DataRow("node: { via: fnm, versions: ['22', '22'] }")]
    [DataRow("node: { via: fnm, versions: [] }")]
    [DataRow("node: { via: fnm, versions: '24' }")]
    [DataRow("node: { via: fnm, version: '24' }")]
    [DataRow("node: { via: fnm, runtime: node, versions: ['22'] }")]
    [DataRow("node-22: { via: fnm, runtime: node, versions: ['22'] }")]
    [DataRow("node-22: { via: fnm, versions: ['22'] }")]
    [DataRow("python: { via: fnm, versions: ['3.14'] }")]
    [DataRow("node: { via: nvm, versions: ['24'] }")]
    [DataRow("node: { via: mise, versions: ['24'], default: false }")]
    [DataRow("node: { via: fnm, versions: ['24'], default: true }")]
    [DataRow("node: { via: fnm, versions: ['24'], default: 24 }")]
    [DataRow("node: { via: fnm, versions: ['24'], default: '22' }")]
    [DataRow("python: { via: official, versions: ['3.14'], default: '3.14' }")]
    [DataRow("node: { via: fnm, versions: ['24'], stage: 1 }")]
    [DataRow("node: { versions: ['24'] }")]
    [DataRow("node: { via: fnm }")]
    [DataRow("node: { via: fnm, versions: ['22'] }\n      node: { via: fnm, versions: ['24'] }")]
    public void Toolchain_fields_are_checked_at_source(string fields) =>
        HasError("groups:\n  g:\n    toolchains:\n      " + fields + "\nprofiles: { p: { includes: [g] } }");

    [TestMethod]
    [DataRow("")]
    [DataRow("{}")]
    [DataRow("apps: git")]
    [DataRow("- {id: git, kind: package}")]
    [DataRow("apps: [null]")]
    [DataRow("apps: []\nprofiles: {p: {}}")]
    [DataRow("apps: []\nitems: []")]
    [DataRow("profiles: {p: {includes: [missing]}}")]
    [DataRow("profiles: {p: {apps: [git], overrides: {apps: [git]}}}")]
    [DataRow("profiles: {p: {cli: [git], excludes: [cli.git]}}")]
    [DataRow("profiles: {p: {cli: [git], typo: []}}")]
    [DataRow("profiles: {p: {apps: [git, {id: git, stage: 4}]}}")]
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
    [DataRow("groups: {}\nprofiles: { p: { includes: null } }")]
    [DataRow("groups: {}\nprofiles: { p: { includes: [], excludes: [toolchains.node-22] } }")]
    [DataRow("groups: {}\nprofiles: { p: { includes: [], excludes: [settings.show] } }")]
    [DataRow("groups: {}\nprofiles: { p: { includes: [], excludes: [apps.x], overrides: { apps: [x] } } }")]
    public void Invalid_input_yields_source_errors(string yaml) => HasError(yaml);

    [TestMethod]
    [DataRow("[]")]
    [DataRow("# apps\n- vscode")]
    [DataRow("---\n'cli': [git]\n...")]
    [DataRow("{\"apps\": [\"vscode\"], \"settings\": {}}")]
    public void Flat_shapes_use_an_implicit_selection(string yaml)
    {
        ProfileComposer.IsFlat(yaml).Should().BeTrue();
        var preview = Preview(yaml);
        preview.SelectedProfile.Should().Be(ProfileComposer.FlatProfile);
        preview.Profiles[ProfileComposer.FlatProfile].Should().Equal(ProfileComposer.FlatGroup);
        preview.Diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public void Flat_sections_keep_locations_and_apply_os_filters_without_running_scripts()
    {
        const string yaml = """
            apps: [vscode, {id: rider, os: macos}]
            cli: [git]
            settings: {windows: {show: true}}
            toolchains: {node: {via: fnm, versions: ['24']}}
            """;
        var preview = Preview(yaml);
        preview.Diagnostics.Should().BeEmpty();
        preview.Items.Select(i => i.Key).Should().Equal("apps.vscode", "cli.git", "settings.windows.show", "toolchains.node");
        Item(preview, "apps.vscode").Locations.Should().Equal(new SourceLocation(1, 8));
        preview.GroupItems[ProfileComposer.FlatGroup].Should().HaveCount(5);
        ProfileComposer.IsFlat("items: []").Should().BeFalse();
        ProfileComposer.IsFlat("apps: []\nprofiles: {p: {}}").Should().BeFalse();
    }

    [TestMethod]
    public void Named_profiles_can_contain_only_their_own_sections()
    {
        const string yaml = "profiles: {personal: {apps: [vscode]}, work: {cli: [git]}, empty: {}}";
        ProfileComposer.IsFlat(yaml).Should().BeFalse();
        var work = Preview(yaml, "work");
        work.Diagnostics.Should().BeEmpty();
        work.Groups.Should().BeEmpty();
        work.Profiles["work"].Should().BeEmpty();
        work.Items.Should().ContainSingle().Which.Key.Should().Be("cli.git");
        Preview(yaml, "personal").Items.Should().ContainSingle().Which.Key.Should().Be("apps.vscode");
        Preview(yaml, "empty").Items.Should().BeEmpty();
        Preview(yaml, "missing").SelectedProfile.Should().BeNull();
    }

    private static void HasError(string yaml)
    {
        var diagnostics = Preview(yaml).Diagnostics;
        diagnostics.Should().NotBeEmpty();
        diagnostics.Should().OnlyContain(d => d.Severity == DiagnosticSeverity.Error && d.Location != null);
    }
}
