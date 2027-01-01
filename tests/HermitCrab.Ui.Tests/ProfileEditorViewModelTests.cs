using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class ProfileEditorViewModelTests
{
    [TestMethod]
    [DataRow("recipe: tailscale@1")]
    [DataRow("recipe: tailscale@999")]
    [DataRow("")]
    public async Task Exceptions_keep_inherited_scope_and_setup_after_save_and_reload(string recipe)
    {
        const string path = "/repo/hermitcrab.yaml";
        var yaml = $$"""
            groups:
              base:
                apps:
                  - id: cask:tailscale-app
                    os: macos
                    {{recipe}}
                    setup-check: |-
                      echo 'check: #1'
                      echo "ready"
                    setup-launch: "open -a 'My App'"
                    setup-wait: true
            profiles:
              work: {includes: [base]}
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        var original = (ProfileComposer.PackageChoice)model.Preview.Items.Single().Choice!;
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.FormText.Should().Be("cask:tailscale-app");
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Choices.Should().Contain(label => label.StartsWith("Override", StringComparison.Ordinal));
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        model.HandleKey(KeyPress.Of('s'));

        var saved = fake.Files[path];
        new ProfileEditor(saved).Fields("work", true).Single().Recipe.Should().Be(original.Recipe);
        var reopened = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        var entry = reopened.Preview.Items.Single();
        entry.Override.Should().NotBeNull();
        entry.Choice.Should().Be(original);
        ProfileComposer.Preview(saved, "work", TargetOs.Windows).Items.Should().BeEmpty();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("mac, win", "recipe: vpn@1, setup-check: windows-check")]
    [DataRow("win, mac", "recipe: vpn@1, setup-check: windows-check")]
    [DataRow("mac, win", "setup-check: windows-check")]
    [DataRow("mac, win", "")]
    public async Task Exceptions_use_the_preview_os_and_keep_os_only_mappings(string groups, string fields)
    {
        const string path = "/repo/hermitcrab.yaml";
        var yaml = $$"""
            groups:
              mac:
                apps: [{id: vpn, os: macos, recipe: vpn@1, setup-check: mac-check}]
              win:
                apps: [{id: vpn, os: windows{{(fields.Length == 0 ? "" : ", " + fields)}}}]
            profiles:
              work: {includes: [{{groups}}]}
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        var mac = model.Preview.Items.Single().Choice;
        model.HandleKey(KeyPress.Of('o'));
        model.Os.Should().Be(TargetOs.Windows);
        var windows = model.Preview.Items.Single().Choice;
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        model.Choices.Single().Should().Contain("win =").And.NotContain("mac =");
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        model.HandleKey(KeyPress.Of('s'));

        var saved = fake.Files[path];
        var entry = ProfileComposer.Preview(saved, "work", TargetOs.Windows).Items.Single();
        entry.Override.Should().NotBeNull();
        entry.Choice.Should().Be(windows);
        var unchanged = ProfileComposer.Preview(saved, "work", TargetOs.MacOS).Items.Single();
        unchanged.Override.Should().BeNull();
        unchanged.Choice.Should().Be(mac);
        ProfileComposer.Preview(saved, "work", TargetOs.Linux).Items.Should().BeEmpty();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("[{id: vpn, os: macos}]", "", "No declaration for Windows")]
    [DataRow("[{id: vpn, os: windows}, {id: vpn}]", "", "Multiple declarations for Windows")]
    [DataRow("[{id: vpn, os: windows}]", "overrides: {apps: [{id: vpn, os: macos, setup-check: local}]}", "Override for macOS only")]
    [DataRow("[]", "overrides: {apps: [{id: vpn, os: windows}, {id: vpn, os: macos}]}", "Multiple overrides for apps.vpn")]
    [DataRow("[]", "overrides: {apps: [{id: vpn, os: macos}]}", "Override for macOS only")]
    public async Task Exceptions_refuse_ambiguous_or_unavailable_packages(string apps, string replacement, string reason)
    {
        const string path = "/repo/hermitcrab.yaml";
        var yaml = $$"""
            groups:
              base:
                apps: {{apps}}
            profiles:
              work:
                includes: [base]
                {{replacement}}
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('o'));
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Typing.Should().BeFalse();
        model.Notice.Should().Contain(reason);
        model.HandleKey(KeyPress.Of('d'));
        model.Notice.Should().Contain(reason);
        if (replacement.Length > 0)
        {
            model.HandleKey(KeyPress.Of('x'));
            model.Notice.Should().Contain(reason).And.NotContain("Press d");
        }
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        model.ReviewLines.Should().Contain(line => line.Text == "No YAML changes.");
        fake.Files[path].Should().Be(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("[]", "Only this profile declares the package. Press d to remove it.")]
    [DataRow("[{id: vpn, os: windows}]", "Remove the package override before excluding it across all operating systems.")]
    public async Task Exceptions_explain_removal_using_group_membership_across_all_operating_systems(string apps, string guidance)
    {
        var yaml = $$"""
            groups:
              base:
                apps: {{apps}}
            profiles:
              work:
                includes: [base]
                overrides: {apps: [vpn]}
            """;
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        model.HandleKey(KeyPress.Of('x'));
        model.Notice.Should().Be(guidance);
        model.Preview.Items.Single().Key.Should().Be("apps.vpn");
        model.HandleKey(KeyPress.Of('d'));
        model.Preview.Items.Should().BeEmpty();
        if (apps == "[]")
        {
            model.Choices.Should().BeEmpty();
        }
        else
        {
            model.HandleKey(KeyPress.Of('x'));
            model.Choices.Single().Should().StartWith("Excluded");
        }
        fake.Files.Values.Should().Equal(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("cli", "CLI")]
    [DataRow("apps", "Apps")]
    public async Task Exceptions_guide_a_fresh_override_to_resolve_conflicting_package_declarations(string section, string choice)
    {
        const string path = "/repo/hermitcrab.yaml";
        var yaml = $$"""
            groups:
              base:
                {{section}}: [vpn]
              tools:
                {{section}}: [{id: vpn, stage: 2, setup-check: original}]
            profiles:
              work: {includes: [base, tools]}
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.Preview.Diagnostics.Should().Contain(d => d.Message.Contains("Conflicting choices", StringComparison.Ordinal));
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Typing.Should().BeFalse();
        model.Notice.Should().Contain($"Press a Add, choose {choice} and enter vpn").And.Contain("replaces inherited setup");

        model.HandleKey(KeyPress.Of('a'));
        if (choice == "CLI")
        {
            model.HandleKey(KeyPress.Named(KeyName.Down));
        }
        model.Choices[model.ChoiceIndex].Should().Be(choice);
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.PanelTitle.Should().Contain("replaces inherited setup").And.Contain("can add the package on other operating systems");
        model.FormText = "vpn";
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        fake.Files[path].Should().Be(yaml);
        model.HandleKey(KeyPress.Of('s'));

        var saved = fake.Files[path];
        saved.Should().Contain("setup-check: original");
        var reopened = ProfileComposer.Preview(saved, "work", TargetOs.MacOS);
        reopened.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        var item = reopened.Items.Single();
        item.Key.Should().Be($"{section}.vpn");
        item.Override.Should().NotBeNull();
        item.Choice.Should().Be(new ProfileComposer.TextChoice("vpn"));
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Exceptions_point_to_a_scoped_override_for_windows_only_conflicts()
    {
        const string path = "/repo/hermitcrab.yaml";
        const string yaml = """
            groups:
              base: {cli: [{id: vpn, os: windows}]}
              tools: {cli: [{id: vpn, os: windows, stage: 2}]}
            profiles: {work: {includes: [base, tools]}}
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('o'));
        model.Os.Should().Be(TargetOs.Windows);
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Notice.Should().Contain("cli.vpn").And.Contain("os: windows").And.Contain(SpecLoader.FileName)
            .And.Contain("other operating systems").And.NotContain("Press a Add");
        model.Typing.Should().BeFalse();
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        model.ReviewLines.Should().Contain(line => line.Text == "No YAML changes.");
        fake.Files[path].Should().Be(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("vpn")]
    [DataRow("{id: vpn, os: windows}")]
    public async Task Exceptions_point_to_direct_packages_instead_of_suggesting_a_duplicate_override(string direct)
    {
        const string path = "/repo/hermitcrab.yaml";
        var yaml = $$"""
            groups:
              base: {apps: [vpn]}
              tools: {apps: [{id: vpn, stage: 2}]}
            profiles:
              work:
                includes: [base, tools]
                apps: [{{direct}}]
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        foreach (var key in new[] { KeyPress.Named(KeyName.Enter), KeyPress.Of('d'), KeyPress.Of('x') })
        {
            model.HandleKey(key);
            model.Notice.Should().Contain("work declares apps.vpn directly").And.Contain(SpecLoader.FileName)
                .And.NotContain("Press a Add").And.NotContain("Press d");
            model.Typing.Should().BeFalse();
        }
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        model.ReviewLines.Should().Contain(line => line.Text == "No YAML changes.");
        fake.Files[path].Should().Be(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Exceptions_can_restore_and_exclude_an_ambiguous_inherited_package_by_key()
    {
        const string yaml = """
            groups:
              base: {apps: [vpn]}
              local: {apps: [{id: vpn, os: macos}]}
            profiles:
              work: {includes: [base, local], excludes: [apps.vpn]}
            """;
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('x'));
        model.Choices.Single().Should().StartWith("Excluded");
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Notice.Should().Be("Press x to restore this item before overriding.");
        model.Typing.Should().BeFalse();
        model.HandleKey(KeyPress.Of('x'));
        model.Preview.Items.Single().Key.Should().Be("apps.vpn");
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Notice.Should().Contain("Multiple declarations");
        model.HandleKey(KeyPress.Of('x'));
        model.Preview.Items.Should().BeEmpty();
        model.Choices.Single().Should().StartWith("Excluded");
        fake.Files.Values.Should().Equal(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Local_package_choices_search_without_commands()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", ProfileEditor.Sample);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('e'));
        model.HandleKey(KeyPress.Of('a'));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.FormText = "/tailscale";
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Choices.Should().Contain(s => s.Contains("tailscale", StringComparison.OrdinalIgnoreCase));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Preview.GroupItems["base"].Should().Contain(f => f.Key.StartsWith("apps.") && f.Key.Contains("tailscale", StringComparison.OrdinalIgnoreCase));
        fake.Files.Values.Should().Equal(ProfileEditor.Sample);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Files_edit_yaml_lines_in_draft_and_jump_from_generated_to_source()
    {
        const string output = ".hermitcrab/generated/personal/macos/Brewfile";
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", ProfileEditor.Sample)
            .WithFile("/repo/" + output, "brew 'git'");
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('f'));
        var generated = model.Spec.Nodes.Single().Children.Single(n => n.Tag == "generated");
        await model.Spec.SelectAsync(generated);
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.HandleKey(KeyPress.Of('e'));
        model.Section.Should().Be(SpecSection.Groups);
        model.Group.Should().Be("base");
        model.Notice.Should().Contain("cli.git");
        model.HandleKey(KeyPress.Of('f'));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        for (var i = 0; i < 4; i++)
        {
            model.HandleKey(KeyPress.Named(KeyName.Down));
        }

        model.Spec.FirstItemLine.Should().Be(5);
        model.HandleKey(KeyPress.Of('E'));
        model.FormText = "    cli: [jq]";
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Preview.Items.Should().Contain(i => i.Key == "cli.jq");
        model.Spec.Lines[4].IsChanged.Should().BeTrue();
        model.HandleKey(KeyPress.Of('v'));
        model.ReviewLines.Should().Contain(l => l.Text.Contains("+     cli: [jq]"));
        fake.Files["/repo/hermitcrab.yaml"].Should().Be(ProfileEditor.Sample);
        fake.Files["/repo/" + output].Should().Be("brew 'git'");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Asset_save_protects_an_external_change()
    {
        const string yaml = "groups: {base: {dotfiles: [.gitconfig]}}\nprofiles: {p: {includes: [base]}}";
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml).WithFile("/repo/dot_gitconfig", "old");
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        model.HandleKey(KeyPress.Of('f'));
        await model.Spec.MoveAsync(1);
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.HandleKey(KeyPress.Of('E'));
        model.FormText = "replacement";
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        fake.WithFile("/repo/dot_gitconfig", "external");
        model.HandleKey(KeyPress.Of('s'));
        model.Notice.Should().Contain("changed outside");
        fake.Files["/repo/dot_gitconfig"].Should().Be("external");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Generation_requires_distinct_review_and_consent()
    {
        const string path = "/repo/hermitcrab.yaml";
        var fake = new FakeTransport().WithFile(path, ProfileEditor.Sample);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        var calls = 0;
        var saves = 0;
        model.ReviewOutputs = (transport, root, original, yaml) =>
        {
            calls++;
            original.Should().Be(ProfileEditor.Sample);
            return Task.FromResult(new ProfileOutputReview(["Generated changes\n- remove old selector"], async () =>
            {
                saves++;
                await transport.WriteFileAsync(root + "/hermitcrab.yaml", yaml);
            }));
        };

        foreach (var key in "e v")
        {
            model.HandleKey(KeyPress.Of(key));
        }

        calls.Should().Be(0);
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('V'));
        calls.Should().Be(1);
        model.ReviewLines.Should().Contain(l => l.Text == "Generated changes");
        model.ReviewLines.Should().Contain(l => l.Diagnostic && l.Text == "- remove old selector");
        model.HandleKey(KeyPress.Of('s'));
        saves.Should().Be(0);
        model.HandleKey(KeyPress.Of('G'));
        saves.Should().Be(1);
        model.Editing.Should().BeFalse();
        fake.Files[path].Should().NotBe(ProfileEditor.Sample);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Select_only_two_preset_choices_and_prevent_overlapping_library_slots()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", ProfileEditor.Sample);
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        void Enter() => model.HandleKey(KeyPress.Named(KeyName.Enter));
        void Select(int index)
        {
            index.Should().BeGreaterThanOrEqualTo(0);
            model.HandleKey(KeyPress.Named(KeyName.Home));
            for (var i = 0; i < index; i++)
            {
                model.HandleKey(KeyPress.Named(KeyName.Down));
            }
        }

        void WindowsSettings()
        {
            model.HandleKey(KeyPress.Of('a'));
            Select(model.Choices.ToList().IndexOf("Settings"));
            Enter();
            Select(0);
            Enter();
        }

        model.HandleKey(KeyPress.Of('e'));
        Enter();
        WindowsSettings();
        model.HandleKey(KeyPress.Named(KeyName.End));
        Enter();
        model.Choices.Should().OnlyContain(label => label.StartsWith("[ ]"));
        var recommendations = WindowsRecommendations.TweakIds.ToList();
        Select(recommendations.IndexOf("windows-file-extensions-shown"));
        model.HandleKey(KeyPress.Of(' '));
        var admin = TweakCatalog.LibraryFor(TargetOs.Windows).First(t => t.MachineSlot != null && recommendations.Contains(t.Id));
        Select(recommendations.IndexOf(admin.Id));
        model.HandleKey(KeyPress.Of(' '));
        Enter();
        var settings = model.Preview.GroupItems["base"].Where(f => f.Kind == ItemKind.Setting).ToList();
        settings.Select(f => f.Key).Should().BeEquivalentTo(new[] { "settings.windows.show-file-extensions", "settings.windows." + admin.Id });
        settings.Should().OnlyContain(f => f.Value == "true");
        WindowsSettings();
        Select(model.Choices.ToList().FindIndex(label => label.Contains("show-file-extensions = false")));
        Enter();
        model.Notice.Should().Contain("Already configured");
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        model.ReviewLines.Should().Contain(l => l.Text.Contains("Administrator approval") && l.Text.Contains(admin.Id));
        fake.Files.Values.Should().Equal(ProfileEditor.Sample);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Sample_draft_and_toolchain_picker_keep_the_default_among_selected_versions()
    {
        var fake = new FakeTransport().WithFolder("/repo");
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, "/repo"))!;
        void Enter() => model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.HandleKey(KeyPress.Of('s'));
        model.HandleKey(KeyPress.Of('j'));
        Enter();
        model.Choices.Should().ContainSingle().Which.Should().Contain("node");
        Enter();
        Enter();
        Enter();
        model.Typing.Should().BeTrue();
        model.FormText = "20, 22";
        Enter();
        model.Choices.Should().Equal("No explicit default", "20", "22");
        model.HandleKey(KeyPress.Named(KeyName.End));
        Enter();
        model.Choices.Single().Should().Contain("default 22");
        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.HandleKey(KeyPress.Of('v'));
        model.ReviewLines.Should().Contain(l => l.Text.Contains("20, 22 via fnm"));
        fake.Files.Should().BeEmpty();
        fake.Calls.Should().BeEmpty();
    }
}
