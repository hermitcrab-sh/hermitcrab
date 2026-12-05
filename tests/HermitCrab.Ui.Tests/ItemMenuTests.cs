using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// Enter on a package or toolchain opens a menu of what can be done with it in its state; on a dotfile it still goes to
/// the diff. Delete (or Backspace) removes any item from the spec and u (from the menu) uninstalls, each only after a yes, with No the
/// default. The host's hooks are fakes: nothing is removed or uninstalled here.
/// </summary>
[TestClass]
public sealed class ItemMenuTests
{
    private static readonly KeyPress Enter = KeyPress.Named(KeyName.Enter);
    private static readonly KeyPress Escape = KeyPress.Named(KeyName.Escape);
    private static readonly KeyPress Delete = KeyPress.Named(KeyName.Delete);
    private static readonly KeyPress Backspace = KeyPress.Named(KeyName.Backspace);

    private sealed record Rig(ShellViewModel Shell, StatusRig.Rig Status, List<string> Removed, List<UninstallPlan> Uninstalled)
    {
        public async Task Press(params KeyPress[] keys)
        {
            foreach (var key in keys)
            {
                await Shell.HandleKeyAsync(key);
            }
        }

        public ItemViewModel Select(string id)
        {
            var item = Status.Status.Find(id)!;
            Status.Status.Select(item);
            return item;
        }

        public IReadOnlyList<string> MenuKeys => [.. Shell.Menu!.Actions.Select(a => a.Key)];
    }

    // ghostty is missing; git is installed (brew, 2.47.0, with an update) and fine.
    private static async Task<Rig> Build(bool hooks = true)
    {
        var status = StatusRig.Build();
        status.Backend.Versions["git"] = new PackageVersion("2.47.0", "2.48.1", true) { Index = "Homebrew" };
        status.Transport
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(".chezmoiscripts/run_onchange_install-packages.sh.tmpl\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{\"entryState\":{\"/Users/tester/.chezmoiscripts/install-packages.sh\":{}}}"))
            .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh.tmpl", "brew bundle --file=Brewfile --no-upgrade\n");
        await status.Status.CheckAsync();
        List<string> removed = [];
        List<UninstallPlan> uninstalled = [];
        var shell = new ShellViewModel(status.Status, () => { });
        if (hooks)
        {
            shell.RemoveItem = i =>
            {
                removed.Add(i.Id);
                return Task.CompletedTask;
            };
            shell.Uninstall = uninstalled.Add;
        }

