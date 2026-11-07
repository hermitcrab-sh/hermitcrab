using Avalonia.Input;
using Avalonia.Input.Raw;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml.Board;

/// <summary>
/// The narrow Status screen (60–119 columns, design 2a screenshot 02) and the compact one (under 60) as Consolonia
/// renders the XAML views, against the renderer for the same view model — and the breakpoints between them and the
/// wide screen, crossed by resizing the test console as a terminal resizes.
/// </summary>
[TestClass]
public sealed class NarrowStatusViewTests
{
    [TestMethod]
    public async Task Narrow_drops_the_side_panes_and_puts_the_detail_in_a_bottom_split()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);

        var screen = await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow screen");

        shell.Layout.Should().Be(LayoutMode.Narrow);
        screen.Find("[1] States").Should().BeNull();
        screen.Find("[2] Repo").Should().BeNull();
        screen.Find("[3] Items").Should().BeNull("the list is unframed");
        screen.Row(0).Should().StartWith(" test ~2 ✗1 ", "narrow tabs shorten the host, as the design's `mini` does");
        screen.Row(0).TrimEnd().Should().EndWith("Status");
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +chezmoi\s*$", "narrow lists glyph, id and backend only");

        var split = 24 - 2 - ScreenRenderer.NarrowDetailHeight;
        screen.Row(split).Should().Be(new string('─', 80));
        screen.Row(split + 1).Should().StartWith(" .zshrc ~ drifted  dotfile · chezmoi");
        screen.Row(split + 2).Should().StartWith(" # Shell setup.");
        screen.Row(23).TrimEnd().Should().EndWith("f fix · : cmd · ? keys");
        screen.Row(23).Should().StartWith(" LOCAL   test-mac ").And.NotContain("checked", "narrow drops the OS and how long ago");

        await MatchesRenderer(window, shell, new ScreenRenderer(), "at 80×24");
    }

    [TestMethod]
    public async Task The_split_takes_the_accent_when_focused_and_scrolls_with_j_and_k()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow screen");
        var renderer = new ScreenRenderer();
        var colors = await Colors();
        var split = 24 - 2 - ScreenRenderer.NarrowDetailHeight;

        var screen = await window.Settled();
        screen.Fg(0, split).Should().Be(colors[Tokens.Neutral800]);

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => shell.Focus == Pane.Detail, "Tab to focus the detail");
        screen = await window.Settled();
        screen.Fg(0, split).Should().Be(colors[Tokens.Accent], "the focused split's rule is the accent");
        await MatchesRenderer(window, shell, renderer, "with the detail focused");

        // The split holds the title, the note, the summary, the fix, then the diff: more than its 8 rows.
        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Type('j');
        });
        await window.WaitFor(_ => shell.DetailScroll == 2, "two j");
        screen = await window.WaitFor(s => s.Row(split + 1).Contains("drifted", StringComparison.Ordinal) is false, "the split to scroll");
        await MatchesRenderer(window, shell, renderer, "after two j in the split");

        // Past the end: clamped and written back, as the renderer does, so one k moves at once.
        await XamlHost.Ui(() =>
        {
            for (var i = 0; i < 30; i++)
            {
                window.Console.Type('j');
            }
        });
        await window.WaitFor(s => s.Find("+alias ll=") is not null, "the end of the diff");
        await MatchesRenderer(window, shell, renderer, "scrolled to the end");
        var end = shell.DetailScroll;
        end.Should().BeLessThan(32, "the offset was clamped to what the split holds");
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => shell.DetailScroll == end - 1, "k to scroll up one line");
        await MatchesRenderer(window, shell, renderer, "after k");

        await XamlHost.Ui(() => window.Console.Press(Key.Tab, '\0', RawInputModifiers.Shift));
        await window.WaitFor(_ => shell.Focus == Pane.Items, "Shift+Tab back to the list");
        await MatchesRenderer(window, shell, renderer, "back on the list");
    }

    /// <summary>The list's keys in the narrow layout, compared with the renderer after each.</summary>
    [TestMethod]
    public async Task Keys_move_the_selection_and_the_split_follows_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 100, rows: 30);
        await window.WaitFor(s => s.Width == 100 && s.Find("? keys") is not null, "the narrow screen");
        var renderer = new ScreenRenderer();

        (string Name, Action<TestConsole> Press, Func<ShellViewModel, bool> Took)[] steps =
        [
            ("j", c => c.Type('j'), s => s.Status.SelectedItem?.Id == "caps-to-escape"),
            ("j to a group", c => c.Type('j'), s => s.Status.Selected is GroupViewModel),
            ("j into Missing", c => c.Type('j'), s => s.Status.SelectedItem?.Id == "ghostty"),
            ("h", c => { c.Type('k'); c.Type('h'); }, s => s.Status.SelectedGroup is { IsExpanded: false }),
            ("l", c => c.Type('l'), s => s.Status.SelectedGroup is { IsExpanded: true }),
            ("j j j j", c => { c.Type('j'); c.Type('j'); c.Type('j'); c.Type('j'); }, s => s.Status.Selected is not null),
            ("k k k k k k", c => { for (var i = 0; i < 6; i++) { c.Type('k'); } }, s => s.Status.Selected is not null),
        ];

        // caps-to-escape's fix path wraps after a `/` in Avalonia and only at spaces in the renderer (see
        // WideStatusViewTests' wrapping test), so the split's text is left out here; the other tests check it.
        static IEnumerable<Region> Split(CellBuffer expected) =>
            [new(1, expected.Height - 2 - ScreenRenderer.NarrowDetailHeight + 2, expected.Width - 1, expected.Height - 2)];
        foreach (var (name, press, took) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            await window.WaitFor(_ => took(shell), $"`{name}` to take effect");
            await MatchesRenderer(window, shell, renderer, $"after `{name}`", masks: Split);
        }
    }

    [TestMethod]
    public async Task A_short_terminal_scrolls_the_list_to_keep_the_selection_on_screen()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 14);
        await window.WaitFor(s => s.Width == 80 && s.Height == 14 && s.Find("? keys") is not null, "an 80×14 frame");
        var renderer = new ScreenRenderer();
        await MatchesRenderer(window, shell, renderer, "at 80×14");

        await XamlHost.Ui(() => shell.Status.MoveSelection(100));
        var screen = await window.WaitFor("▸ Ok (1)");
        screen.Find("▾ Drifted (2)").Should().BeNull("the top scrolled away");
        await MatchesRenderer(window, shell, renderer, "with the last row selected");
    }

    [TestMethod]
    public async Task Compact_shows_the_list_alone()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 50, rows: 20);

        var screen = await window.WaitFor(s => s.Width == 50 && s.Find("? keys") is not null, "the compact screen");

        shell.Layout.Should().Be(LayoutMode.Compact);
        screen.Find("─────").Should().BeNull("compact has no detail split");
        screen.Find("Shell setup.").Should().BeNull();
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +chezmoi\s*$");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "at 50×20");
    }

    [TestMethod]
    public async Task While_checking_the_narrow_status_bar_shows_the_spinner_after_the_host()
    {
        var (shell, rig) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow screen");

        await XamlHost.Ui(() => rig.Status.IsChecking = true);
        var screen = await window.WaitFor("checking…");
        screen.Row(23).Should().MatchRegex(@"^ LOCAL   test-mac  . checking…");
        // The spinner turns with the window's clock; the renderer is drawn at its first frame.
        var spinner = screen.Find("checking…")!.Value.X - 2;
        await MatchesRenderer(window, shell, new ScreenRenderer(), "while checking", masks: _ => [new Region(spinner, 23, spinner + 1, 24)]);
    }

    /// <summary>Resizing across 120 and 60 columns switches layout as the renderer does, in one window, and the
    /// screen matches the renderer at each size.</summary>
    [TestMethod]
    public async Task Resizing_across_the_breakpoints_switches_layout()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var renderer = new ScreenRenderer();

        (ushort Columns, ushort Rows, LayoutMode Layout)[] sizes =
        [
            (119, 30, LayoutMode.Narrow),
            (60, 24, LayoutMode.Narrow),
            (59, 24, LayoutMode.Compact),
            (80, 24, LayoutMode.Narrow),
            (120, 30, LayoutMode.Wide),
        ];
        foreach (var (columns, rows, layout) in sizes)
        {
            await window.Resize(columns, rows);
            await window.WaitFor(_ => shell.Layout == layout, $"the {layout} layout at {columns}×{rows}");
            await MatchesRenderer(window, shell, renderer, $"at {columns}×{rows}", maskDetail: layout == LayoutMode.Wide);
        }
    }

    [TestMethod]
    public async Task Focus_on_a_pane_the_narrow_layout_hides_moves_to_the_list()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        await XamlHost.Ui(() => window.Console.Type('1'));
        await window.WaitFor(_ => shell.Focus == Pane.States, "1 to focus States");

        await window.Resize(80, 24);
        await window.WaitFor(_ => shell.Focus == Pane.Items, "focus to move to the list");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "after narrowing with States focused");
    }
}
