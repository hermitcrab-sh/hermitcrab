using System.Collections.Specialized;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// What the view models promise the controls bound to them (the wide Status screen's ListBoxes, TreeView and text
/// boxes): collections that are updated in place, a selection a control can set both ways without being knocked
/// off it while rows move.
/// </summary>
[TestClass]
public sealed class ControlBindingTests
{
    private static async Task<StatusRig.Rig> Checked()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        return rig;
    }

    private static GroupViewModel Group(StatusViewModel status, DisplayGroup group) => status.Groups.Single(g => g.Group == group);

    private static string Describe(IStatusRow row) => row switch
    {
        GroupViewModel g => $"[{g.Group}]",
        ItemViewModel i => i.Id,
        _ => "?",
    };

    // ── Rows ──────────────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Rows_is_one_collection_updated_in_place_never_reset()
    {
        var rig = await Checked();
        var status = rig.Status;
        var rows = status.Rows;
        var actions = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)rows).CollectionChanged += (_, e) => actions.Add(e.Action);

        status.Select(status.Find("ghostty")!);
        status.Collapse();                                    // Missing folds
        status.Expand();
        status.Filter = ItemFilter.Parse("state:drifted");
        status.Filter = ItemFilter.None;
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "fine", null);
        rig.Backend.Answers["dock-autohide"] = (ItemState.Drifted, "autohide is off.", null);
        await status.CheckAsync();                            // caps-to-escape leaves for the folded Ok; dock-autohide moves up past Missing

        status.Rows.Should().BeSameAs(rows, "a list control keeps its containers and selection only on the same collection");
        actions.Should().Contain(NotifyCollectionChangedAction.Move, "a row that stays in the list moves; it isn't removed and added")
            .And.NotContain(NotifyCollectionChangedAction.Reset);
        rows.Select(Describe).Should().Equal(
            "[Drifted]", ".zshrc", "dock-autohide", "[Missing]", "ghostty", "[Manual]", "1password-signin", "[Ok]");
    }

    [TestMethod]
    public async Task A_control_clearing_its_selection_while_rows_move_is_refused_and_put_back()
    {
        var rig = await Checked();
        var status = rig.Status;
        status.Select(status.Find("ghostty")!);

        // What a list does while the rows under its selection move: clear it, or shift it to whatever row is now
        // at its old place.
        var events = new List<string>();
        ((INotifyCollectionChanged)status.Rows).CollectionChanged += (_, _) =>
        {
            events.Add("rows");
            status.Selected = null;
            status.Selected = status.Rows[0];
        };
        status.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatusViewModel.Selected))
            {
                events.Add("selected");
            }
        };

        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "fine", null);   // a row above ghostty goes
        await status.CheckAsync();

        status.SelectedItem!.Id.Should().Be("ghostty", "the rows moving isn't the user choosing another row, or nothing");
        status.Find("ghostty")!.IsSelected.Should().BeTrue();
        events.Should().Contain("rows");
        events[^1].Should().Be("selected", "once the rows have settled, the control is told the selection again and re-selects it");
    }

    [TestMethod]
    public async Task A_selection_a_control_sets_is_the_users_and_a_check_leaves_it_alone()
    {
        var rig = StatusRig.Build();
        var status = rig.Status;
        await status.CheckAsync([status.Find("1password-signin")!]);
        await status.CheckAsync();
        status.SelectedItem!.Id.Should().Be(".zshrc", "until the user moves, the screen keeps the top row");

        status.Selected = null;                             // a list whose rows don't hold the selection
        status.SelectedItem!.Id.Should().Be(".zshrc", "nothing is never the user's choice");
        status.Selected = status.Find("caps-to-escape");   // the ListBox, after ↓
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);
        await status.CheckAsync();

        status.SelectedItem!.Id.Should().Be("caps-to-escape");
    }

    // ── The States list ───────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task The_states_list_selects_a_groups_header_keeps_a_selection_already_there_and_refuses_an_empty_one()
    {
        var rig = await Checked();
        var status = rig.Status;
        status.SelectedItem!.Id.Should().Be(".zshrc");

        status.SelectedGroup = Group(status, DisplayGroup.Drifted);
        status.SelectedItem!.Id.Should().Be(".zshrc", "it's already in Drifted");

        status.SelectedGroup = Group(status, DisplayGroup.Missing);
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Missing));

        status.Filter = ItemFilter.Parse("ghostty");
        var refused = false;
        status.PropertyChanged += (_, e) => refused |= e.PropertyName == nameof(StatusViewModel.SelectedGroup);
        status.SelectedGroup = Group(status, DisplayGroup.Drifted);
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Missing), "the filter leaves Drifted empty");
        refused.Should().BeTrue("the list is told to go back to the group that is selected");
    }

    // ── The Repo tree ─────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task The_repo_tree_follows_the_selection_and_choosing_a_file_selects_its_item()
    {
        var rig = await Checked();
        var status = rig.Status;
        var repo = status.Repo;
        repo.Nodes.Select(n => n.Name).Should().Equal("hermitcrab.yaml", "Brewfile", "dotfiles/", "fleet/test-mac.yaml");
        var dotfiles = repo.Nodes.Single(n => n.Name == "dotfiles/");
        dotfiles.Children.Select(n => n.Name).Should().Equal(".zshrc");
        repo.Selected.Should().BeSameAs(dotfiles.Children[0], ".zshrc is selected, and it's the file behind it");
        repo.Nodes.Single(n => n.Name == "Brewfile").Worst.Should().Be(DisplayGroup.Missing);

        var brewfile = repo.Nodes.Single(n => n.Name == "Brewfile");
        repo.Selected = brewfile;                             // the TreeView, after ↓↓
        status.SelectedItem!.Id.Should().Be("ghostty", "the Brewfile's fixable package");
        repo.Selected.Should().BeSameAs(brewfile);

        var nodes = repo.Nodes.ToList();
        await status.CheckAsync();
        repo.Nodes.Should().Equal(nodes, "a node stays the same object, so the tree keeps its containers");

        repo.Selected = null;                                 // a control clearing its selection
        repo.Selected.Should().BeSameAs(brewfile);
    }

    /// <summary>The "N more, in step" row was keyed <c>dotfiles/…</c>, which is also the key of a dotfile whose id is
    /// <c>…</c>: one node then stood for both rows (cubic's review of #6).</summary>
    [TestMethod]
    public async Task A_dotfile_named_like_the_summary_row_keeps_a_node_of_its_own()
    {
        var ellipsis = StatusRig.Catalog(new SpecItem("…", ItemKind.Dotfile) { Path = "~/…" }, "…");
        var calm = StatusRig.Catalog(new SpecItem(".vimrc", ItemKind.Dotfile) { Path = "~/.vimrc" }, ".vimrc");
        var rig = StatusRig.Build(items: [ellipsis, calm]);
        rig.Backend.Answers["…"] = (ItemState.Drifted, "Differs from the source.", null);
        await rig.Status.CheckAsync();

        RepoTree.Files(rig.Status).Select(f => f.Key).Should().OnlyHaveUniqueItems();
        var dotfiles = rig.Status.Repo.Nodes.Single(n => n.Name == "dotfiles/");
        dotfiles.Children.Select(n => n.Name).Should().Equal("…", "1 more, in step");
        dotfiles.Children.Should().OnlyHaveUniqueItems("two rows, two nodes");
    }

    /// <summary>The fleet file and "N more, in step" have no items behind them, so choosing one would leave the tree
    /// on a row while the commands act on another item (cubic's review of #6). The tree is put back instead.</summary>
    [TestMethod]
    public async Task A_repo_row_with_no_items_behind_it_cant_be_the_trees_selection()
    {
        var rig = await Checked();
        var repo = rig.Status.Repo;
        var before = repo.Selected;
        var item = rig.Status.SelectedItem;
        var raised = 0;
        repo.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(RepoTreeViewModel.Selected) ? 1 : 0;

        repo.Selected = repo.Nodes.Single(n => n.Name == "fleet/test-mac.yaml");   // the TreeView, after a click

        repo.Selected.Should().BeSameAs(before, "the fleet file selects nothing on the status screen");
        rig.Status.SelectedItem.Should().BeSameAs(item);
        raised.Should().Be(1, "raised again, so the tree control goes back to the file behind the selected item");
    }

    /// <summary>mise's config stands for its tools in the tree, under its home path, with their worst state.</summary>
    [TestMethod]
    public async Task Mises_tools_get_their_config_in_the_repo_tree()
    {
        var node = StatusRig.Catalog(new SpecItem("node", ItemKind.Package) { Backend = PackageBackend.Mise }, "node");
        var go = StatusRig.Catalog(new SpecItem("go", ItemKind.Package) { Backend = PackageBackend.Mise }, "go");
        var rig = StatusRig.Build(items: [StatusRig.Git, node, go]);
        rig.Backend.Answers["go"] = (ItemState.Drifted, "mise's config here asks for \"1.24\"; the repo's asks for \"1.25\".", null);
        await rig.Status.CheckAsync();

        var files = RepoTree.Files(rig.Status);

        files.Select(f => f.Name).Should().Equal("hermitcrab.yaml", "Brewfile", ".config/mise/config.toml", "fleet/test-mac.yaml");
        var mise = files.Single(f => f.Name == ".config/mise/config.toml");
        mise.Items.Select(i => i.Id).Should().Equal("node", "go");
        mise.Worst.Should().Be(DisplayGroup.Drifted);
    }

    /// <summary>A package in a profile's file is under that file in the tree, not under a shared Brewfile the repo may
    /// not have (a draft writes only the profile's).</summary>
    [TestMethod]
    public async Task A_profiles_packages_get_their_own_file_in_the_repo_tree()
    {
        var git = StatusRig.Git with { Native = StatusRig.Git.Native! with { File = "Brewfile.home", Profile = "home" } };
        var rig = StatusRig.Build(profile: "home", repoProfiles: ["home"], items: [git]);
        await rig.Status.CheckAsync();

        var files = RepoTree.Files(rig.Status);

        files.Select(f => f.Name).Should().Equal("hermitcrab.yaml", "Brewfile.home", "fleet/test-mac.yaml");
        files.Single(f => f.Name == "Brewfile.home").Items.Select(i => i.Id).Should().Equal("git");
    }

    /// <summary>A package only hermitcrab.yaml has, that no file lists, is under the spec, not a Brewfile that isn't there.</summary>
    [TestMethod]
    public async Task A_package_no_file_lists_is_under_the_spec_in_the_repo_tree()
    {
        var git = StatusRig.Git with { Native = StatusRig.Git.Native! with { File = "Brewfile.home", Profile = "home" } };
        var jq = StatusRig.Catalog(new SpecItem("jq", ItemKind.Package) { Backend = PackageBackend.Brew }) with { Native = null };
        var rig = StatusRig.Build(profile: "home", repoProfiles: ["home"], items: [git, jq]);
        await rig.Status.CheckAsync();

        var files = RepoTree.Files(rig.Status);

        files.Select(f => f.Name).Should().Equal("hermitcrab.yaml", "Brewfile.home", "fleet/test-mac.yaml");
        files.Single(f => f.Name == "hermitcrab.yaml").Items.Select(i => i.Id).Should().Contain("jq");
    }

    [TestMethod]
    public void The_repo_trees_fleet_file_is_named_as_it_is_written_whatever_the_host_names_case()
    {
        var rig = StatusRig.Build(items: [StatusRig.Git], host: "BUILD-BOX");

        RepoTree.Files(rig.Status).Single(f => f.Key == "fleet").Name.Should().Be("fleet/build-box.yaml");
    }
}
