using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsCompositionTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string WindowsSpec = @"C:\repo\hermitcrab.yaml";
    private static readonly PackageDestination Destination = new(SpecLoader.FileName, null);

    private static async Task<Workspace> Open(FakeTransport transport, string? profile = null)
    {
        var windows = transport.Target.Os == TargetOs.Windows;
        var source = windows ? @"C:\repo" : "/repo";
        var yaml = transport.Files.GetValueOrDefault(windows ? WindowsSpec : Spec);
        var load = await Workspace.LoadForEditingAsync(transport, source, yaml, profile);
        load.Workspace.Should().NotBeNull(string.Join(", ", load.Diagnostics));
        return load.Workspace!;
    }

    private static PackageHit Hit(PackageSourceKind kind, string name) => new(new PackageRef(kind, name), name);

    [TestMethod]
    public async Task Fresh_source_is_created_only_on_save_and_existing_empty_source_cannot_be_recreated()
    {
        var transport = new FakeTransport().WithFolder("/repo");
        var actions = new RepoActions(await Open(transport));
        actions.IsComposition.Should().BeTrue();
        transport.Files.Should().BeEmpty();
        (await actions.AddItemAsync(ItemKind.Manual, "login", "Sign in", null)).Problem.Should().BeNull();
        transport.Files.Keys.Should().Equal(Spec);
        transport.Files[Spec].Should().Contain("Sign in").And.NotContain("groups:").And.NotContain("items:");

        transport.WithFile(Spec, "apps: []\n");
        actions = new RepoActions(await Open(transport));
        await transport.DeleteFileAsync(Spec);
        (await actions.AddItemAsync(ItemKind.Wish, "wish", "Automate", null)).Ok.Should().BeFalse();
        transport.Files.Should().BeEmpty();
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_fresh_save_cannot_replace_a_newly_occupied_path_even_with_identical_starting_text()
    {
        var transport = new FakeTransport().WithFolder("/repo");
        var actions = new RepoActions(await Open(transport));
        transport.WithFile(Spec, "apps: []\n");
        (await actions.AddPackageAsync(Hit(PackageSourceKind.BrewCask, "firefox"), Destination)).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be("apps: []\n");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Batch_preserves_native_pair_ids_stage_note_and_comments_and_never_touches_legacy_files()
    {
        const string yaml = "- vscode # keep me\n";
        var transport = new FakeTransport().WithFile(Spec, yaml).WithFile("/repo/Brewfile", "# other changes\n");
        var actions = new RepoActions(await Open(transport));
        var mac = Hit(PackageSourceKind.BrewCask, "firefox");
        var win = Hit(PackageSourceKind.Winget, "Mozilla.Firefox");
        (await actions.PackageDestinationsAsync(mac.Ref)).Should().Equal(Destination);
        var pair = new PackageAddition(mac, Destination) { Stage = 10, Note = "Work #1", Counterpart = win.Ref };
        var other = new PackageAddition(win, Destination) { Stage = 20, Note = "Work #2" };
        (await actions.AddPackagesAsync([pair, other, new(Hit(PackageSourceKind.Winget, "bad id"), Destination)])).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be(yaml);

        (await actions.AddPackagesAsync([pair, other, new(Hit(PackageSourceKind.BrewFormula, "wget"), Destination)])).Problem.Should().BeNull();
        var saved = transport.Files[Spec];
        saved.Should().Contain("# keep me").And.NotContain("items:").And.NotContain("groups:").And.NotContain("profiles:");
        var fields = new ProfileEditor(saved).Fields(ProfileComposer.FlatGroup);
        fields.Select(f => f.Key).Should().BeEquivalentTo("apps.vscode", "apps.cask:firefox", "apps.winget:Mozilla.Firefox", "cli.brew:wget");
        fields.Single(f => f.Id == "cask:firefox").Should().BeEquivalentTo(new { Note = "Work #1", Stage = (int?)10 });
        fields.Single(f => f.Id == "winget:Mozilla.Firefox").Should().BeEquivalentTo(new { Note = "Work #2", Stage = (int?)20 });
        transport.Files["/repo/Brewfile"].Should().Be("# other changes\n");
        transport.Files.Should().HaveCount(2);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Plan_is_in_memory_and_rejects_stale_or_substituted_text()
    {
        const string yaml = "apps: [{id: vscode, note: old, stage: 10, os: macos, setup-check: ready}] # keep\n";
        var transport = new FakeTransport().WithFile(Spec, yaml);
        var workspace = await Open(transport);
        var editor = await new RepoActions(workspace).BeginEditAsync(workspace.Items.Single());
        var plan = await editor.PlanAsync(editor.Current with { Note = "new", Stage = 30 });
        plan.Problem.Should().BeNull();
        transport.Files[Spec].Should().Be(yaml);
        var write = plan.Writes.Single();
        write.After.Should().Contain("setup-check").And.Contain("macos").And.Contain("# keep");
        (await editor.SaveAsync(plan with { Writes = [write with { After = "apps: []\n" }] })).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be(yaml);
        transport.WithFile(Spec, yaml + "# independent change\n");
        (await editor.SaveAsync(plan)).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be(yaml + "# independent change\n");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Profile_local_add_edit_and_remove_keep_the_sibling_untouched()
    {
        const string sibling = "  personal: {apps: [vscode]} # unchanged";
        var transport = new FakeTransport().WithFile(Spec, $"profiles:\n{sibling}\n  work: {{cli: [git]}}\n");
        var actions = new RepoActions(await Open(transport, "work"));
        (await actions.AddItemAsync(ItemKind.Wish, "vpn", "Connect", null)).Problem.Should().BeNull();
        var workspace = await Open(transport, "work");
        var editor = await new RepoActions(workspace).BeginEditAsync(workspace.Items.Single(i => i.Id == "wishes.vpn"));
        var plan = await editor.PlanAsync(editor.Current with { Note = "Sign in" });
        (await editor.SaveAsync(plan)).Problem.Should().BeNull();
        new ProfileEditor(transport.Files[Spec]).DirectFields("work").Single(f => f.Key == "wishes.vpn").Value.Should().Be("Sign in");
        workspace = await Open(transport, "work");
        (await new RepoActions(workspace).RemoveAsync(workspace.Items.Single(i => i.Id == "cli.git"))).Problem.Should().BeNull();
        var saved = transport.Files[Spec];
        saved.Should().Contain(sibling).And.NotContain("groups:").And.NotContain("includes:").And.NotContain("overrides:");
        new ProfileEditor(saved).DirectFields("work").Select(f => f.Key).Should().Equal("wishes.vpn");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Same_named_profile_and_group_edit_the_visible_local_declaration_only()
    {
        var transport = new FakeTransport().WithFile(Spec, """
            groups:
              work: {manual: {vpn: Shared}}
            profiles:
              work: {includes: [work], manual: {vpn: Local}}
            """);
        var workspace = await Open(transport, "work");
        var actions = new RepoActions(workspace) { EditGroup = "work" };
        var editor = await actions.BeginEditAsync(workspace.Items.Single());
        editor.Current.Note.Should().Be("Local");
        (await editor.SaveAsync(await editor.PlanAsync(editor.Current with { Note = "Updated" }))).Problem.Should().BeNull();
        var saved = new ProfileEditor(transport.Files[Spec]);
        saved.Fields("work").Single().Value.Should().Be("Shared");
        saved.DirectFields("work").Single().Value.Should().Be("Updated");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Ambiguous_group_writes_require_a_choice_and_a_plan_cannot_change_groups()
    {
        const string yaml = """
            groups:
              base: {apps: [vscode]}
              work: {apps: [vscode], manual: {login: Connect}}
            profiles:
              dev: {includes: [base, work]}
            """;
        var transport = new FakeTransport().WithFile(Spec, yaml);
        var workspace = await Open(transport, "dev");
        var actions = new RepoActions(workspace);
        var item = workspace.Items.Single(i => i.Id == "apps.vscode");
        (await actions.RemoveAsync(item)).Ok.Should().BeFalse();
        (await actions.AddItemAsync(ItemKind.Manual, "login", "Sign in", null)).Ok.Should().BeFalse();
        actions.EditGroup = "work";
        var editor = await actions.BeginEditAsync(workspace.Items.Single(i => i.Id == "manual.login"));
        var plan = await editor.PlanAsync(editor.Current with { Note = "work only" });
        plan.Problem.Should().BeNull();
        actions.EditGroup = "base";
        (await editor.SaveAsync(plan)).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be(yaml);
        (await actions.RemoveAsync(item)).Problem.Should().BeNull();
        var saved = new ProfileEditor(transport.Files[Spec]);
        saved.Fields("base").Should().BeEmpty();
        saved.Fields("work").Single(f => f.Section == "apps").Id.Should().Be("vscode");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Toolchain_edit_uses_raw_versions_and_default_and_retains_other_declarations()
    {
        const string yaml = "toolchains: {node: {via: fnm, versions: ['22']}} # keep\nmanual: {login: Sign in}\n";
        var transport = new FakeTransport().WithFile(Spec, yaml);
        var actions = new RepoActions(await Open(transport));
        actions.ProfileToolchain("node")!.Default.Should().BeNull();
        (await actions.SaveProfileToolchainAsync("node", ToolchainInstaller.Fnm, "22, 24", null, "node")).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be(yaml);
        (await actions.SaveProfileToolchainAsync("node", ToolchainInstaller.Fnm, "22, 24", "24", "node")).Problem.Should().BeNull();
        var field = new RepoActions(await Open(transport)).ProfileToolchain("node")!;
        field.Versions.Should().Equal("22", "24");
        field.Default.Should().Be("24");
        transport.Files[Spec].Should().Contain("# keep").And.Contain("manual: {login: Sign in}");
        transport.Files.Should().HaveCount(1);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Windows_picker_updates_the_typed_choice_and_rejects_duplicate_slots_without_running_checks()
    {
        const string yaml = "settings:\n  windows:\n    show-file-extensions: false # keep\n    unknown: '42'\n";
        var transport = new FakeTransport().WithFile(WindowsSpec, yaml);
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var actions = new RepoActions(await Open(transport));
        (await actions.CurrentChoicesAsync(default)).Should().BeNull();
        var entry = actions.WindowsSettings.Single(i => i.Tweak == "windows-file-extensions-hidden");
        actions.CanChangeSetting(entry, TweakCatalog.ForSetting(entry, TargetOs.Windows)!).Should().BeTrue();
        var library = TweakCatalog.LibraryFor(TargetOs.Windows);
        var shown = library.Single(t => t.Id == "windows-file-extensions-shown");
        var ad = library.Single(t => t.Id == "windows-advertising-id-off");
        var choice = new WindowsChoice(shown.Ref, shown.Title);
        (await actions.SaveWindowsSettingsAsync([choice, choice])).Ok.Should().BeFalse();
        transport.Files[WindowsSpec].Should().Be(yaml);
        (await actions.SaveWindowsSettingsAsync([choice, new(ad.Ref, ad.Title)])).Problem.Should().BeNull();
        var saved = transport.Files[WindowsSpec];
        saved.Should().Contain("# keep").And.Contain("unknown: '42'").And.NotContain("items:");
        var items = ProfileComposer.Preview(saved, null, TargetOs.Windows).Items;
        ProfileSettings.FindTweak(items.Single(i => i.Key == "settings.windows.show-file-extensions"), TargetOs.Windows)!.Ref.Should().Be(shown.Ref);
        ProfileSettings.FindTweak(items.Single(i => i.Key == "settings.windows.advertising-id"), TargetOs.Windows)!.Ref.Should().Be(ad.Ref);
        transport.Files.Should().HaveCount(1);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("'true'")]
    [DataRow("1")]
    [DataRow("'1'")]
    [DataRow("{check: .hermitcrab/settings/check.ps1, apply: .hermitcrab/settings/set.ps1}")]
    public async Task Windows_picker_protects_other_scalar_types_and_custom_scripts(string value)
    {
        var yaml = $"settings:\n  windows:\n    show-file-extensions: {value}\n";
        var transport = new FakeTransport().WithFile(WindowsSpec, yaml);
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var actions = new RepoActions(await Open(transport));
        var shown = TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == "windows-file-extensions-shown");
        (await actions.SaveWindowsSettingsAsync([new(shown.Ref, shown.Title)])).Ok.Should().BeFalse();
        transport.Files[WindowsSpec].Should().Be(yaml);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Mac_picker_writes_the_library_choice_only_and_rejects_modified_commands()
    {
        var transport = new FakeTransport().WithFile(Spec, "apps: []\n");
        var actions = new RepoActions(await Open(transport));
        var tweak = TweakCatalog.LibraryFor(TargetOs.MacOS).Single(t => t.Id == "finder-appleshowallfiles");
        (await actions.AddItemAsync(ItemKind.Setting, tweak.Id, tweak.Title, "edited", tweak.Set, tweak.Id)).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be("apps: []\n");
        (await actions.AddItemAsync(ItemKind.Setting, tweak.Id, tweak.Description, tweak.Check, tweak.Set, tweak.Id)).Problem.Should().BeNull();
        var entry = ProfileComposer.Preview(transport.Files[Spec], null, TargetOs.MacOS).Items.Single();
        ProfileSettings.FindTweak(entry, TargetOs.MacOS)!.Ref.Should().Be(tweak.Ref);
        transport.Files.Keys.Should().Equal(Spec);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Legacy_only_actions_and_unsupported_metadata_cannot_fall_back_to_native_writes()
    {
        var transport = new FakeTransport().WithFile(Spec, "apps: []\n");
        var actions = new RepoActions(await Open(transport));
        var package = new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), Destination);
        (await actions.AddMiseAsync()).Ok.Should().BeFalse();
        (await actions.AddProfileAsync("work")).Ok.Should().BeFalse();
        (await actions.AddPackagesAsync([package with { Recipe = new("unknown", 1) }])).Ok.Should().BeFalse();
        (await actions.AddPackagesAsync([package with { Counterpart = new(PackageSourceKind.Winget, "Mozilla.Firefox") }])).Ok.Should().BeFalse();
        (await actions.AddPackagesAsync([package with { Stage = 0 }])).Ok.Should().BeFalse();
        transport.Files.Keys.Should().Equal(Spec);
        transport.Files[Spec].Should().Be("apps: []\n");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Grouped_package_changes_preserve_setup_metadata_and_do_not_touch_another_group()
    {
        const string yaml = """
            groups:
              base: {apps: [vscode]} # shared
              work:
                cli:
                  - {id: jq, stage: 10, note: old, setup-check: ready, setup-launch: launch, setup-wait: true}
            profiles:
              dev: {includes: [base, work]}
            """;
        var transport = new FakeTransport().WithFile(Spec, yaml);
        var workspace = await Open(transport, "dev");
        var actions = new RepoActions(workspace) { EditGroup = "work" };
        var editor = await actions.BeginEditAsync(workspace.Items.Single(i => i.Id == "cli.jq"));
        var plan = await editor.PlanAsync(editor.Current with { Note = "changed", Stage = 20 });
        plan.Problem.Should().BeNull();
        transport.Files[Spec].Should().Be(yaml);
        (await editor.SaveAsync(plan)).Problem.Should().BeNull();
        var saved = transport.Files[Spec];
        saved.Should().Contain("base: {apps: [vscode]} # shared");
        var entry = ProfileComposer.Preview(saved, "dev", TargetOs.MacOS).Items.Single(i => i.Key == "cli.jq");
        entry.Groups.Should().Equal("work");
        entry.Choice.Should().Be(new ProfileComposer.PackageChoice("jq", 20, "changed", "ready", "launch", true));
        transport.Files.Keys.Should().Equal(Spec);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Folder_and_existing_assets_save_as_references_without_scripts_or_home_copies()
    {
        var transport = new FakeTransport().WithFile(Spec, "apps: []\n")
            .WithFile("/repo/dot_zshrc.tmpl", "existing template")
            .WithFile("/repo/dot_vimrc", "plain")
            .WithFile("/repo/dot_vimrc.tmpl", "ambiguous")
            .WithLink("/repo/dot_bashrc")
            .WithFile("/repo/fonts/Test.ttf", "font");
        transport.FailRead = path => path.StartsWith(transport.Target.HomeDirectory, StringComparison.Ordinal);
        var actions = new RepoActions(await Open(transport));
        (await actions.FindDotfilesAsync()).Should().Equal(".zshrc");
        (await actions.AddDotfilesAsync([".zshrc", ".vimrc"])).Ok.Should().BeFalse();
        transport.Files[Spec].Should().Be("apps: []\n");
        (await actions.AddDotfilesAsync([".zshrc"])).Problem.Should().BeNull();
        actions = new RepoActions(await Open(transport));
        (await actions.FindDotfilesAsync()).Should().BeEmpty();
        (await actions.AddFontAsync("fonts/Test.ttf")).Problem.Should().BeNull();
        actions = new RepoActions(await Open(transport));
        (await actions.AddFolderAsync("documents", @"C:\Data\Documents", "documents-folder")).Problem.Should().BeNull();
        var fields = new ProfileEditor(transport.Files[Spec]).Fields(ProfileComposer.FlatGroup);
        fields.Select(f => f.Key).Should().BeEquivalentTo("dotfiles..zshrc", "fonts.fonts/Test.ttf", "folders.documents");
        transport.Files.Should().HaveCount(5);
        transport.Files["/repo/dot_zshrc.tmpl"].Should().Be("existing template");
        transport.Files["/repo/fonts/Test.ttf"].Should().Be("font");
        transport.Calls.Should().BeEmpty();
    }
}
