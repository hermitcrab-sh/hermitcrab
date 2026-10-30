using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class StatusViewModelTests
{
    /// <summary>Answers every check from a table the test can change between checks.</summary>
    private sealed class ScriptedBackend : IBackend
    {
        public Dictionary<string, (ItemState State, string Summary, string? Detail)> Answers { get; } = [];

        public string Name => "scripted";

        public bool Handles(CatalogItem item) => item.Kind is not (ItemKind.Manual or ItemKind.Wish);

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => Answers.TryGetValue(i.Id, out var a)
                ? new ItemResult(i, a.State, a.Summary) { Detail = a.Detail }
                : new ItemResult(i, ItemState.Ok, "fine"))]);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static readonly DateTimeOffset Noon = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);

    private static readonly CatalogItem Zshrc = Catalog(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc", Note = "Shell setup." }, ".zshrc");
    private static readonly CatalogItem Caps = Catalog(new SpecItem("caps-to-escape", ItemKind.Setting)
    {
        Check = "hidutil property --get UserKeyMapping",
        Apply = ".chezmoiscripts/run_onchange_caps-to-escape.sh",
        Expected = "{ Src: 0x700000039 → Dst: 0x700000029 }",
    });
    private static readonly CatalogItem Ghostty = Catalog(new SpecItem("ghostty", ItemKind.Package) { Backend = PackageBackend.Brew }, "ghostty");
    private static readonly CatalogItem Dock = Catalog(new SpecItem("dock-autohide", ItemKind.Setting) { Check = "defaults read com.apple.dock autohide", Session = SessionRequirement.Local });
    private static readonly CatalogItem Signin = Catalog(new SpecItem("1password-signin", ItemKind.Manual));
    private static readonly CatalogItem Git = Catalog(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, "git");

    private static CatalogItem Catalog(SpecItem item, string? native = null) =>
        new(item, native is null ? null : new NativeEntry(native)) { InSpec = true };

    private sealed record Rig(StatusViewModel Status, ScriptedBackend Backend, FakeTransport Transport, Workspace Workspace, ManualClock Clock);

    private static Rig Build(FleetState? fleet = null, StatusOptions? options = null, SessionKind session = SessionKind.Desktop)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Session = session };
        var backend = new ScriptedBackend();
        backend.Answers[".zshrc"] = (ItemState.Drifted, "Differs from the source; chezmoi apply would change it.", null);
        backend.Answers["caps-to-escape"] = (ItemState.Drifted, "The check exited 1.", "$ hidutil property --get UserKeyMapping\n(null)");
        backend.Answers["ghostty"] = (ItemState.Missing, "Not installed.", null);
        backend.Answers["dock-autohide"] = (ItemState.CheckFailed, "defaults didn't answer in time and was stopped.", null);
        var context = new CheckContext(transport, transport.Target, "/repo", fleet ?? new FleetState("test-mac"));
        var workspace = new Workspace(context, [Zshrc, Caps, Ghostty, Dock, Signin, Git], [], new SourceRevision("main", "4f2a1c"),
            new Checker([backend, new ManualBackend()]));
        var clock = new ManualClock(Noon);
        return new Rig(new StatusViewModel(workspace, ImmediateDispatcher.Instance, clock, options), backend, transport, workspace, clock);
    }

    private static string[] Ids(GroupViewModel group) => [.. group.Items.Select(i => i.Id)];

    private static GroupViewModel Group(StatusViewModel status, DisplayGroup group) => status.Groups.Single(g => g.Group == group);

    [TestMethod]
    public async Task A_check_streams_items_into_the_designs_groups_with_ok_collapsed()
    {
        var rig = Build();

        await rig.Status.CheckAsync();

        rig.Status.Groups.Select(g => g.Group).Should().Equal(DisplayGroups.Order);
        Ids(Group(rig.Status, DisplayGroup.Drifted)).Should().Equal(".zshrc", "caps-to-escape");
        Ids(Group(rig.Status, DisplayGroup.Missing)).Should().Equal("ghostty");
        Ids(Group(rig.Status, DisplayGroup.CantCheck)).Should().Equal("dock-autohide");
        Ids(Group(rig.Status, DisplayGroup.Manual)).Should().Equal("1password-signin");
        Ids(Group(rig.Status, DisplayGroup.Ok)).Should().Equal("git");
        Group(rig.Status, DisplayGroup.Ok).IsExpanded.Should().BeFalse();
        Group(rig.Status, DisplayGroup.Drifted).Header.Should().Be("Drifted (2)");

        rig.Status.Rows.OfType<ItemViewModel>().Select(i => i.Id).Should().NotContain("git", "the Ok group is collapsed");
        rig.Status.Rows.OfType<GroupViewModel>().Select(g => g.Group).Should().Contain(DisplayGroup.Ok, "its header still shows");
        rig.Status.Items.Should().OnlyContain(i => !i.IsBusy);
    }

    [TestMethod]
    public async Task Check_failed_is_shown_as_cant_check_with_its_reason()
    {
        var rig = Build();

        await rig.Status.CheckAsync();

        var dock = rig.Status.Items.Single(i => i.Id == "dock-autohide");
        dock.Group.Should().Be(DisplayGroup.CantCheck);
        dock.Glyph.Should().Be("⊘");
        dock.Summary.Should().Be("defaults didn't answer in time and was stopped.");
        dock.Result!.State.Should().Be(ItemState.CheckFailed, "the engine's own state is kept underneath");
    }

    [TestMethod]
    public void Before_the_first_check_the_screen_shows_the_fleet_files_last_results()
    {
        var fleet = new FleetState("test-mac").WithResults([new ItemResult(Ghostty, ItemState.Missing, "")], Noon.AddMinutes(-5));

        var rig = Build(fleet);

        Ids(Group(rig.Status, DisplayGroup.Missing)).Should().Equal("ghostty");
        rig.Status.Items.Single(i => i.Id == "ghostty").Summary.Should().Be("Last checked 5m ago.");
        rig.Status.Items.Single(i => i.Id == "git").Group.Should().BeNull("it was never checked");
        rig.Status.CheckedAgo.Should().Be("checked 5m ago");
    }

    [TestMethod]
    public async Task Keys_move_the_selection_and_open_and_close_groups()
    {
        var rig = Build();
        await rig.Status.CheckAsync();
        var status = rig.Status;

        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Drifted), "the first row is the first group's header");
        status.MoveSelection(1);
        status.SelectedItem!.Id.Should().Be(".zshrc");
        status.MoveSelection(-10);
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Drifted), "it stops at the top");

        status.MoveSelection(100);
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Ok), "the last row is the collapsed Ok header");
        status.Expand();
        status.MoveSelection(1);
        status.SelectedItem!.Id.Should().Be("git");

        status.Collapse();
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Ok), "collapsing from an item selects its header");
        Group(status, DisplayGroup.Ok).IsExpanded.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_settings_detail_shows_check_apply_expected_and_what_it_got()
    {
        var rig = Build();
        await rig.Status.CheckAsync();

        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "caps-to-escape");

        rig.Status.Detail.Facts.Should().Equal(
            ("state", "drifted"),
            ("kind", "setting · hidutil"),
            ("os", "all"),
            ("check", "hidutil property --get UserKeyMapping"),
            ("apply", ".chezmoiscripts/run_onchange_caps-to-escape.sh"),
            ("expected", "{ Src: 0x700000039 → Dst: 0x700000029 }"),
            ("got", "(null)"));
    }

    [TestMethod]
    public async Task A_drifted_dotfiles_diff_loads_on_demand()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok("-export EDITOR=nano\n+export EDITOR=vim\n"));
        await rig.Status.CheckAsync();
        var zshrc = rig.Status.Items.Single(i => i.Id == ".zshrc");

        await rig.Status.Detail.ShowAsync(zshrc);

        rig.Status.Detail.Diff.Should().Be("-export EDITOR=nano\n+export EDITOR=vim\n");
        rig.Status.Detail.IsLoadingDiff.Should().BeFalse();

        await rig.Status.Detail.ShowAsync(rig.Status.Items.Single(i => i.Id == "ghostty"));
        rig.Status.Detail.Diff.Should().BeNull("a package has no diff, and the last item's diff is cleared");
    }

    [TestMethod]
    public async Task A_cant_check_item_shows_its_last_local_result()
    {
        var desktop = new DateTimeOffset(2026, 9, 30, 9, 14, 0, TimeSpan.Zero);
        var fleet = new FleetState("test-mac").WithResults([new ItemResult(Dock, ItemState.Ok, "")], desktop);
        var rig = Build(fleet, session: SessionKind.Ssh);
        rig.Backend.Answers["dock-autohide"] = (ItemState.CantCheckHere, "Needs a logged-in desktop session.", null);
        await rig.Status.CheckAsync();

        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "dock-autohide");

        rig.Status.Detail.Facts.Should().Contain(("last local result", "✓ ok · Sep 30 09:14"));
        rig.Status.Mode.Should().Be("SSH");
    }

    [TestMethod]
    public async Task Space_ticks_a_manual_step_into_ok_and_back()
    {
        var rig = Build();
        await rig.Status.CheckAsync();
        var signin = rig.Status.Items.Single(i => i.Id == "1password-signin");
        rig.Status.Selected = signin;

        await rig.Status.ToggleTickAsync();

        signin.Group.Should().Be(DisplayGroup.Ok);
        signin.Glyph.Should().Be("☑");
        rig.Workspace.Context.Fleet.Manual["1password-signin"].On.Should().Be(new DateOnly(2026, 10, 29));
        rig.Status.Selected.Should().BeSameAs(signin, "the selection follows the item to its new group");

        await rig.Status.ToggleTickAsync();
        signin.Group.Should().Be(DisplayGroup.Manual);
        signin.Glyph.Should().Be("☐");
    }

    [TestMethod]
    public async Task F_fixes_the_selected_item_streams_chezmoi_into_the_log_and_rechecks_it()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), _ =>
        {
            rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "Matches the source.", null);   // the fix worked
            return Results.Ok("wrote ~/.zshrc\n");
        });
        await rig.Status.CheckAsync();
        var zshrc = rig.Status.Items.Single(i => i.Id == ".zshrc");
        rig.Status.Selected = zshrc;

        await rig.Status.FixSelectedAsync();

        rig.Status.Log.Lines.Should().Equal("── chezmoi apply: .zshrc ──", "wrote ~/.zshrc");
        rig.Status.Message.Should().Be("chezmoi apply finished.");
        zshrc.Group.Should().Be(DisplayGroup.Ok);
        zshrc.IsBusy.Should().BeFalse();
        rig.Transport.Calls.Single(c => c.Arguments.Contains("apply")).Arguments.Should().Contain("/Users/tester/.zshrc");
    }

    [TestMethod]
    public async Task Fix_all_waits_for_a_yes_and_a_no_applies_nothing()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), Results.Ok(""));
        await rig.Status.CheckAsync();
        // Only the dotfile is fixable without scripts; keep the others out of the plan.
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "fine", null);
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();

        await rig.Status.FixAllAsync();

        rig.Status.PendingFix.Should().NotBeNull();
        rig.Status.PendingFix!.Preview.Should().Contain("+export EDITOR=vim");
        rig.Status.PendingFix.Items.Select(i => i.Id).Should().Equal(".zshrc");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"),
            "nothing is applied before the yes");

        rig.Status.CancelFix();
        rig.Status.PendingFix.Should().BeNull();
        await rig.Status.ConfirmFixAsync();
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"),
            "a no means nothing to confirm later");

        await rig.Status.FixAllAsync();
        await rig.Status.ConfirmFixAsync();
        rig.Transport.Calls.Should().Contain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"));
    }

    [TestMethod]
    public async Task An_item_that_cant_be_fixed_says_why()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        await rig.Status.CheckAsync();
        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "caps-to-escape");

        await rig.Status.FixSelectedAsync();

        rig.Status.Message.Should().StartWith("Can't fix: Its `apply` names .chezmoiscripts/run_onchange_caps-to-escape.sh");
        rig.Status.Log.Lines.Should().ContainSingle().Which.Should().StartWith("caps-to-escape: Can't fix:");
    }

    [TestMethod]
    public async Task A_partial_recheck_still_records_every_item_in_the_fleet_file()
    {
        var rig = Build();
        await rig.Status.CheckAsync();
        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "ghostty");

        await rig.Status.RecheckSelectedAsync();

        var saved = rig.Transport.Files["/repo/fleet/test-mac.yaml"];
        foreach (var id in new[] { ".zshrc", "caps-to-escape", "ghostty", "dock-autohide", "1password-signin", "git" })
        {
            saved.Should().Contain($"  {id}: ");
        }
    }

    [TestMethod]
    public async Task The_status_bar_says_where_and_when()
    {
        var rig = Build();

        await rig.Status.CheckAsync();
        rig.Clock.Now = Noon.AddSeconds(12);
        rig.Status.RefreshClock();

        rig.Status.CheckedAgo.Should().Be("checked 12s ago");
        rig.Status.Mode.Should().Be("LOCAL");
        rig.Status.Revision.Should().Be("main@4f2a1c");
        rig.Status.Host.Should().Be("test-mac");
    }
}