        return new Rig(shell, status, removed, uninstalled);
    }

    [TestMethod]
    public async Task Enter_on_a_missing_package_offers_install_dry_run_check_and_remove_but_not_uninstall()
    {
        var rig = await Build();
        var ghostty = rig.Select("ghostty");
        await rig.Status.Status.Detail.ShowAsync(ghostty);

        await rig.Press(Enter);

        rig.Shell.Overlay.Should().Be(Overlay.Menu);
        rig.Shell.Focus.Should().Be(Pane.Items, "Enter on a package no longer jumps to the empty diff pane");
        rig.MenuKeys.Should().Equal(["f", "d", "r", "o", "del"], "it isn't installed, so there's nothing to uninstall");
        rig.Shell.Menu!.Actions[0].Label.Should().Be("Install · Re-run .chezmoiscripts/run_onchange_install-packages.sh.tmpl");
    }

    [TestMethod]
    public async Task A_fix_the_plan_refuses_isnt_offered()
    {
        var status = StatusRig.Build();   // chezmoi lists no scripts, so nothing can install ghostty
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { }) { RemoveItem = _ => Task.CompletedTask };
        var ghostty = status.Status.Find("ghostty")!;
        status.Status.Select(ghostty);
        await status.Status.Detail.ShowAsync(ghostty);
        status.Status.Detail.FixPath.Should().StartWith("Can't fix:");

        await shell.HandleKeyAsync(Enter);

        shell.Menu!.Actions.Select(a => a.Key).Should().Equal("r", "o", "del");
    }

    [TestMethod]
    public async Task Enter_on_an_installed_package_offers_uninstall_and_never_an_update()
    {
        var rig = await Build();
        rig.Select("git");

        await rig.Press(Enter);

        rig.MenuKeys.Should().Equal(["r", "o", "u", "del"], "git is fine: nothing to install or fix, and HermitCrab has no way to update it");
        rig.Shell.Menu!.Actions.Should().NotContain(a => a.Label.Contains("pdate", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task The_menu_offers_only_what_the_host_can_do_and_no_check_while_one_runs()
    {
        var rig = await Build(hooks: false);
        rig.Select("ghostty");
        rig.Status.Status.IsChecking = true;

        await rig.Press(Enter);

        rig.MenuKeys.Should().Equal(["f", "d", "o"]);
    }

    [TestMethod]
    public async Task O_opens_the_packages_page_with_the_platforms_opener_from_the_list_and_the_menu()
    {
        var rig = await Build();
        rig.Status.Transport.Expect(c => c.Executable == "open", Results.Ok());
        rig.Select("git");

        await rig.Press(KeyPress.Of('o'));
        await rig.Press(Enter, KeyPress.Of('o'));

        rig.Status.Transport.Calls.Where(c => c.Executable == "open").Select(c => string.Join(' ', c.Arguments))
            .Should().Equal("https://formulae.brew.sh/formula/git", "https://formulae.brew.sh/formula/git");
        rig.Status.Status.Message.Should().Be("Opened https://formulae.brew.sh/formula/git");
    }

    [TestMethod]
    public async Task O_is_off_for_an_item_with_no_page()
    {
        var rig = await Build();
        rig.Select("caps-to-escape");
        var calls = rig.Status.Transport.Calls.Count;

        await rig.Press(KeyPress.Of('o'));

        rig.Shell.Commands.Single(c => c.Id == "open.page").CanRun().Should().BeFalse();
        rig.Status.Transport.Calls.Count.Should().Be(calls);
        rig.Status.Status.Message.Should().Be("HermitCrab doesn't know a page for that.");
    }

    [TestMethod]
    public async Task Without_the_hosts_hooks_an_installed_package_offers_neither_uninstall_nor_remove()
    {
        var rig = await Build(hooks: false);
        rig.Select("git");

        await rig.Press(Enter);

        rig.MenuKeys.Should().Equal(["r", "o"]);
    }

    [TestMethod]
    public async Task A_package_with_no_known_page_has_no_open_in_its_menu()
    {
        var powertoys = StatusRig.Catalog(new SpecItem("Microsoft.PowerToys", ItemKind.Package) { Backend = PackageBackend.Winget }, "Microsoft.PowerToys");
        var status = StatusRig.Build(items: [powertoys]);
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { });
        status.Status.Select(status.Status.Items.Single());
        await status.Status.Detail.ShowAsync(status.Status.Items.Single());

        await shell.HandleKeyAsync(Enter);

        shell.Menu!.Actions.Select(a => a.Key).Should().Equal("r");
    }

    [TestMethod]
    public async Task Under_60_columns_enter_on_a_package_still_opens_its_menu_and_a_dotfile_its_detail()
    {
        var rig = await Build();
        rig.Shell.Resize(50, 20);
        rig.Select("git");

        await rig.Press(Enter);
        rig.Shell.Overlay.Should().Be(Overlay.Menu, "uninstall and remove are reachable in the compact layout too");
        rig.MenuKeys.Should().Contain(["u", "del"]);

        await rig.Press(Escape);
        rig.Select(".zshrc");
        await rig.Press(Enter);
        rig.Shell.Overlay.Should().Be(Overlay.Detail);
    }

    [TestMethod]
    public async Task Over_ssh_o_shows_the_page_instead_of_opening_a_browser_on_the_far_machine()
    {
        var status = StatusRig.Build(session: HermitCrab.Engine.Transport.SessionKind.Ssh);
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { });
        status.Status.Select(status.Status.Find("git")!);

        await shell.HandleKeyAsync(KeyPress.Of('o'));

        status.Transport.Calls.Select(c => c.Executable).Should().NotContain(["open", "xdg-open", "cmd"]);
        status.Status.Message.Should().Be("Over SSH there's no browser here to open it; its page is https://formulae.brew.sh/formula/git");
    }

    [TestMethod]
    public async Task A_questions_scroll_keys_go_to_its_scroll_viewer_and_its_answers_to_the_shell()
    {
        var rig = await Build();
        rig.Select("git");
        await rig.Press(Delete);

        rig.Shell.OwnerOf(KeyPress.Of('j')).Should().Be(KeyOwner.Control);
        rig.Shell.OwnerOf(KeyPress.Named(KeyName.PageDown)).Should().Be(KeyOwner.Control);
        rig.Shell.OwnerOf(KeyPress.Of('y')).Should().Be(KeyOwner.Shell);
        rig.Shell.OwnerOf(Enter).Should().Be(KeyOwner.Shell);
    }

    [TestMethod]
    public async Task Enter_on_a_dotfile_still_goes_to_the_diff()
    {
        var rig = await Build();
        rig.Select(".zshrc");

        await rig.Press(Enter);

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Focus.Should().Be(Pane.Diff);
    }

    [TestMethod]
    public async Task Escape_closes_the_menu_and_runs_nothing()
    {
        var rig = await Build();
        rig.Select("ghostty");
        var calls = rig.Status.Transport.Calls.Count;

        await rig.Press(Enter, KeyPress.Of('j'), Escape);

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Menu.Should().BeNull();
        rig.Status.Transport.Calls.Count.Should().Be(calls, "esc runs nothing, and j only moved the menu's selection");
        rig.Removed.Should().BeEmpty();
    }

    [TestMethod]
    public async Task F_from_the_menu_installs_through_chezmoi_apply()
    {
        var rig = await Build();
        rig.Status.Transport
            .Expect(c => c.Arguments.Contains("delete"), Results.Ok())
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        rig.Select("ghostty");

        await rig.Press(Enter, KeyPress.Of('f'));

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Status.Transport.Calls.Should().Contain(c => c.Arguments.SequenceEqual(new[]
        {
            "--source", "/repo", "--no-tty", "apply", "--force", "/Users/tester/.chezmoiscripts/install-packages.sh",
        }));
    }

    [TestMethod]
    public async Task Enter_on_a_menu_row_runs_it_and_j_k_choose_the_row()
    {
        var rig = await Build();
        rig.Select("ghostty");

        await rig.Press(Enter, KeyPress.Of('j'), KeyPress.Of('j'), KeyPress.Of('k'));
        rig.Shell.Menu!.Selected!.Key.Should().Be("d");
        await rig.Press(Enter);

        rig.Status.Status.Message.Should().StartWith("Dry run:", "d is the dry run, which writes to the Log and changes nothing");
        rig.Status.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("--force") && !c.Arguments.Contains("--dry-run"));
    }

    [TestMethod]
    public async Task R_from_the_menu_checks_the_item_again()
    {
        var rig = await Build();
        var ghostty = rig.Select("ghostty");
        rig.Status.Backend.Answers["ghostty"] = (ItemState.Ok, "Installed.", null);

        await rig.Press(Enter, KeyPress.Of('r'));

        ghostty.Group.Should().Be(DisplayGroup.Ok);
    }

    [TestMethod]
    public async Task Remove_from_the_menu_asks_first_says_it_stays_installed_and_no_is_the_default()
    {
        var rig = await Build();
        rig.Select("ghostty");

        await rig.Press(Enter, Delete);

        rig.Shell.Overlay.Should().Be(Overlay.Question);
        rig.Shell.Question!.Title.Should().Be("Remove ghostty from your spec?");
        rig.Shell.Question.Lines[0].Should().Be("It stays installed on this Mac; HermitCrab just stops managing it.");
        rig.Removed.Should().BeEmpty("nothing happens before the answer");

        await rig.Press(Enter);
        rig.Removed.Should().BeEmpty("↵ answers no");
        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Status.Status.Message.Should().Be("Nothing changed.");

        await rig.Press(Enter, Delete, KeyPress.Of('y'));
        rig.Removed.Should().Equal("ghostty");
    }

    [TestMethod]
    [DataRow(".zshrc", "~/.zshrc stays on this Mac as it is; chezmoi just stops managing it (chezmoi forget).")]
    [DataRow("caps-to-escape", "The setting stays as it is on this Mac; HermitCrab just stops checking it.")]
    [DataRow("1password-signin", "Nothing on this Mac changes; HermitCrab just stops listing it.")]
    [DataRow("git", "It stays installed on this Mac; HermitCrab just stops managing it.")]
    public async Task Delete_or_backspace_on_the_list_removes_any_kind_of_item_after_a_yes(string id, string stays)
    {
        var rig = await Build();
        rig.Select(id);

        await rig.Press(Delete);
        rig.Shell.Question!.Lines[0].Should().Be(stays);
        await rig.Press(KeyPress.Of('n'));
        rig.Removed.Should().BeEmpty();

        await rig.Press(Backspace, KeyPress.Of('y'));
        rig.Removed.Should().Equal(id);
    }

    [TestMethod]
    public async Task Uninstall_shows_the_exact_command_first_and_only_a_yes_hands_it_over()
    {
        var rig = await Build();
        rig.Select("git");

        await rig.Press(Enter, KeyPress.Of('u'));

        rig.Shell.Overlay.Should().Be(Overlay.Question);
        rig.Shell.Question!.Title.Should().Be("Uninstall git?");
        rig.Shell.Question.Commands.Should().Equal("brew uninstall git");
        rig.Uninstalled.Should().BeEmpty("nothing runs before the answer");

        await rig.Press(Enter);
        rig.Uninstalled.Should().BeEmpty("↵ answers no");
        await rig.Press(Enter, KeyPress.Of('u'), Escape);
        rig.Uninstalled.Should().BeEmpty("esc answers no");

        await rig.Press(Enter, KeyPress.Of('u'), KeyPress.Of('y'));
        rig.Uninstalled.Should().ContainSingle().Which.ItemId.Should().Be("git");
        rig.Removed.Should().BeEmpty("uninstalling never takes it out of the spec by itself");
    }

    [TestMethod]
    public async Task After_an_uninstall_removing_from_the_spec_is_offered_as_its_own_question()
    {
        var rig = await Build();
        var git = rig.Select("git");

        rig.Shell.AskRemove(git, afterUninstall: true);

        rig.Shell.Question!.Title.Should().Be("Also remove git from the spec?");
        rig.Shell.Question.Lines[0].Should().Be("You uninstalled git, but it's still in your spec, so the next apply would install it again.");
        await rig.Press(Enter);
        rig.Removed.Should().BeEmpty("no is the default here too");
    }
}
