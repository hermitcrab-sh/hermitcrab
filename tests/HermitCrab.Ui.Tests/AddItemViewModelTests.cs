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
        public Rig()
        {
            Status.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
            Form = new AddItemViewModel(new RepoActions(Status.Workspace), Finished.Add);
        }

        public StatusRig.Rig Status { get; } = StatusRig.Build();

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public string Yaml => Status.Transport.Files["/repo/hermitcrab.yaml"];
    }

    [TestMethod]
    public async Task An_item_is_written_with_what_was_typed_and_finishes_with_what_happened()
    {
        var rig = new Rig();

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

        rig.Yaml.Should().Contain($"id: \"{tweak.Id}\"").And.Contain("apply:");
        rig.Status.Transport.Files[$"/repo/.chezmoiscripts/run_onchange_{tweak.Id}.sh.tmpl"].Should().Contain(tweak.Set);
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

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().Be("Give it an id first.");
        rig.Form.ShowsHint.Should().BeFalse();
        rig.Finished.Should().BeEmpty();
    }

    [TestMethod]
    public void Cancelling_writes_nothing_and_says_nothing()
    {
        var rig = new Rig();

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

        rig.Form.MoveKind(-1);

        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.Kind.Kind.Should().Be(ItemKind.Wish);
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

        rig.Form.MoveKind(3);

        rig.Form.IsToolchain.Should().BeTrue();
        rig.Form.Title.Should().Be("Add a toolchain");
        rig.Form.Runtimes.Select(r => r.Label).Should().Equal("Node.js", "Python", ".NET SDK", "Rust");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("mise", "fnm", "official");
        (rig.Form.Version, rig.Form.Id).Should().Be(("24", "node"));
        rig.Form.InstallerHelp.Should().StartWith("A [tools] entry in mise's config");
    }

    [TestMethod]
    public void Another_runtime_offers_only_its_installers_and_brings_its_own_version_and_id()
    {
        var rig = new Rig();
        rig.Form.MoveKind(3);
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(1);
        rig.Form.Installer!.Label.Should().Be("fnm");
        rig.Form.InstallerHelp.Should().Contain("Shell: eval \"$(fnm env --use-on-cd --shell zsh)\"");

        rig.Form.Focus = AddItemField.Runtime;
        rig.Form.MoveChoice(1);

        rig.Form.Runtime.Label.Should().Be("Python");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("mise", "official");
        rig.Form.Installer!.Label.Should().Be("mise", "fnm doesn't install Python, so the first that does");
        (rig.Form.Version, rig.Form.Id).Should().Be(("3.14", "python"));
        rig.Form.Installers.Count(i => i.IsSelected).Should().Be(1);
    }

    [TestMethod]
    public void A_toolchain_moves_through_its_own_fields_and_its_choices_arent_typing()
    {
        var rig = new Rig();
        rig.Form.MoveKind(3);
        var visited = new List<AddItemField>();
        for (var i = 0; i < 6; i++)
        {
            rig.Form.Move(1);
            visited.Add(rig.Form.Focus);
        }

        visited.Should().Equal(AddItemField.Runtime, AddItemField.Installer, AddItemField.Version, AddItemField.Id, AddItemField.Note, AddItemField.Kind);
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
        rig.Form.MoveKind(3);
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(1);

        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("kind: toolchain").And.Contain("runtime: node").And.Contain("via: fnm").And.Contain("version: \"24\"");
        rig.Status.Transport.Files["/repo/Brewfile"].Should().Be("brew \"fnm\"\n");
        rig.Finished.Should().ContainSingle().Which.Should().StartWith("Added node to hermitcrab.yaml: Node.js 24 through fnm.");
    }

    [TestMethod]
    public async Task Dotnet_on_a_mac_offers_both_official_installers_the_pkg_first_and_per_user_by_name()
    {
        var rig = new Rig();
        rig.Form.MoveKind(3);
        rig.Form.Focus = AddItemField.Runtime;
        rig.Form.MoveChoice(2);

        rig.Form.Installers.Select(i => i.Label).Should().Equal("mise", "official", "official · user");
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(2);
        rig.Form.InstallerHelp.Should().StartWith("Microsoft's dotnet-install.sh, per user");
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("runtime: dotnet").And.Contain("via: official").And.Contain("installer: user");
    }

    [TestMethod]
    public async Task Through_fnm_the_form_asks_whether_it_is_fnms_default_and_writes_it_when_ticked()
    {
        var rig = new Rig();
        rig.Form.MoveKind(3);
        rig.Form.IsFnm.Should().BeFalse("mise is first");
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(1);
        rig.Form.IsFnm.Should().BeTrue();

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
        rig.Form.MoveKind(3);
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(1);
        rig.Form.Focus = AddItemField.FnmDefault;

        rig.Form.Installer = rig.Form.Installers[0];

        rig.Form.Focus.Should().Be(AddItemField.Installer);
    }

    [TestMethod]
    public void A_toolchains_backend_column_is_who_installs_it()
    {
        var item = StatusRig.Catalog(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" });

        new HermitCrab.Ui.Status.ItemViewModel(item).BackendLabel.Should().Be("fnm");
    }
}
