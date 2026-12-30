using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class ProfilePreviewViewModelTests
{
    private const string Yaml = """
        groups:
          development:
            toolchains:
              node: { via: fnm, versions: ["20", "24"], default: "24" }
            settings:
              windows:
                show-file-extensions: true
          work:
            manual:
              vpn-login: Sign in to the company VPN
            wishes:
              vpn-automation: Automate VPN setup
          unused:
            cli: [git]
        profiles:
          personal:
            includes: [development]
          office:
            includes: [development, work]
            overrides:
              toolchains:
                node: { via: fnm, versions: ["22"] }
        """;

    [TestMethod]
    [DataRow("/linked/repo", "/linked", TargetOs.MacOS)]
    [DataRow(@"\\host\share\repo", null, TargetOs.Windows)]
    public async Task Source_links_and_shares_are_rejected_before_reading_any_format(
        string source, string? link, TargetOs os)
    {
        var path = source + (os == TargetOs.Windows ? "\\" : "/") + SpecLoader.FileName;
        var fake = new FakeTransport().WithFile(path, "items: []");
        fake.Target = fake.Target with { Os = os };
        if (link is not null)
        {
            fake.WithLink(link);
        }

        fake.FailRead = _ => true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProfilePreviewViewModel.TryOpenAsync(fake, source));
        fake.WithFile(path, Yaml);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProfilePreviewViewModel.TryOpenAsync(fake, source));
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void Profile_details_show_one_merged_runtime_and_each_source_location()
    {
        const string yaml = """
            groups:
              base: { toolchains: { python: { via: mise, versions: ["3.13"] } } }
              dev: { toolchains: { python: { via: mise, versions: ["3.14"], default: "3.14" } } }
            profiles: { demo: { includes: [dev, base] } }
            """;
        var model = new ProfilePreviewViewModel("/repo", yaml, new FakeTransport().Target);
        model.Entries.Should().ContainSingle().Which.Key.Should().Be("toolchains.python");
        var details = model.Details().Select(l => l.Text).ToList();
        details.Should().Contain("3.13, 3.14 via mise (default 3.14)");
        details.Should().Contain(s => s.StartsWith("From base · hermitcrab.yaml:2:", StringComparison.Ordinal))
            .And.Contain(s => s.StartsWith("From dev · hermitcrab.yaml:3:", StringComparison.Ordinal));
        model.HandleKey(KeyPress.Of('g'));
        model.Entries.Single().Value.Should().Be("3.13 via mise");
    }

    [TestMethod]
    public void Repeated_list_items_keep_each_groups_own_location_and_the_override_last()
    {
        const string yaml = """
            groups:
              a: { cli: [git, git] }
              b: { cli: [git] }
            profiles:
              p: { includes: [b, a], overrides: { cli: [git] } }
            """;
        var model = new ProfilePreviewViewModel("/repo", yaml, new FakeTransport().Target);
        var entry = model.Entries.Should().ContainSingle().Which;
        entry.Groups.Should().Equal("a", "b");
        entry.Locations.Select(l => l.Line).Should().Equal(2, 3, 5);
        var lines = model.Details().Select(l => l.Text);
        lines.Should().Contain("From a · hermitcrab.yaml:2:14").And.Contain("From b · hermitcrab.yaml:3:14");
    }

    [TestMethod]
    public void Ctrl_shortcuts_do_not_navigate_the_preview()
    {
        var model = new ProfilePreviewViewModel("/repo", Yaml, new FakeTransport().Target);
        foreach (var key in "lofg")
        {
            model.HandleKey(KeyPress.CtrlOf(key)).Should().BeFalse();
            model.Preview.SelectedProfile.Should().Be("personal");
            model.Os.Should().Be(TargetOs.MacOS);
            model.Section.Should().Be(SpecSection.Profiles);
        }
    }

    [TestMethod]
    public void Without_groups_navigation_goes_directly_to_the_details_scroller()
    {
        const string yaml = """
            groups: {}
            profiles: { p: { includes: [], overrides: { cli: [git] } } }
            """;
        var model = new ProfilePreviewViewModel("/repo", yaml, new FakeTransport().Target);
        model.Entries.Should().ContainSingle();
        foreach (var key in new[] { KeyName.Up, KeyName.Down, KeyName.PageUp, KeyName.PageDown, KeyName.Home, KeyName.End })
        {
            model.HandleKey(KeyPress.Named(key)).Should().BeFalse();
        }

        model.HandleKey(KeyPress.Of('o')).Should().BeTrue();
        model.Os.Should().Be(TargetOs.Windows);
    }

    [TestMethod]
    public void Browsing_changes_only_the_preview_and_explains_the_override()
    {
        var model = new ProfilePreviewViewModel("/repo", Yaml, new FakeTransport().Target);
        model.Preview.SelectedProfile.Should().Be("personal");
        model.Details().Select(l => l.Text).Should().Contain("20, 24 via fnm (default 24)");
        model.Includes("personal", "work").Should().BeFalse();
        model.Includes("office", "work").Should().BeTrue();
        model.Entries.Should().NotContain(e => e.Kind == ItemKind.Setting);
        model.HandleKey(KeyPress.Named(KeyName.Right));
        model.HandleKey(KeyPress.Of('o'));
        model.Os.Should().Be(TargetOs.Windows);
        model.Preview.SelectedProfile.Should().Be("office");
        model.Entries.Should().Contain(e => e.Kind == ItemKind.Setting);
        model.Entries.Single(e => e.Key == "toolchains.node").Value.Should().Be("22 via fnm (implicit default 22)");
        var detail = model.Details().Select(l => l.Text).ToList();
        var node = model.Entries.Single(e => e.Key == "toolchains.node");
        detail.Should().Contain($"From development · hermitcrab.yaml:{node.Locations[0]}");
        detail.Should().Contain($"Override · office · hermitcrab.yaml:{node.Locations[^1]}");
        detail.Should().Contain(s => s.Contains("22") && s.Contains("24") && s.Contains("development"));

        model.HandleKey(KeyPress.Of('['));
        model.View.Should().Be(ShellView.Status);
        model.Machine.Should().Contain("test-mac").And.Contain("MacOS");
        model.HandleKey(KeyPress.Of(']'));
        model.HandleKey(KeyPress.Named(KeyName.Left));
        model.Entries.Single(e => e.Key == "toolchains.node").Value.Should().Be("20, 24 via fnm (default 24)");
    }

    [TestMethod]
    public void Groups_include_original_values_other_platforms_tasks_and_unused_groups()
    {
        var model = new ProfilePreviewViewModel("/repo", Yaml, new FakeTransport().Target);
        model.HandleKey(KeyPress.Of('l'));
        model.HandleKey(KeyPress.Named(KeyName.Enter));
        model.Section.Should().Be(SpecSection.Groups);
        model.InDetails.Should().BeTrue();
        model.Entries.Single(e => e.Key == "toolchains.node").Value.Should().Be("20, 24 via fnm (default 24)");
        model.Entries.Should().Contain(e => e.Kind == ItemKind.Setting && e.Key.Contains("windows"));
        model.Details().First().Text.Should().Contain("personal").And.Contain("office");

        model.HandleKey(KeyPress.Named(KeyName.Escape));
        model.InDetails.Should().BeFalse();
        model.HandleKey(KeyPress.Of('j'));
        model.Entries.Select(e => e.Kind).Should().BeEquivalentTo(new[] { ItemKind.Manual, ItemKind.Wish });
        model.HandleKey(KeyPress.Named(KeyName.Down));
        model.Group.Should().Be("unused");
        model.Details().First().Text.Should().Contain("No profiles");
        model.Entries.Should().ContainSingle();
    }

    [TestMethod]
    public async Task Windows_source_is_a_single_read_only_snapshot_even_when_the_profile_is_invalid()
    {
        var yaml = Yaml.Replace("includes: [development]", "includes: [absent]");
        var fake = new FakeTransport().WithFile(@"C:\src\hermitcrab.yaml", yaml).WithFile(@"C:\src\Brewfile", "brew 'unrelated'");
        fake.Target = fake.Target with { Os = TargetOs.Windows };
        var reads = new List<string>();
        var writes = new List<string>();
        fake.FailRead = path => { reads.Add(path); return false; };
        fake.FailWrite = path => { writes.Add(path); return true; };
        var before = fake.Files;
        var model = (await ProfilePreviewViewModel.TryOpenAsync(fake, @"C:\src\"))!;
        model.Details().Should().Contain(l => l.Diagnostic && l.Text.Contains("absent"));
        model.HandleKey(KeyPress.Of('f'));
        model.Spec.Nodes.Should().ContainSingle();
        model.Spec.SelectedPath.Should().Be("hermitcrab.yaml");
        model.Spec.SelectedFullPath.Should().BeNull();
        model.Spec.Lines.First().Text.Should().Be("groups:");
        model.HandleKey(KeyPress.Of('e'));
        await model.Spec.LoadAsync();
        reads.Should().Equal(@"C:\src\hermitcrab.yaml");
        writes.Should().BeEmpty();
        fake.Calls.Should().BeEmpty();
        fake.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task Only_missing_or_empty_destinations_start_new_profiles()
    {
        var fake = new FakeTransport();
        (await ProfilePreviewViewModel.TryOpenAsync(fake, "/src"))!.Fresh.Should().BeTrue();
        fake.WithFile("/src/Brewfile", "keep");
        (await ProfilePreviewViewModel.TryOpenAsync(fake, "/src")).Should().BeNull();
        foreach (var yaml in new[] { "items: []", "items: []\n" + ProfileEditor.Blank })
        {
            fake.WithFile("/src/hermitcrab.yaml", yaml);
            await Assert.ThrowsAsync<InvalidOperationException>(() => ProfilePreviewViewModel.TryOpenAsync(fake, "/src"));
            fake.Files["/src/hermitcrab.yaml"].Should().Be(yaml);
        }
        fake.Calls.Should().BeEmpty();
    }
}
