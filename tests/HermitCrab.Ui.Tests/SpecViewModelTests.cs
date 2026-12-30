using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Tests;

/// <summary>File selection, source lines, profile scope and change markers in the Spec model.</summary>
[TestClass]
public sealed class SpecViewModelTests
{
    [TestMethod]
    public async Task The_spec_view_lists_the_files_hermitcrab_uses_grouped_and_marked_for_this_mac_of_the_work_profile()
    {
        var spec = await SpecRig.Checked(SpecRig.Build());

        await spec.LoadAsync();

        spec.Nodes.Select(n => n.Label).Should().Equal("Spec", "Packages", "mise", "chezmoi scripts", "Machines");
        spec.Nodes.SelectMany(n => n.Children).Select(n => (n.File!.Path, n.File.Applies, n.Mark)).Should().Equal(
            ("hermitcrab.yaml", true, "✓"),
            (SpecRig.WorkBrew, true, "~"),
            (SpecRig.WorkWinget, false, ""),
            (SpecRig.HomeBrew, false, "+"),
            (SpecRig.WorkMise, true, "✓"),
            (".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", true, "✓"),
            (".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", false, ""),
            (".chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl", true, "✓"),
            ("fleet/test-mac.yaml", true, "✓"));
        spec.Nodes.SelectMany(n => n.Children).Single(n => n.File!.Path == SpecRig.HomeBrew).File!.For.Should().Be("home profile · macOS");
        spec.Nodes.SelectMany(n => n.Children).Select(n => n.Label).Should().Equal("hermitcrab.yaml", "Brewfile", "configuration.dsc.yaml", "Brewfile",
            "config.toml", "install-packages.sh", "install-packages.ps1", "caps-to-escape.sh", "test-mac.yaml");
    }

    [TestMethod]
    public async Task On_windows_the_winget_files_and_powershell_scripts_apply_and_the_brewfiles_dont()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        foreach (var file in new[] { "hermitcrab.yaml", "Brewfile", "configuration.dsc.yaml", SpecRig.WorkBrew, SpecRig.WorkWinget, SpecRig.HomeWinget,
                     ".chezmoiscripts\\run_onchange_before_install-packages.sh.tmpl", ".chezmoiscripts\\run_onchange_before_install-packages.ps1.tmpl" })
        {
            transport.WithFile($"C:\\repo\\{file.Replace('/', '\\')}", "x\n");
        }

        var context = new CheckContext(transport, transport.Target, "C:\\repo", new FleetState("test-pc")) { Profile = "work" };
        var workspace = new Workspace(context, [], []) { RepoProfiles = ["work", "home"] };

        var files = await SpecFiles.ListAsync(workspace);

