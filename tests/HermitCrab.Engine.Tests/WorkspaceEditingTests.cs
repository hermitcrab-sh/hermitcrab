using System.ComponentModel;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class WorkspaceEditingTests
{
    [TestMethod]
    public async Task Snapshot_only_open_keeps_exact_keys_metadata_and_original_yaml()
    {
        const string yaml = """
            # keep
            apps: [{id: vscode, stage: 10, note: Editor, setup-check: verify, setup-launch: launch, setup-wait: true}]
            cli: ["brew:tap/name/tool"]
            toolchains: {node: {via: fnm, versions: ["22", "24"], default: "24"}}
            settings: {macos: {show-hidden-files: true}}
            manual: {login: Sign in}
            dotfiles: [.gitconfig]
            """;
        var fake = new FakeTransport { FailRead = _ => true, FailWrite = _ => true };
        var load = await Workspace.LoadForEditingAsync(fake, "/repo", yaml);
        load.Workspace.Should().NotBeNull(string.Join("\n", load.Diagnostics));
        var editor = load.Workspace!;
        editor.CompositionYaml.Should().Be(yaml);
        editor.Composition.Should().BeNull();
        editor.HasProfiles.Should().BeFalse();
        var rows = editor.Items.ToDictionary(i => i.Id);
        rows.Keys.Should().BeEquivalentTo("apps.vscode", "cli.brew:tap/name/tool", "toolchains.node",
            "settings.macos.show-hidden-files", "manual.login", "dotfiles..gitconfig");
        var app = rows["apps.vscode"];
        app.Native!.Id.Should().Be("visual-studio-code");
        app.Native.Subtype.Should().Be("cask");
        app.Item.Stage.Should().Be(10);
        app.Item.Note.Should().Be("Editor");
        app.SetupCheck.Should().Be("verify");
        app.SetupLaunch.Should().Be("launch");
        app.Item.SetupWait.Should().BeTrue();
        rows["cli.brew:tap/name/tool"].Native!.Id.Should().Be("tap/name/tool");
        var node = rows["toolchains.node"];
        node.Item.Runtime.Should().Be("node");
        node.Item.Via.Should().Be(ToolchainInstaller.Fnm);
        node.Item.Version.Should().Be("24");
        node.Native!.Requested.Should().Equal("22", "24");
        rows["settings.macos.show-hidden-files"].Item.Tweak.Should().Be("finder-appleshowallfiles");
        rows["dotfiles..gitconfig"].Item.Path.Should().Be("~/.gitconfig");
        (await editor.CheckAsync().ToListAsync()).Should().BeEmpty();
        (await editor.ApplyFixAsync(new([], []))).Ok.Should().BeFalse();
        (await editor.TickAsync("manual.login", new DateOnly(2026, 10, 1))).Should().BeFalse();
        fake.Calls.Should().BeEmpty();
        fake.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Only_a_confirmed_missing_snapshot_is_fresh()
    {
        var fake = new FakeTransport();
        var fresh = (await Workspace.LoadForEditingAsync(fake, "/new", null)).Workspace!;
        fresh.CompositionYaml.Should().Be("apps: []\n");
        fresh.CompositionIsFresh.Should().BeTrue();
        var empty = (await Workspace.LoadForEditingAsync(fake, "/repo", "apps: []\n")).Workspace!;
        empty.CompositionIsFresh.Should().BeFalse();
        var list = (await Workspace.LoadForEditingAsync(fake, "/repo", "- vscode\n")).Workspace!;
        list.Items.Single().Id.Should().Be("apps.vscode");
        list.Profile.Should().BeNull();
        (await Workspace.LoadForEditingAsync(fake, "/repo", "apps: [")).Workspace.Should().BeNull();
        fake.Files.Should().BeEmpty();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Named_previews_select_without_assigning_and_respect_exclusions()
    {
        var fake = new FakeTransport();
        const string direct = "profiles: {personal: {apps: [vscode]}, work: {cli: [git]}}";
        var first = (await Workspace.LoadForEditingAsync(fake, "/repo", direct)).Workspace!;
        first.Profile.Should().Be("personal");
        first.RepoProfiles.Should().Equal("personal", "work");
        first.Items.Single().Id.Should().Be("apps.vscode");
        var work = (await Workspace.LoadForEditingAsync(fake, "/repo", direct, "work")).Workspace!;
        work.Items.Single().Id.Should().Be("cli.git");
        work.Profile.Should().Be("work");
        const string groups = """
            groups: {base: {apps: [vscode], cli: [git]}}
            profiles: {work: {includes: [base], excludes: [apps.vscode]}}
            """;
        var grouped = (await Workspace.LoadForEditingAsync(fake, "/repo", groups)).Workspace!;
        grouped.Items.Single().Id.Should().Be("cli.git");
        fake.Calls.Should().BeEmpty();
        fake.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Only_known_missing_executables_allow_a_default_destination()
    {
        var missing = CliRunner.LaunchFailure(new Win32Exception(2), null);
        var denied = CliRunner.LaunchFailure(new Win32Exception(13), null);
        var fake = new FakeTransport().Expect(_ => true, missing);
        (await Workspace.DiscoverSourceAsync(fake)).Should().Be("/Users/tester/.local/share/chezmoi");
        fake.Calls.Should().OnlyContain(c => c.Arguments.Contains("source-path"));
        fake.Files.Should().BeEmpty();
        var configured = new FakeTransport().Expect(_ => true, Results.Ok("/custom path\n"));
        (await Workspace.DiscoverSourceAsync(configured)).Should().Be("/custom path");
        foreach (var error in new[] { denied, Results.NotStarted(), Results.Fail("bad config"), Results.Ok("  \n"),
            Results.Ok("relative"), Results.Ok("/one\n/two"), Results.Ok("/one/../two"), CliRunner.LaunchFailure(new Win32Exception(2), "/bad") })
        {
            var failed = new FakeTransport().Expect(c => c.Executable == "chezmoi", error).Expect(_ => true, missing);
            await Assert.ThrowsAsync<IOException>(() => Workspace.DiscoverSourceAsync(failed));
            failed.Files.Should().BeEmpty();
        }
    }

    [TestMethod]
    [DataRow(@"\\host\share\repo")]
    [DataRow("//host/share/repo")]
    public async Task Discovered_unc_paths_allow_populated_legacy_sources_only_in_the_editor(string reported)
    {
        const string source = @"\\host\share\repo";
        var fake = new FakeTransport().WithFile(source + @"\Brewfile", "brew 'git'")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok(reported + "\r\n"));
        fake.Target = fake.Target with { Os = TargetOs.Windows };
        var directory = await Workspace.DiscoverSourceAsync(fake);
        directory.Should().Be(source);
        var (yaml, fresh) = await ProfileEditor.InspectStartupAsync(fake, directory, TargetOs.Windows, true);
        yaml.Should().BeNull();
        fresh.Should().BeFalse();
        fake.WithFile(source + @"\hermitcrab.yaml", "apps: [vscode]");
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProfileEditor.InspectStartupAsync(fake, directory, TargetOs.Windows, true));
        fake.Calls.Should().ContainSingle();
    }

    [TestMethod]
    [DataRow(@"\\host")]
    [DataRow(@"\\host\share\..\other")]
    [DataRow(@"\\host\share\\repo")]
    [DataRow(@"\\host\share\NUL")]
    [DataRow(@"\\?\UNC\host\share")]
    [DataRow(@"\\.\pipe\name")]
    [DataRow(@"\\host\share\file:stream")]
    [DataRow("//host/share\n//other/share")]
    public async Task Discovery_rejects_ambiguous_and_device_paths_on_windows(string path)
    {
        var fake = new FakeTransport().Expect(c => c.Arguments.Contains("source-path"), Results.Ok(path));
        fake.Target = fake.Target with { Os = TargetOs.Windows };
        await Assert.ThrowsAsync<IOException>(() => Workspace.DiscoverSourceAsync(fake));
        fake.Calls.Should().ContainSingle();
        fake.Files.Should().BeEmpty();
    }

    [TestMethod]
    public void Picker_round_trips_typed_values_and_refuses_ambiguous_matches()
    {
        const TargetOs os = TargetOs.Windows;
        static ProfileEntry Choice(string id, string value) =>
            ProfileComposer.Preview($"settings:\n  windows:\n    {id}: {value}\n", null, TargetOs.Windows).Items.Single();

        foreach (var value in new[] { "true", "false" })
        {
            var entry = Choice("show-file-extensions", value);
            var tweak = ProfileSettings.FindTweak(entry, os)!;
            var field = ProfileSettings.Field(tweak);
            field.Key.Should().Be(entry.Key);
            field.Value.Should().Be(value);
            ProfileSettings.FindTweak(Choice(field.Id, field.YamlValue()), os).Should().Be(tweak);
            ProfileSettings.FindTweak(Choice(field.Id, $"'{value}'"), os).Should().BeNull();
            ProfileSettings.FindTweak(entry, TargetOs.MacOS).Should().BeNull();
        }

        var number = new Tweak("scale-ten", "windows", "Test", "Scale", "", null, "check", "set",
            new TweakUndo("scale"), Choice: "10");
        var library = new LibraryFile(1, 1, [number], [], []);
        foreach (var value in new[] { "10", "'10'" })
        {
            var choice = Choice("scale", value);
            ProfileSettings.FindTweak(choice, os, library).Should().Be(number);
            var field = ProfileSettings.Field(number);
            ProfileSettings.FindTweak(Choice(field.Id, field.YamlValue()), os, library).Should().Be(number);
            var duplicate = library with { Settings = [number, number with { Id = "also-ten" }] };
            ProfileSettings.FindTweak(choice, os, duplicate).Should().BeNull();
        }
        Choice("scale", "10").Choice.Should().NotBe(Choice("scale", "'10'").Choice);
    }
}
