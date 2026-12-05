using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class WhatsNextTests
{
    private static readonly RepoState Pushed = new(true, 0, "git@x:y.git");

    [TestMethod]
    public void A_fresh_draft_lists_everything_still_to_do()
    {
        var rows = WhatsNext.For(3, false, new RepoState(true, 5, null))!;

        rows.Select(r => r.Text).Should().Equal("Add your dotfiles", "Save this repo", "Set up another machine", "Add packages, toolchains or settings");
        rows[0].Detail.Should().Be("3 found on this machine");
        rows[0].Mark.Should().Be("g");
        rows[1].Detail.Should().Be("5 file(s) not committed");
        rows[2].Detail.Should().Be("after you've pushed");
    }

    [TestMethod]
    public void Committed_but_not_pushed_says_so()
    {
        var rows = WhatsNext.For(0, true, new RepoState(true, 0, null))!;

        rows[0].IsDone.Should().BeTrue();
        rows[0].Mark.Should().Be("✓");
        rows[1].Detail.Should().Be("not pushed anywhere");
    }

    [TestMethod]
    public void Once_its_saved_and_has_dotfiles_the_panel_goes_away_even_with_files_left_unadded()
    {
        WhatsNext.For(4, true, Pushed).Should().BeNull("nobody adds every file found");
    }

    [TestMethod]
    public void A_machine_with_no_dotfiles_to_offer_can_finish_too()
    {
        WhatsNext.For(0, false, Pushed).Should().BeNull();
    }

    [TestMethod]
    public void Saved_without_dotfiles_still_points_at_them()
    {
        var rows = WhatsNext.For(2, false, Pushed)!;

        rows[0].IsDone.Should().BeFalse();
        rows[1].IsDone.Should().BeTrue();
        rows[2].Detail.Should().Contain("Clone");
    }

    /// <summary>A repo just cloned to a machine is saved and has dotfiles, so before setup there was nothing to suggest.</summary>
    [TestMethod]
    public void A_machine_never_checked_is_offered_setting_up_even_when_the_repo_is_done()
    {
        var rows = WhatsNext.For(0, true, Pushed, notRightHere: null)!;

        rows.Should().ContainSingle();
        rows[0].Should().Be(new WhatsNextRow("S", "Set up this machine", "nothing applied here yet", false));
    }

    [TestMethod]
    public void Setting_up_comes_first_says_whats_left_and_goes_once_nothing_is()
    {
        WhatsNext.For(3, false, new RepoState(true, 5, null), notRightHere: 4)![0].Detail.Should().Be("4 item(s) not right yet");
        WhatsNext.For(0, true, Pushed, notRightHere: 0).Should().BeNull();
    }

    [TestMethod]
    public void Save_is_s_dotfiles_are_g_and_no_two_rows_share_a_letter()
    {
        var rows = WhatsNext.For(3, false, new RepoState(true, 5, null), notRightHere: 2)!;

        rows.Single(r => r.Text == "Save this repo").Key.Should().Be("s");
        rows.Single(r => r.Text == "Add your dotfiles").Key.Should().Be("g");
        rows.Where(r => r.Key.Length > 0).Select(r => r.Key).Should().OnlyHaveUniqueItems();
    }
}