        files.Select(f => (f.Path, f.Applies)).Should().Equal(
            ("hermitcrab.yaml", true),
            (SpecRig.WorkBrew, false),
            (SpecRig.WorkWinget, true),
            (SpecRig.HomeWinget, false),
            (".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", false),
            (".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", true));
    }

    [TestMethod]
    public async Task The_fleet_file_isnt_a_change_as_the_save_step_doesnt_count_it()
    {
        var rig = SpecRig.Build();

        var changes = await SpecFiles.ChangesAsync(rig.Workspace.Context);

        changes.Should().BeEquivalentTo(new Dictionary<string, FileChange> { [SpecRig.WorkBrew] = FileChange.Modified, [SpecRig.HomeBrew] = FileChange.New });
    }

    [TestMethod]
    public async Task The_status_selection_opens_its_brewfile_at_its_line_and_only_that_line_is_marked()
    {
        var rig = SpecRig.Build();
        var spec = await SpecRig.Checked(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));

        await spec.LoadAsync();

        spec.SelectedPath.Should().Be(SpecRig.WorkBrew);
        spec.ContentTitle.Should().Be($"[2] {SpecRig.WorkBrew}");
        spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal(3);
        spec.Lines.Single(l => l.IsItem).Text.Should().Be("brew \"ripgrep\"");
        spec.MarkedItem.Should().Be("ripgrep");
        spec.FirstItemLine.Should().Be(3);
        spec.Lines.Select(l => l.Number).Should().Equal(1, 2, 3, 4);
    }

    [TestMethod]
    public async Task In_hermitcrab_yaml_the_items_whole_entry_is_marked_but_not_the_blank_line_and_comment_before_the_next()
    {
        var rig = SpecRig.Build();
        var spec = await SpecRig.Checked(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));
        await spec.LoadAsync();

        await spec.SelectAsync(spec.Nodes[0].Children[0]);

        spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal(4, 5);
    }

    [TestMethod]
    public async Task A_settings_entry_ends_before_profiles_and_opens_before_its_script()
    {
        var rig = SpecRig.Build();
        var spec = await SpecRig.Checked(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "caps-to-escape"));

        await spec.LoadAsync();

        spec.SelectedPath.Should().Be("hermitcrab.yaml");
        spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal(9, 10, 11);

        await spec.SelectAsync(spec.Nodes[3].Children[2]);
        spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal([1, 2], "a setting's own script is all its");
    }

    [TestMethod]
    public async Task An_item_no_file_lists_marks_nothing()
    {
        var rig = SpecRig.Build();
        var spec = await SpecRig.Checked(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == ".zshrc"));

        await spec.LoadAsync();

        spec.SelectedPath.Should().Be("hermitcrab.yaml");
        spec.Lines.Should().NotContain(l => l.IsItem);
        spec.MarkedItem.Should().BeNull();
    }

    [TestMethod]
    public async Task The_uncommitted_lines_are_marked_and_counted_and_a_new_file_is_new_throughout()
    {
        var rig = SpecRig.Build();
        var spec = await SpecRig.Checked(rig);
        await spec.LoadAsync();

        await spec.SelectAsync(spec.Nodes[1].Children.Single(n => n.File!.Path == SpecRig.WorkBrew));
        spec.Lines.Where(l => l.IsChanged).Select(l => l.Number).Should().Equal(3);
        spec.Caption.Should().Be("applies here · work profile · macOS · 1 line changed, not committed");

        await spec.SelectAsync(spec.Nodes[1].Children.Single(n => n.File!.Path == SpecRig.HomeBrew));
        spec.Lines.Should().OnlyContain(l => l.IsChanged);
        spec.Caption.Should().Be("not for this machine · home profile · macOS · new, not committed");

        await spec.SelectAsync(spec.Nodes[0].Children[0]);
        spec.Lines.Should().NotContain(l => l.IsChanged);
        spec.Caption.Should().Be("applies here · every machine");
    }

    [TestMethod]
    public async Task Lines_taken_out_after_the_last_line_show_as_an_unnumbered_end()
    {
        var rig = StatusRig.Build(items: [SpecRig.Ripgrep], profile: "work", repoProfiles: ["work", "home"]);
        rig.Transport.Expect(c => c.Executable == "git" && c.Arguments.Contains("diff") && c.Arguments.Contains(SpecRig.WorkBrew),
            Results.Ok("@@ -5,2 +4,0 @@\n-brew \"wget\"\n-brew \"curl\"\n"));
        var spec = await SpecRig.Checked(SpecRig.Build(rig));
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));

        await spec.LoadAsync();

        spec.Lines.Should().HaveCount(5);
        spec.Lines[^1].Should().Match<SpecLine>(l => l.IsEnd && l.NumberText == "" && l.Change == "-" && l.RemovedBefore == 2);
        spec.Lines[3].NumberText.Should().Be("4");
        spec.Caption.Should().EndWith("2 lines changed, not committed");
    }

    [TestMethod]
    public async Task A_group_shows_what_its_files_are_for()
    {
        var spec = await SpecRig.Checked(SpecRig.Build());
        await spec.LoadAsync();

        await spec.SelectAsync(spec.Nodes[1]);

        spec.Lines.Should().BeEmpty();
        spec.ContentTitle.Should().Be("[2] Packages");
        spec.About.Should().StartWith("What Homebrew and WinGet install");
    }

    [TestMethod]
    public async Task Moving_through_the_files_updates_the_displayed_file()
    {
        var spec = await SpecRig.Checked(SpecRig.Build());
        await spec.LoadAsync();
        spec.SelectedPath.Should().Be("hermitcrab.yaml");

        await spec.MoveAsync(1);
        await spec.MoveAsync(1);
        await spec.Showing;

        spec.SelectedPath.Should().Be(SpecRig.WorkBrew);
        spec.Lines.Should().HaveCount(4);
    }

    [TestMethod]
    public async Task The_machines_group_lists_every_fleet_file_last_without_the_save_steps_changed_mark()
    {
        var spec = await SpecRig.Checked(SpecRig.WithFleet(SpecRig.Build()));

        await spec.LoadAsync();

        spec.Nodes.Select(n => n.Label).Should().Equal("Spec", "Packages", "mise", "chezmoi scripts", "Machines");
        spec.Nodes[^1].Children.Select(n => (n.Label, n.IsMuted, n.Mark, n.Tag)).Should().Equal(
            ("test-mac.yaml", false, "✓", ""),
            ("build-box.yaml", true, "", ""));
    }

    [TestMethod]
    public async Task A_fleet_file_shows_read_only_and_is_marked_as_managed()
    {
        var spec = await SpecRig.Checked(SpecRig.WithFleet(SpecRig.Build()));
        await spec.LoadAsync();

        await spec.SelectAsync(spec.Nodes[^1].Children[0]);

        spec.Lines.Select(l => l.Text).Should().Contain(["host: test-mac", "  ripgrep: ok"], "it's the file the check wrote");
        spec.Lines.Should().NotContain(l => l.IsChanged, "the save step leaves the fleet file out, so its lines aren't marked either");
        spec.Caption.Should().Be("applies here · this machine · HermitCrab writes it");
        spec.SelectedIsHermitCrabs.Should().BeTrue();

        await spec.SelectAsync(spec.Nodes[^1].Children[1]);
        spec.Caption.Should().Be("not for this machine · build-box · HermitCrab writes it");
    }

    [TestMethod]
    public async Task A_fleet_file_is_a_machines_so_a_profile_filter_leaves_the_group_out()
    {
        var spec = await SpecRig.Checked(SpecRig.WithFleet(SpecRig.Build()));
        await spec.LoadAsync();

        await spec.CycleProfileAsync();

        spec.Filter.Should().Be(ProfileFilter.EveryMachine);
        spec.Nodes.Select(n => n.Label).Should().NotContain("Machines");
        await spec.CycleProfileAsync(-1);
        spec.Nodes[^1].Label.Should().Be("Machines");
    }

    [TestMethod]
    public async Task With_no_fleet_folder_there_is_no_machines_group()
    {
        var rig = SpecRig.Build();
        rig.Transport.Expect(c => c.Executable == "git" && c.Arguments.Contains("ls-files"), Results.Ok(""));
        var spec = await SpecRig.Checked(rig);
        await rig.Transport.DeleteFileAsync("/repo/fleet/test-mac.yaml");   // the check wrote it

        await spec.LoadAsync();

        spec.Nodes.Select(n => n.Label).Should().Equal("Spec", "Packages", "mise", "chezmoi scripts");
    }

    [TestMethod]
    public async Task The_preferred_file_opens_before_the_status_selection()
    {
        var rig = SpecRig.Build();
        var spec = await SpecRig.Checked(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));

        spec.Prefer = SpecRig.HomeBrew;
        await spec.LoadAsync();

        spec.SelectedPath.Should().Be(SpecRig.HomeBrew);
    }
}
