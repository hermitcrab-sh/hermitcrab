using Avalonia.Input;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml.Board;

/// <summary>The board view (<c>v</c>, design 1c, screenshot 05) as Consolonia renders the XAML views, against the
/// renderer for the same view model.</summary>
[TestClass]
public sealed class BoardViewTests
{
    private static async Task<Screen> OpenBoard(XamlHost.OpenWindow window, ShellViewModel shell)
    {
        await window.WaitFor(s => s.Width == shell.Columns && s.Find("? keys") is not null || s.Find("checked 0s ago") is not null, "the Status screen");
        await XamlHost.Ui(() => window.Console.Type('v'));
        await window.WaitFor(_ => shell.Board, "v to open the board");
        return await window.WaitFor("h/l column");
    }

    [TestMethod]
    public async Task The_board_has_a_column_per_state_cards_a_drawer_and_the_ok_count_in_the_header()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        var screen = await OpenBoard(window, shell);
        var colors = await Colors();

        screen.Row(0).Should().StartWith(" test-mac  6 items · 1 ok · 17%  █");
        screen.Row(0).TrimEnd().Should().EndWith("Status  Spec  Log  Settings");
        screen.Find("[3] Items").Should().BeNull("the board replaces the list");
        var drifted = At(screen, "─ ~ Drifted 2 ─");
        screen.Fg(drifted.X + 2, drifted.Y).Should().Be(colors[Tokens.DriftedFg], "a column's title is in its state's colour");
        screen.Fg(drifted.X - 1, drifted.Y).Should().Be(colors[Tokens.Accent], "the column holding the selection has focus");
        At(screen, "─ ✗ Missing 1 ─");
        At(screen, "─ ⊘ Can't check here 1 ─");
        At(screen, "─ ☐ Manual 1 ─");
        screen.Find("Ok 1").Should().BeNull("ok items are only counted");

        var card = At(screen, "~ .zshrc");
        screen.Bg(card.X, card.Y).Should().Be(colors[Tokens.Accent900], "the selected card is shaded");
        screen.Fg(card.X - 2, card.Y).Should().Be(colors[Tokens.Accent600], "and has an accent-600 border");
        screen.Row(card.Y - 1)[card.X - 2].Should().Be('╭', "cards keep the renderer's rounded corners");
        screen.Row(card.Y + 1).Should().Contain("dotfile · chezmoi");
        Row(screen, "⊘ dock-autohide").Should().Contain("┆ ⊘ dock-autohide", "a can't-check card is dashed");
        Row(screen, "F fix column").Should().NotBeNull();
        Row(screen, "␣ tick · commits to fleet/").Should().NotBeNull();

