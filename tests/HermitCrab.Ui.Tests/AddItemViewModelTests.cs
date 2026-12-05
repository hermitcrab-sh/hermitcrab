using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class AddItemViewModelTests
{
    private sealed class Rig
    {
        public Rig(params CatalogItem[] items)
        {
            Status = StatusRig.Build(items: items.Length == 0 ? null : items);
            Status.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
            Form = new AddItemViewModel(new RepoActions(Status.Workspace), Finished.Add);
        }

        public StatusRig.Rig Status { get; }

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public string Yaml => Status.Transport.Files["/repo/hermitcrab.yaml"];

        public void Choose(ItemKind kind) => Form.Kind = Form.Kinds.Single(k => k.Kind == kind);

        public void ChooseRuntime(string id) => Form.Runtime = Form.Runtimes.Single(r => (string)r.Value == id);
    }

    [TestMethod]
    public async Task An_item_is_written_with_what_was_typed_and_finishes_with_what_happened()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Manual);

        rig.Form.Id = "signin";
        rig.Form.Note = "Sign in";
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("id: \"signin\"").And.Contain("kind: manual").And.Contain("note: \"Sign in\"");
        rig.Finished.Should().Equal("Added signin to hermitcrab.yaml.");
    }

    [TestMethod]
    public async Task Choosing_setting_writes_a_setting_with_its_check()
    {
        var rig = new Rig();

        rig.Form.MoveKind(2);
        rig.Form.Id = "dock";
        rig.Form.Check = "true";
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("kind: setting").And.Contain("check: \"true\"");
    }

    [TestMethod]
    public async Task A_set_command_reaches_the_script_and_the_spec_points_at_it()
    {
        var rig = new Rig();

        rig.Form.MoveKind(2);
        rig.Form.Id = "dock";
        rig.Form.Check = "true";
        rig.Form.Set = "defaults write x y";
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"");
        rig.Status.Transport.Files["/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl"].Should().Contain("defaults write x y");
    }

    [TestMethod]
    public void Browsing_lists_this_os_and_searching_narrows_it()
    {
        var rig = new Rig();

        rig.Form.Browse();

        rig.Form.IsBrowsing.Should().BeTrue();
        rig.Form.Matches.Should().HaveCountGreaterThan(50).And.OnlyContain(t => t.Os == "macos");
        rig.Form.SelectedTweak.Should().Be(rig.Form.Matches[0]);

        rig.Form.Query = "autohide dock";

        rig.Form.Matches.Should().NotBeEmpty().And.OnlyContain(t => t.Category == "Dock");
        rig.Form.SelectedTweak.Should().Be(rig.Form.Matches[0], "the highlight stays on something that's listed");
    }

    [TestMethod]
    public void A_search_with_no_matches_leaves_nothing_to_use()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "no such tweak anywhere";

        rig.Form.UseSelected();

        rig.Form.IsBrowsing.Should().BeTrue();
        rig.Form.Id.Should().BeEmpty();
    }

    [TestMethod]
    public void Using_a_tweak_fills_in_the_form_and_writes_nothing_yet()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "autohide";
        var tweak = rig.Form.SelectedTweak!;

        rig.Form.UseSelected();

        rig.Form.IsBrowsing.Should().BeFalse();
        rig.Form.Kind.Kind.Should().Be(ItemKind.Setting);
        (rig.Form.Id, rig.Form.Note, rig.Form.Check, rig.Form.Set).Should().Be((tweak.Id, tweak.Description, tweak.Check, tweak.Set));
        rig.Form.Focus.Should().Be(AddItemField.Id);
        rig.Yaml.Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_used_tweak_is_added_like_anything_typed()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "autohide";
        var tweak = rig.Form.SelectedTweak!;
        rig.Form.UseSelected();

        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain($"id: \"{tweak.Id}\"").And.Contain("apply:").And.Contain($"tweak: \"{tweak.Id}\"", "the add screen records where it came from");
        rig.Status.Transport.Files[$"/repo/.chezmoiscripts/run_onchange_{tweak.Id}.sh.tmpl"].Should().Contain(tweak.Set).And.Contain("HermitCrab/undo");
    }

    [TestMethod]
    public async Task A_used_tweak_whose_check_was_edited_isnt_recorded_as_from_the_library()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "autohide";
        rig.Form.UseSelected();
        rig.Form.Check += " && true";

        await rig.Form.AddAsync();

        rig.Yaml.Should().NotContain("tweak:");
    }

    [TestMethod]
    public void Esc_on_the_picker_goes_back_with_the_form_as_it_was()
    {
        var rig = new Rig();
        rig.Form.Id = "mine";
        rig.Form.Browse();

        rig.Form.CloseBrowser();

        rig.Form.IsBrowsing.Should().BeFalse();
        rig.Form.Id.Should().Be("mine");
    }

    [TestMethod]
    public void Linux_has_no_catalog_so_browsing_does_nothing_and_isnt_offered()
    {
        var status = StatusRig.Build();
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = HermitCrab.Engine.Transport.TargetOs.Linux };
        var workspace = new HermitCrab.Engine.Workspace(status.Workspace.Context with { Transport = transport, Target = transport.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });

        form.Browse();

        form.IsBrowsing.Should().BeFalse();
        form.Hint.Should().NotContain("browse");

        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        form.ShowsLibrary.Should().BeFalse("only Write your own, with nothing to pick from");
        form.Hint.Should().NotContain("library");
        form.Move(1);
        form.Focus.Should().Be(AddItemField.Id);
    }

    /// <summary>John: the library hid behind /, and called its settings tweaks. Setting's first path is the library,
    /// counted for this OS; ↵ there opens it and writes nothing.</summary>
    [TestMethod]
    public async Task Setting_offers_the_library_first_and_enter_there_opens_it()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);

        rig.Form.ShowsLibrary.Should().BeTrue();
        rig.Form.LibraryText.Should().Be($"Browse {TweakCatalog.For(HermitCrab.Engine.Transport.TargetOs.MacOS).Count} ready-made macOS settings…");
        rig.Form.Hint.Should().StartWith("/ settings library");
        var visited = new List<AddItemField>();
        for (var i = 0; i < 6; i++)
        {
            rig.Form.Move(1);
            visited.Add(rig.Form.Focus);
        }

        visited.Should().Equal(AddItemField.Library, AddItemField.Id, AddItemField.Note, AddItemField.Check, AddItemField.Set, AddItemField.Kind);
        rig.Form.Focus = AddItemField.Library;
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.Hint.Should().StartWith("↵ or / open the settings library");

        await rig.Form.AddAsync();

        rig.Form.IsBrowsing.Should().BeTrue();
        rig.Form.Title.Should().Be("Settings library");
        rig.Yaml.Should().Be("items: []\n", "nothing is written until a setting is picked and added");
    }

    [TestMethod]
    public void Leaving_setting_takes_the_focus_off_the_library()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);
        rig.Form.Focus = AddItemField.Library;

        rig.Choose(ItemKind.Manual);

        rig.Form.Focus.Should().Be(AddItemField.Note);
    }

    [TestMethod]
    [DataRow("defaults read x y", "defaults")]
    [DataRow("exit [int](1 -eq 2)", "shell")]
    [DataRow("[ -f /x ]", "shell")]
    public void The_backend_column_names_the_tool_or_says_shell(string check, string label)
    {
        var item = StatusRig.Catalog(new SpecItem("x", ItemKind.Setting) { Check = check });

        new HermitCrab.Ui.Status.ItemViewModel(item).BackendLabel.Should().Be(label);
    }

    [TestMethod]
    public async Task Whats_wrong_stays_on_the_form()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Manual);

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().Be("Give it an id first.");
        rig.Form.ShowsHint.Should().BeFalse();
        rig.Finished.Should().BeEmpty();
    }

    [TestMethod]
    public void Cancelling_writes_nothing_and_says_nothing()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Manual);

        rig.Form.Id = "signin";
        rig.Form.Cancel();

        rig.Finished.Should().Equal((string?)null);
        rig.Yaml.Should().Be("items: []\n");
    }

    [TestMethod]
    public void Moving_skips_the_check_field_unless_its_a_setting()
    {
        var rig = new Rig();

        rig.Form.Move(-1);
        rig.Form.Focus.Should().Be(AddItemField.Note, "wrapping round from the kinds");

        rig.Form.Focus = AddItemField.Kind;
        rig.Form.MoveKind(2);
        rig.Form.Move(-1);
        rig.Form.Focus.Should().Be(AddItemField.Set);
    }

    [TestMethod]
    public void Leaving_setting_takes_the_focus_off_the_hidden_check_field()
    {
        var rig = new Rig();
        rig.Form.MoveKind(2);
        rig.Form.Focus = AddItemField.Check;

        rig.Form.MoveKind(1);

        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.Kind.Kind.Should().Be(ItemKind.Manual);
    }

    [TestMethod]
    public void Exactly_one_kind_is_selected_at_a_time()
    {
        var rig = new Rig();

        rig.Form.Kinds[1].IsSelected = true;

        rig.Form.Kinds.Select(k => k.IsSelected).Should().Equal(false, true, false, false, false);
    }

    [TestMethod]
    public void A_toolchain_offers_this_oss_runtimes_and_who_can_install_each_with_a_version_and_id_to_start_from()
    {
        var rig = new Rig();

        rig.Form.MoveKind(1);

        rig.Form.IsToolchain.Should().BeTrue();
        rig.Form.Title.Should().Be("Add a toolchain");
        rig.Form.Runtimes.Select(r => r.Label).Should().Equal("Node.js", "Python", ".NET SDK", "Rust");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("fnm", "mise", "official");
        (rig.Form.Version, rig.Form.Id).Should().Be(("24", "node-24"));
        rig.Form.InstallerHelp.Should().StartWith("Built for Node");
    }

    /// <summary>John: packages, toolchain, setting, manual, wish; what a new user comes for first is chosen.</summary>
    [TestMethod]
    public void The_kinds_start_with_package_and_end_with_wish()
    {
        var rig = new Rig();

        rig.Form.Kinds.Select(k => k.Kind).Should().Equal(ItemKind.Package, ItemKind.Toolchain, ItemKind.Setting, ItemKind.Manual, ItemKind.Wish);
        rig.Form.Kind.Kind.Should().Be(ItemKind.Package);
        rig.Form.Title.Should().Be("Add a package");
        rig.Form.Kinds.Select(k => k.Label).Should().Equal("Package", "Toolchain", "Setting", "Manual", "Wish");
    }

    /// <summary>John: which is the preferred setup wasn't clear. The catalog's recommendation is first, chosen and
    /// marked, and its facts show beside it; .NET's is Microsoft's own, where IDEs and workloads look.</summary>
    [TestMethod]
    public void Each_runtimes_recommended_installer_is_first_chosen_and_marked()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Toolchain);

        foreach (var (runtime, recommended) in new[] { ("node", "fnm"), ("python", "mise"), ("dotnet", "official"), ("rust", "official") })
        {
            rig.ChooseRuntime(runtime);

            rig.Form.Installer.Should().BeSameAs(rig.Form.Installers[0], runtime);
            rig.Form.Installer!.Label.Should().Be(recommended, runtime);
            rig.Form.Installers.Select(i => i.IsRecommended).Should().Equal(rig.Form.Installers.Select((_, n) => n == 0), runtime);
            rig.Form.InstallerFacts.Select(f => f.Label).Should().Equal("Where", "Versions", "Updates", "Password", "Found by", "Shell");
            rig.Form.InstallerFacts.Should().OnlyContain(f => f.Value.Length > 0, runtime);
        }

        rig.ChooseRuntime("dotnet");
        rig.Form.InstallerFacts[0].Value.Should().StartWith("/usr/local/share/dotnet");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("official", "official · user", "mise");
        rig.Form.Installer = rig.Form.Installers[2];
        rig.Form.InstallerHelp.Should().Contain("per project");
        rig.Form.InstallerFacts.Single(f => f.Label == "Found by").Value.Should().Contain("DOTNET_ROOT");
    }

    /// <summary>John: a toolchain's id carries its major when a version is pinned (dotnet-10, python-3.13), and is the
    /// bare runtime without one; it's only a suggestion, so one typed stays.</summary>
    [TestMethod]
    public void The_suggested_id_follows_the_runtime_and_the_versions_major_until_one_is_typed()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Toolchain);
        rig.ChooseRuntime("dotnet");
        rig.Form.Id.Should().Be("dotnet-10");

        rig.Form.Version = "10.0.100";
        rig.Form.Id.Should().Be("dotnet-10");
        rig.Form.Version = "latest";
        rig.Form.Id.Should().Be("dotnet");
        rig.ChooseRuntime("python");
        rig.Form.Version = "3.13.1";
        rig.Form.Id.Should().Be("python-3.13");

        rig.Form.Id = "py";
        rig.Form.Version = "3.14";
        rig.ChooseRuntime("node");
        rig.Form.Id.Should().Be("py", "the user's own id stays");
    }

    /// <summary>Arrowing past Toolchain on the way to Manual left node-24 in a manual step's Id.</summary>
    [TestMethod]
    public void Leaving_toolchain_takes_its_suggested_id_but_not_a_typed_one()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Toolchain);
        rig.Form.Id.Should().Be("node-24");

        rig.Choose(ItemKind.Manual);
        rig.Form.Id.Should().BeEmpty();

        rig.Choose(ItemKind.Toolchain);
        rig.Form.Id = "node";
        rig.Choose(ItemKind.Manual);
        rig.Form.Id.Should().Be("node");
    }

    [TestMethod]
    public void A_suggested_id_the_spec_has_already_gets_a_number()
    {
        var rig = new Rig(
            StatusRig.Catalog(new SpecItem("dotnet-10", ItemKind.Toolchain) { Runtime = "dotnet", Via = ToolchainInstaller.Official, Version = "10" }),
            StatusRig.Catalog(new SpecItem("dotnet-10-2", ItemKind.Manual)),
            StatusRig.Catalog(new SpecItem("node-24", ItemKind.Manual)));
        rig.Choose(ItemKind.Toolchain);
        rig.Form.Id.Should().Be("node-24-2", "the first number is 2");

        rig.ChooseRuntime("dotnet");

        rig.Form.Id.Should().Be("dotnet-10-3");
        rig.Form.Version = "9";
        rig.Form.Id.Should().Be("dotnet-9");
    }

    [TestMethod]
    public void Another_runtime_offers_only_its_installers_and_brings_its_own_version_and_id()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(2);
        rig.Form.Installer!.Label.Should().Be("official");
        rig.Form.InstallerFacts.Single(f => f.Label == "Versions").Value.Should().Be("one version only");

        rig.Form.Focus = AddItemField.Runtime;
        rig.Form.MoveChoice(1);

        rig.Form.Runtime.Label.Should().Be("Python");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("mise", "official");
        rig.Form.Installer!.Label.Should().Be("mise", "a new runtime starts from its recommended installer");
        (rig.Form.Version, rig.Form.Id).Should().Be(("3.14", "python-3.14"));
        rig.Form.Installers.Count(i => i.IsSelected).Should().Be(1);
    }

    [TestMethod]
    public void A_toolchain_moves_through_its_own_fields_and_its_choices_arent_typing()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        var visited = new List<AddItemField>();
        for (var i = 0; i < 7; i++)
        {
            rig.Form.Move(1);
            visited.Add(rig.Form.Focus);
        }

        visited.Should().Equal(AddItemField.Runtime, AddItemField.Installer, AddItemField.FnmDefault, AddItemField.Version, AddItemField.Id,
            AddItemField.Note, AddItemField.Kind);
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.Hint.Should().StartWith("←→ choose");
        rig.Form.Focus = AddItemField.Version;
        rig.Form.IsTyping.Should().BeTrue();
    }

    [TestMethod]
    public async Task Adding_a_toolchain_writes_it_and_what_its_installer_needs()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);

        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("id: \"node-24\"").And.Contain("kind: toolchain").And.Contain("runtime: node").And.Contain("via: fnm").And.Contain("version: \"24\"");
        rig.Status.Transport.Files["/repo/Brewfile"].Should().Be("brew \"fnm\"\n");
        rig.Finished.Should().ContainSingle().Which.Should().StartWith("Added node-24 to hermitcrab.yaml: Node.js 24 through fnm.");
    }

    [TestMethod]
    public async Task Dotnet_on_a_mac_offers_both_official_installers_the_pkg_first_and_per_user_by_name()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.Focus = AddItemField.Runtime;
        rig.Form.MoveChoice(2);

        rig.Form.Installers.Select(i => i.Label).Should().Equal("official", "official · user", "mise");
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(1);
        rig.Form.InstallerFacts[0].Value.Should().StartWith("~/.dotnet, per user");
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("runtime: dotnet").And.Contain("via: official").And.Contain("installer: user");
    }

    [TestMethod]
    public async Task Through_fnm_the_form_asks_whether_it_is_fnms_default_and_writes_it_when_ticked()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.IsFnm.Should().BeTrue("fnm is recommended for Node");
        rig.Form.Focus = AddItemField.Installer;

        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.FnmDefault);
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.MoveChoice(1);
        rig.Form.FnmDefault.Should().BeTrue();
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("via: fnm").And.Contain("default: true");
    }

    [TestMethod]
    public void Leaving_fnm_takes_the_focus_off_its_default_box()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.Focus = AddItemField.FnmDefault;

        rig.Form.Installer = rig.Form.Installers[1];

        rig.Form.Focus.Should().Be(AddItemField.Installer);
    }

    [TestMethod]
    public void A_toolchains_backend_column_is_who_installs_it()
    {
        var item = StatusRig.Catalog(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" });

        new HermitCrab.Ui.Status.ItemViewModel(item).BackendLabel.Should().Be("fnm");
    }
}
