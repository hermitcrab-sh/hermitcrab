using HermitCrab.Engine;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class AddItemCompositionTests
{
    private const string File = "/repo/hermitcrab.yaml";

    private static async Task<Workspace> Load(FakeTransport transport, string? profile = null) =>
        (await Workspace.LoadForEditingAsync(transport, "/repo", transport.Files[File], profile)).Workspace!;

    private static AddItemViewModel Add(Workspace workspace, ItemKind kind, Action<string?> finished, string? group = null)
    {
        var form = new AddItemViewModel(new RepoActions(workspace) { EditGroup = group }, finished,
            () => new PackageSearch([], workspace.Items));
        form.Kind = form.Kinds.Single(k => k.Kind == kind);
        return form;
    }

    [TestMethod]
    [DataRow("apps: [vscode]\n", null, null)]
    [DataRow("profiles:\n  work:\n    apps: [vscode]\n", "work", null)]
    [DataRow("groups:\n  dev:\n    apps: [vscode]\nprofiles:\n  work:\n    includes: [dev]\n", "work", "dev")]
    public async Task Node_can_be_added_edited_and_reopened_with_both_versions_and_an_explicit_default(
        string source, string? profile, string? group)
    {
        var transport = new FakeTransport().WithFile(File, "# keep me\n" + source);
        var added = new List<string?>();
        var edits = new List<ItemEdited?>();
        var form = Add(await Load(transport, profile), ItemKind.Toolchain, added.Add, group);
        form.Runtime = form.Runtimes.Single(r => (string)r.Value == "node");
        form.Installer = form.Installers.Single(i => i.Label == "fnm");
        form.Version = "22,24";
        form.ShowsDefaultHint.Should().BeTrue();
        form.Focus = AddItemField.Version;
        form.Move(1);
        form.Focus.Should().Be(AddItemField.DefaultVersion);
        form.IsTyping.Should().BeFalse();
        form.MoveChoice(1);
        form.MoveChoice(1);
        form.PreferredVersion.Should().Be("24");
        form.ShowsDefaultHint.Should().BeFalse();
        form.Move(1);
        form.Focus.Should().Be(AddItemField.Kind);
        form.ShowsId.Should().BeFalse();
        form.Id.Should().BeEmpty();
        form.ShowsNote.Should().BeFalse();
        form.ShowsFnmDefault.Should().BeFalse();
        transport.Files[File].Should().Be("# keep me\n" + source);
        await form.AddAsync();
        form.Problem.Should().BeNull();
        added.Should().ContainSingle();

        async Task<AddItemViewModel> Reopen()
        {
            var workspace = await Load(transport, profile);
            var actions = new RepoActions(workspace) { EditGroup = group };
            var node = workspace.Items.Single(i => i.Id == "toolchains.node");
            return AddItemViewModel.ForProfileToolchain(actions, node, edits.Add);
        }

        var edit = await Reopen();
        edit.IsEditing.Should().BeTrue();
        edit.ShowsId.Should().BeFalse();
        edit.Installer!.Label.Should().Be("fnm");
        edit.Version.Should().Be("22, 24");
        edit.PreferredVersion.Should().Be("24");
        edit.DefaultOptions.Single(o => o.IsSelected).Label.Should().Be("24");
        edit.DefaultOptions.Single(o => o.Label == "22").IsSelected = true;
        await edit.AddAsync();
        edit.Problem.Should().BeNull();
        edits.Single().Should().BeEquivalentTo(new { Id = "toolchains.node", Wrote = true });

        var changed = await Reopen();
        changed.PreferredVersion.Should().Be("22");
        changed.DefaultOptions.Single(o => o.Label == "24").IsSelected = true;
        await changed.AddAsync();
        var final = await Reopen();
        final.Version.Should().Be("22, 24");
        final.PreferredVersion.Should().Be("24");
        final.EditChanges.Should().Be("Nothing changed yet.");
        var saved = transport.Files[File];
        await final.AddAsync();
        edits.Last()!.Wrote.Should().BeFalse();
        transport.Files[File].Should().Be(saved).And.Contain("# keep me").And.Contain("vscode");
        if (group is null)
        {
            saved.Should().NotContain("groups:");
        }
        if (profile is null)
        {
            saved.Should().NotContain("profiles:");
        }
        transport.Files.Keys.Should().Equal(File);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Changing_installers_preserves_the_list_and_only_managed_installers_offer_a_default()
    {
        const string yaml = "toolchains:\n  node: {via: fnm, versions: ['22', '24'], default: '24'}\n";
        var transport = new FakeTransport().WithFile(File, yaml);
        var workspace = await Load(transport);
        var form = AddItemViewModel.ForProfileToolchain(new RepoActions(workspace), workspace.Items.Single(), _ => { });
        form.Installer = form.Installers.Single(i => i.Label == "mise");
        form.Version.Should().Be("22, 24");
        form.DefaultOptions.Single(o => o.IsSelected).Label.Should().Be("24");
        form.Focus = AddItemField.DefaultVersion;
        form.Installer = form.Installers.Single(i => i.Label == "official");
        form.Focus.Should().Be(AddItemField.Installer);
        form.Version.Should().Be("22, 24");
        form.ShowsVersionPicker.Should().BeFalse();
        form.DefaultOptions.Should().BeEmpty();
        form.Move(1);
        form.Focus.Should().Be(AddItemField.Version);
        form.Move(1);
        form.Focus.Should().Be(AddItemField.Installer);
        form.Installer = form.Installers.Single(i => i.Label == "fnm");
        form.DefaultOptions.Single(o => o.IsSelected).Label.Should().Be("24");
        form.Version = " 22, ,22, 26,";
        form.DefaultOptions.Select(o => o.Label).Should().Equal("Not set here", "22", "26");
        form.DefaultOptions.Single(o => o.IsSelected).Label.Should().Be("Not set here");
        form.ShowsDefaultHint.Should().BeTrue();
        form.Version = "22, 24";
        form.DefaultOptions.Single(o => o.IsSelected).Label.Should().Be("24");
        form.Cancel();
        transport.Files[File].Should().Be(yaml);
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Another_group_can_supply_the_default_without_copying_it_to_the_edited_declaration()
    {
        const string yaml = """
            groups:
              base:
                toolchains:
                  node: {via: fnm, versions: ["24"], default: "24"}
              dev:
                toolchains:
                  node: {via: fnm, versions: ["20", "22"]}
            profiles:
              work:
                includes: [base, dev]
            """;
        var transport = new FakeTransport().WithFile(File, yaml);
        var workspace = await Load(transport, "work");
        var actions = new RepoActions(workspace) { EditGroup = "dev" };
        var form = AddItemViewModel.ForProfileToolchain(actions, workspace.Items.Single(), _ => { });
        form.Version.Should().Be("20, 22");
        form.PreferredVersion.Should().BeNull();
        form.Version = "20, 22, 26";
        await form.AddAsync();
        form.Problem.Should().BeNull();
        var editor = new ProfileEditor(transport.Files[File]);
        editor.Fields("base").Single().Default.Should().Be("24");
        var changed = editor.Fields("dev").Single();
        changed.Versions.Should().Equal("20", "22", "26");
        changed.Default.Should().BeNull();
    }

    [TestMethod]
    public async Task A_native_package_keeps_the_stage_and_note_and_only_targets_the_composition()
    {
        var transport = new FakeTransport().WithFile(File, "apps: []\n");
        var form = Add(await Load(transport), ItemKind.Package, _ => { });
        form.SearchPackages();
        form.SelectedResult = new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"), "Tailscale");
        await form.UseResultAsync();
        form.ShowsRecipe.Should().BeTrue();
        form.RecipeOn.Should().BeTrue();
        form.ShowsStage.Should().BeTrue();
        form.ShowsNote.Should().BeTrue();
        form.ShowsDestinations.Should().BeFalse();
        form.PackageWrites.Should().Contain("hermitcrab.yaml").And.NotContain("Brewfile");
        form.Note = "VPN";
        form.Stage = "20";
        await form.AddAsync();
        form.Problem.Should().BeNull();
        transport.Files.Keys.Should().Equal(File);
        transport.Files[File].Should().Contain("tailscale-app").And.Contain("VPN").And.Contain("20").And.Contain("recipe: tailscale@1").And.NotContain("setup-check");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Official_versions_are_saved_without_a_default_or_an_installer_variant()
    {
        var transport = new FakeTransport().WithFile(File, "apps: []\n");
        var form = Add(await Load(transport), ItemKind.Toolchain, _ => { });
        form.Runtime = form.Runtimes.Single(r => (string)r.Value == "dotnet");
        form.Installers.Select(i => i.Label).Should().Equal("official", "mise");
        form.Installer = form.Installers.Single(i => i.Label == "mise");
        form.Version = "9, 10";
        form.PreferredVersion = "10";
        form.Installer = form.Installers.Single(i => i.Label == "official");
        await form.AddAsync();
        form.Problem.Should().BeNull();
        var field = new RepoActions(await Load(transport)).ProfileToolchain("dotnet")!;
        field.Via.Should().Be("official");
        field.Versions.Should().Equal("9", "10");
        field.Default.Should().BeNull();
    }

    [TestMethod]
    [DataRow("apps: []\n", null, null, "dock-autohide-time-modifier-0")]
    [DataRow("profiles: {work: {cli: [git]}}\n", "work", null, "finder-appleshowallfiles")]
    [DataRow("groups: {base: {apps: []}}\nprofiles: {work: {includes: [base]}}\n", "work", "base", "dock-autohide")]
    public async Task A_library_pick_saves_the_selected_value_without_embedding_or_executing_commands(
        string source, string? profile, string? group, string id)
    {
        var transport = new FakeTransport().WithFile(File, source);
        var form = Add(await Load(transport, profile), ItemKind.Setting, _ => { }, group);
        form.Browse();
        var selected = form.Matches.Single(t => t.Id == id);
        form.SelectedTweak = selected;
        form.UseSelected();
        transport.Files[File].Should().Be(source);

        await form.AddAsync();

        form.Problem.Should().BeNull();
        var saved = transport.Files[File];
        saved.Should().NotContain(selected.Check).And.NotContain(selected.Set);
        var entry = ProfileComposer.Preview(saved, profile, transport.Target.Os).Items.Single(e => e.Kind == ItemKind.Setting);
        ProfileSettings.FindTweak(entry, transport.Target.Os)!.Ref.Should().Be(selected.Ref);
        transport.Files.Should().ContainSingle();
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Returning_to_custom_settings_cannot_reuse_library_commands(bool changeKind)
    {
        var transport = new FakeTransport().WithFile(File, "apps: []\n");
        var form = Add(await Load(transport), ItemKind.Setting, _ => { });
        form.Browse();
        form.SelectedTweak = form.Matches.Single(t => t.Id == "dock-autohide");
        form.UseSelected();
        form.Hint.Should().Contain("w write your own");
        if (changeKind)
        {
            form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Manual);
            form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        }
        else
        {
            form.WriteYourOwn();
        }

        form.ShowsEditableSetting.Should().BeTrue();
        form.Id.Should().BeEmpty();
        form.Check.Should().BeEmpty();
        form.Set.Should().BeEmpty();
        form.Id = "custom";
        form.Check = ".hermitcrab/settings/check.sh";
        form.Set = ".hermitcrab/settings/apply.sh";
        await form.AddAsync();
        form.Problem.Should().BeNull();
        transport.Files[File].Should().Contain("custom").And.Contain(form.Check).And.Contain(form.Set)
            .And.NotContain("autohide").And.NotContain("defaults");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("- vscode\n", null, null)]
    [DataRow("profiles: {work: {apps: [vscode]}}\n", "work", null)]
    [DataRow("groups: {dev: {apps: [vscode]}}\nprofiles: {work: {includes: [dev]}}\n", "work", "dev")]
    public async Task Folder_form_submits_the_selected_name_without_an_id_field(string yaml, string? profile, string? group)
    {
        var transport = new FakeTransport().WithFile(File, yaml);
        var added = new List<string?>();
        var form = Add(await Load(transport, profile), ItemKind.Folder, added.Add, group);
        form.ShowsId.Should().BeFalse();
        form.Id.Should().BeEmpty();
        form.Folder = form.Folders.Single(f => (string)f.Value == "documents");
        form.FolderPath = @"C:\Data\Documents";
        await form.AddAsync();
        form.Problem.Should().BeNull();
        added.Should().ContainSingle();
        var editor = new ProfileEditor(transport.Files[File]);
        var fields = profile is not null && group is null ? editor.DirectFields(profile) : editor.Fields(group ?? ProfileComposer.FlatGroup);
        fields.Single(f => f.Key == "folders.documents").Value.Should().Be(form.FolderPath);
        fields.Should().Contain(f => f.Key == "apps.vscode");
        transport.Calls.Should().BeEmpty();
        transport.Files.Should().ContainSingle();
    }

    [TestMethod]
    public async Task Composition_offers_repository_paths_and_library_choices_without_running_checks()
    {
        var transport = new FakeTransport().WithFile(File, "apps: []\n");
        var form = Add(await Load(transport), ItemKind.Folder, _ => { });
        form.ShowsId.Should().BeFalse();
        form.ShowsNote.Should().BeFalse();
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Font);
        form.FontPathPlaceholder.Should().StartWith("fonts/");
        form.ShowsNote.Should().BeFalse();
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        form.ShowsStage.Should().BeFalse();
        form.CheckPlaceholder.Should().StartWith(".hermitcrab/settings/");
        form.SetPlaceholder.Should().StartWith(".hermitcrab/settings/");
        form.Browse();
        form.UseSelected();
        form.ShowsLibrary.Should().BeTrue();
        form.ShowsMachineSetting.Should().BeTrue();
        form.ShowsId.Should().BeFalse();
        form.ShowsNote.Should().BeFalse();
        form.ShowsCheck.Should().BeFalse();
        form.ShowsSet.Should().BeFalse();
        transport.Calls.Should().BeEmpty();
        transport.Files[File].Should().Be("apps: []\n");
    }
}