        screen.Row(41).TrimEnd().Should().EndWith("h/l column · j/k card · f fix · ^p palette · ? help");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "with the board open");
    }

    /// <summary>h/l move between columns and j/k between cards, the drawer follows, and esc goes back to the
    /// list; the screen matches the renderer after each.</summary>
    [TestMethod]
    public async Task Board_keys_move_between_columns_and_cards_as_the_renderer_shows_them()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await OpenBoard(window, shell);
        var renderer = new ScreenRenderer();
        await MatchesRenderer(window, shell, renderer, "on opening the board");

        (string Name, Action<TestConsole> Press, Func<ShellViewModel, bool> Took)[] steps =
        [
            ("j", c => c.Type('j'), s => s.Status.SelectedItem?.Id == "caps-to-escape"),
            ("j at the bottom", c => c.Type('j'), s => s.Status.SelectedItem?.Id == "caps-to-escape"),
            ("l", c => c.Type('l'), s => s.Status.SelectedItem?.Id == "ghostty"),
            ("Right", c => c.Press(Key.Right), s => s.Status.SelectedItem?.Id == "dock-autohide"),
            ("l to Manual", c => c.Type('l'), s => s.Status.SelectedItem?.Id == "1password-signin"),
            ("l at the end", c => c.Type('l'), s => s.Status.SelectedItem?.Id == "1password-signin"),
            ("h h h", c => { c.Type('h'); c.Type('h'); c.Type('h'); }, s => s.BoardColumn == 0),
            ("k", c => c.Type('k'), s => s.Status.SelectedItem?.Id == ".zshrc"),
        ];

        // caps-to-escape's fix path wraps after a `-` in Avalonia and only at spaces in the renderer (see
        // WideStatusViewTests' wrapping test), so the drawer's fix lines are left out here.
        foreach (var (name, press, took) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            await window.WaitFor(_ => took(shell), $"`{name}` to take effect");
            await MatchesRenderer(window, shell, renderer, $"after `{name}`", masks: DrawerFix);
        }

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        // Escape is held back by LeakedEscapeFilter until the next tick, as in a terminal.
        await window.WaitFor(_ => !shell.Board, "esc back to the list");
        await window.WaitFor("[3] Items · 6");
        await MatchesRenderer(window, shell, renderer, "back on the list", maskDetail: true);
    }

    [TestMethod]
    public async Task The_drawer_shows_expected_and_got_for_a_setting()
    {
        var (shell, rig) = await Build();
        rig.Backend.Answers["caps-to-escape"] = (Engine.Status.ItemState.Drifted, "Caps Lock isn't mapped.", "(\n)");
        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(shell);
        await OpenBoard(window, shell);
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "caps-to-escape", "j to caps-to-escape");
        await XamlHost.Ui(() => rig.Status.Detail.ShowAsync(rig.Status.SelectedItem));

        // Facts arrive a post after the selection; the right half's "expected" can show a frame earlier.
        var screen = await window.WaitFor("check    hidutil property --get UserKeyMapping");
        var colors = await Colors();
        var expected = At(screen, "{ Src: 0x700000039");
        screen.Fg(expected.X, expected.Y).Should().Be(colors[Tokens.OkFg], "what the check expected is green");
        At(screen, "got");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "with a setting in the drawer", masks: DrawerFix);
    }

    [TestMethod]
    public async Task The_narrow_board_matches_the_renderer()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await OpenBoard(window, shell);

        await MatchesRenderer(window, shell, new ScreenRenderer(), "at 80×24");
    }

    [TestMethod]
    public async Task A_column_with_more_cards_than_fit_scrolls_and_says_how_many_more()
    {
        var (shell, rig) = await Build();
        foreach (var id in new[] { "git", "ghostty", "dock-autohide" })
        {
            rig.Backend.Answers[id] = (Engine.Status.ItemState.Drifted, "Not as the spec says.", null);
        }

        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(shell, columns: 156, rows: 24);
        await OpenBoard(window, shell);
        var renderer = new ScreenRenderer();

        var screen = await window.WaitFor("more · j/k scrolls");
        screen.Find("+3 more · j/k scrolls").Should().NotBeNull("the 20-row board fits two cards of the five");
        await MatchesRenderer(window, shell, renderer, "with the Drifted column overflowing");

        for (var i = 0; i < 4; i++)
        {
            await XamlHost.Ui(() => window.Console.Type('j'));
            await MatchesRenderer(window, shell, renderer, $"after {i + 1} j");
        }

        for (var i = 0; i < 4; i++)
        {
            await XamlHost.Ui(() => window.Console.Type('k'));
            await MatchesRenderer(window, shell, renderer, $"after {i + 1} k");
        }
    }

    [TestMethod]
    public async Task Narrowing_the_board_under_60_columns_goes_back_to_the_list()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await OpenBoard(window, shell);

        await window.Resize(50, 20);
        await window.WaitFor(_ => !shell.Board && shell.Layout == LayoutMode.Compact, "the board to close at 50 columns");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "at 50×20 after the board");
    }

    [TestMethod]
    public async Task An_empty_column_selected_says_so_in_the_drawer()
    {
        var (shell, rig) = await Build();
        rig.Backend.Answers["ghostty"] = (Engine.Status.ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(shell);
        await OpenBoard(window, shell);

        await XamlHost.Ui(() => window.Console.Type('l'));
        await window.WaitFor(_ => shell.Status.Selected is GroupViewModel { Group: DisplayGroup.Missing }, "l to the empty Missing column");
        var screen = await window.WaitFor("Nothing in this column.");
        At(screen, "─ ✗ Missing 0 ─");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "on an empty column");
    }
}
