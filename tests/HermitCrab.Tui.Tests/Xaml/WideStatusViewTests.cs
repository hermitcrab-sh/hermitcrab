using System.Text;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The wide Status screen as Consolonia renders the XAML views, read back cell by cell from a
/// <see cref="TestConsole"/> over the same six-item machine the renderer's tests draw. The renderer is the
/// reference: the XAML screen must match it character for character and colour for colour, apart from the
/// corners Consolonia's Border draws square (docs/consolonia-findings.md, finding 4).
/// </summary>
[TestClass]
public sealed class WideStatusViewTests
{
    private const string Diff =
        "--- a/.zshrc\n+++ b/.zshrc\n@@ -1,2 +1,2 @@\n eval \"$(starship init zsh)\"\n-alias ll=\"ls -la\"\n+alias ll=\"eza -la --git\"\n";

    /// <param name="chezmoiState">Answer chezmoi's <c>managed</c> and <c>dump</c>, so a fix path reads as a real one
    /// rather than the fake transport's long "no rule for …" error.</param>
    private static async Task<(ShellViewModel Shell, StatusRig.Rig Rig)> Build(string diff = Diff, bool chezmoiState = true)
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(diff));
        if (chezmoiState)
        {
            rig.Transport.Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
                .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        }

        await rig.Status.CheckAsync();
        await rig.Status.Detail.ShowAsync(rig.Status.SelectedItem);
        return (new ShellViewModel(rig.Status, () => { }), rig);
    }

    [TestMethod]
    public async Task The_wide_screen_has_the_designs_panes_groups_and_status_bar()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("checked 0s ago");

        screen.Row(0).Should().StartWith(" test-mac local ~2 ✗1 ");
        screen.Row(0).TrimEnd().Should().EndWith("Status  Spec  Log  Settings");
        At(screen, "┌─ [1] States ─").X.Should().Be(0);
        At(screen, "┌─ [2] Repo ─").X.Should().Be(0);
        At(screen, "┌─ [3] Items · 6 ─").X.Should().Be(ScreenRenderer.LeftWidth + 1);
        At(screen, "┌─ [4] .zshrc ─").X.Should().Be(156 - ScreenRenderer.RightWidth);
        At(screen, "┌─ [5] chezmoi diff ─").X.Should().Be(156 - ScreenRenderer.RightWidth);
        Row(screen, "[3] Items").Should().Contain(" list board v ─┐");

        var headers = new[] { "▾ Drifted (2)", "▾ Missing (1)", "▾ Can't check here (1)", "▾ Manual (1)", "▸ Ok (1)" }.Select(h => At(screen, h).Y).ToList();
        headers.Should().BeInAscendingOrder();
        screen.Find("✓ git").Should().BeNull("Ok is collapsed, so its item isn't listed");
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +dotfile +chezmoi");

        var bar = screen.Row(41);
        bar.Should().StartWith(" LOCAL   test-mac · ");
        bar.Should().Contain("main@4f2a1c · checked 0s ago");
        bar.TrimEnd().Should().EndWith("f fix  F fix all  ␣ tick  v board  L log  : cmd  ^p palette");
    }

    [TestMethod]
    public async Task The_selected_row_is_accent_and_state_is_glyph_plus_color()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        var screen = await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        var (x, y) = At(screen, "~ .zshrc");
        screen.Fg(x, y).Should().Be(colors[Tokens.DriftedFg], "the glyph is in its state's colour");
        screen.Fg(x + 2, y).Should().Be(colors[Tokens.Accent100], "the selected id is accent-100");
        screen.Bg(x + 2, y).Should().Be(colors[Tokens.Accent900], "the selected row is shaded");
        screen.Bg(x - 1, y).Should().Be(colors[Tokens.Accent900], "the band runs the pane's full width");
        var (dx, dy) = At(screen, "~ caps-to-escape");
        screen.Fg(dx + 2, dy).Should().Be(colors[Tokens.Neutral200]);
        screen.Bg(dx + 2, dy).Should().Be(colors[Tokens.Bg]);

        var items = At(screen, "┌─ [3] Items");
        screen.Fg(items.X, items.Y).Should().Be(colors[Tokens.Accent], "Items has focus");
        screen.Fg(items.X + 3, items.Y).Should().Be(colors[Tokens.Accent300], "and its title is accent-300");
        var states = At(screen, "┌─ [1] States");
        screen.Fg(states.X, states.Y).Should().Be(colors[Tokens.Neutral800]);

        var add = At(screen, "+alias ll=");
        screen.Fg(add.X, add.Y).Should().Be(colors[Tokens.DiffAddFg]);
        screen.Bg(add.X, add.Y).Should().Be(colors[Tokens.DiffAddBg]);
    }

    [TestMethod]
    public async Task The_screen_matches_the_renderer_cell_for_cell()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await MatchesRenderer(window, shell, new ScreenRenderer(), "the opening screen");
    }

    [TestMethod]
    public async Task At_the_120_column_breakpoint_the_detail_narrows_as_the_renderer_does()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 120, rows: 40);
        var screen = await window.WaitFor(s => s.Width == 120 && s.Find("checked 0s ago") is not null, "a 120-column frame");
        shell.Columns.Should().Be(120);

        At(screen, "┌─ [4] .zshrc ─").X.Should().Be(120 - ScreenRenderer.RightWidthFor(120));
        await MatchesRenderer(window, shell, new ScreenRenderer(), "at 120×40", maskDetail: true);
    }

    /// <summary>The Status screen's keys go to <see cref="ShellViewModel"/> through Consolonia's input path, and
    /// after each one the XAML screen is what the renderer draws for the same state.</summary>
    [TestMethod]
    public async Task Keys_move_focus_selection_and_scrolling_as_the_renderer_shows_them()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var renderer = new ScreenRenderer();

        (string Name, Action<TestConsole> Press, Func<ShellViewModel, bool> Took)[] steps =
        [
            ("j", c => c.Type('j'), s => s.Status.SelectedItem?.Id == "caps-to-escape"),
            ("Down", c => c.Press(Key.Down), s => s.Status.Selected is HermitCrab.Ui.Status.GroupViewModel),
            ("k", c => c.Type('k'), s => s.Status.SelectedItem?.Id == "caps-to-escape"),
            ("Tab", c => c.Press(Key.Tab), s => s.Focus == Pane.Detail),
            ("Tab", c => c.Press(Key.Tab), s => s.Focus == Pane.Diff),
            ("j in the diff", c => c.Type('j'), s => s.DiffScroll == 0),
            ("Shift+Tab", c => c.Press(Key.Tab, '\0', RawInputModifiers.Shift), s => s.Focus == Pane.Detail),
            ("1", c => c.Type('1'), s => s.Focus == Pane.States),
            ("j in States", c => c.Type('j'), s => s.Status.SelectedGroup?.Group == HermitCrab.Ui.Status.DisplayGroup.Missing),
            ("2", c => c.Type('2'), s => s.Focus == Pane.Repo),
            ("3", c => c.Type('3'), s => s.Focus == Pane.Items),
            ("h", c => c.Type('h'), s => s.Status.SelectedGroup is { IsExpanded: false }),
            ("l", c => c.Type('l'), s => s.Status.SelectedGroup is { IsExpanded: true }),
            ("G-less end: k k k", c => { c.Type('k'); c.Type('k'); c.Type('k'); }, s => s.Status.Selected is not null),
            ("Enter on an item", c => { c.Type('j'); c.Press(Key.Enter, '\r'); }, s => s.Focus == Pane.Diff),
            ("Escape", c => c.Press(Key.Escape, '\u001b'), s => s.Focus == Pane.Items),
        ];

        foreach (var (name, press, took) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            // Escape is held back by LeakedEscapeFilter until the next tick, as in a terminal.
            await window.WaitFor(_ => took(shell), $"`{name}` to take effect");
            shell.Should().Match<ShellViewModel>(s => took(s), $"`{name}` reached the view model");
            await MatchesRenderer(window, shell, renderer, $"after `{name}`", maskDetail: true);
        }
    }

    [TestMethod]
    public async Task A_long_diff_scrolls_with_j_and_k_and_says_where_it_is()
    {
        // Line 20 is wider than the pane: cut there without an ellipsis, as the renderer cuts a context line.
        var long_ = "--- a/.zshrc\n+++ b/.zshrc\n@@ -1,40 +1,40 @@\n"
            + string.Concat(Enumerable.Range(1, 40).Select(i => i == 20 ? $" line {i} {new string('x', 60)}\n" : $" line {i}\n"));
        var (shell, _) = await Build(long_);
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor(" line 1");
        var renderer = new ScreenRenderer();

        await XamlHost.Ui(() =>
        {
            window.Console.Type('5');
            for (var i = 0; i < 5; i++)
            {
                window.Console.Type('j');
            }
        });
        var screen = await window.WaitFor("6–");
        screen.Find("+++ b/.zshrc").Should().BeNull("five lines scrolled off the top: the three header lines, then lines 1 and 2");
        screen.Find(" line 2 ").Should().BeNull();
        screen.Find(" line 3 ").Should().NotBeNull();
        await MatchesRenderer(window, shell, renderer, "after five j");

        // Past the end: clamped, and written back, so one k moves at once.
        await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        await window.WaitFor(" line 40");
        var end = shell.DiffScroll;
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => shell.DiffScroll == end - 1, "k to scroll up one line");
        await MatchesRenderer(window, shell, renderer, "after scrolling past the end and back");
    }

    [TestMethod]
    public async Task Screens_not_built_in_xaml_yet_fall_back_to_the_renderer()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type('?'));
        var screen = await window.WaitFor(_ => shell.Overlay == Overlay.Help, "the help overlay");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "with help open", corners: false);
        screen.Should().NotBeNull();
    }

    /// <summary>A known difference: Avalonia's text layout breaks a long word after a hyphen (Unicode line
    /// breaking), where the renderer's own wrap breaks only at spaces. Pinned so a change either way is seen.</summary>
    [TestMethod]
    public async Task Wrapping_breaks_after_a_hyphen_where_the_renderer_breaks_only_at_spaces()
    {
        var (shell, rig) = await Build(chezmoiState: false);
        rig.Status.MoveSelection(1);   // caps-to-escape: its fix path is the fake transport's long error
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("rule for `chezmoi --source /repo --no-");
        screen.Find("tty managed --include=scripts --path-").Should().NotBeNull();
        new ScreenRenderer().Render(shell, 156, 42).Find("rule for `chezmoi --source /repo  ").Should().NotBeNull(
            "the renderer moves the whole of --no-tty to the next line");
    }

    // ── Comparing with the renderer ──────────────────────────────────────────────────────────────────────

    /// <summary>The XAML screen, once settled, equals what <paramref name="renderer"/> draws for the shell now:
    /// every character (rounded corners read as square when <paramref name="corners"/>), every foreground of a
    /// visible character, and every background. <paramref name="maskDetail"/> leaves out the text inside the
    /// <c>[4]</c> pane, whose wrapping differs (see the wrapping test), keeping its frame, title and caption.</summary>
    private static async Task MatchesRenderer(XamlHost.OpenWindow window, ShellViewModel shell, ScreenRenderer renderer, string when, bool corners = true, bool maskDetail = false)
    {
        var colors = await Colors();
        var problems = new List<string>();
        Screen? screen = null;
        CellBuffer? expected = null;
        // A frame can be mid-update (a binding not yet applied); give it a few frames to settle.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            screen = await window.Settled();
            expected = await XamlHost.Ui(() => renderer.Render(shell, shell.Columns, shell.Rows, 0));
            problems = Compare(screen, expected, colors, corners, maskDetail ? DetailBody(expected) : null);
            if (problems.Count == 0)
            {
                return;
            }
        }

        var report = new StringBuilder($"The XAML screen differs from the renderer {when}:\n");
        foreach (var p in problems.Take(15))
        {
            report.AppendLine(p);
        }

        report.AppendLine("XAML:").AppendLine(screen!.Dump()).AppendLine("Renderer:").AppendLine(expected!.Dump());
        throw new AssertFailedException(report.ToString());
    }

    /// <summary>The inside of the renderer's <c>[4]</c> pane: (left, top, right, bottom), exclusive at the end.</summary>
    private static (int X0, int Y0, int X1, int Y1) DetailBody(CellBuffer expected)
    {
        var (x, y) = expected.Find("╭─ [4]") ?? throw new AssertFailedException("The renderer drew no [4] pane.");
        var bottom = y + 1;
        while (expected[x, bottom].Ch != '╰')
        {
            bottom++;
        }

        return (x + 1, y + 1, x + ScreenRenderer.RightWidthFor(expected.Width) - 1, bottom);
    }

    private static string Mask(string row, int y, (int X0, int Y0, int X1, int Y1)? mask) =>
        mask is { } m && y >= m.Y0 && y < m.Y1 && row.Length >= m.X1 ? row[..m.X0] + new string(' ', m.X1 - m.X0) + row[m.X1..] : row;

    private static List<string> Compare(Screen screen, CellBuffer expected, IReadOnlyDictionary<string, Color> colors, bool corners,
        (int X0, int Y0, int X1, int Y1)? mask = null)
    {
        var problems = new List<string>();
        for (var y = 0; y < expected.Height; y++)
        {
            var want = Mask(expected.RowText(y), y, mask);
            if (corners)
            {
                want = want.Replace('╭', '┌').Replace('╮', '┐').Replace('╰', '└').Replace('╯', '┘');
            }

            var got = Mask(screen.Row(y), y, mask);
            if (got != want)
            {
                problems.Add($"row {y} text:\n  want |{want.TrimEnd()}|\n  got  |{got.TrimEnd()}|");
                continue;
            }

            for (var x = 0; x < expected.Width; x++)
            {
                if (mask is { } m && y >= m.Y0 && y < m.Y1 && x >= m.X0 && x < m.X1)
                {
                    continue;
                }

                var cell = expected[x, y];
                if (cell.Ch != ' ' && screen.Fg(x, y) != colors[cell.Fg])
                {
                    problems.Add($"row {y} col {x} `{cell.Ch}` fg: want {cell.Fg}, got {Name(screen.Fg(x, y), colors)}");
                }

                if (screen.Bg(x, y) != colors[cell.Bg ?? Tokens.Bg])
                {
                    problems.Add($"row {y} col {x} `{cell.Ch}` bg: want {cell.Bg ?? Tokens.Bg}, got {Name(screen.Bg(x, y), colors)}");
                }
            }
        }

        return problems;
    }

    private static string Name(Color color, IReadOnlyDictionary<string, Color> colors) =>
        colors.FirstOrDefault(c => c.Value == color).Key ?? color.ToString();

    private static Task<Dictionary<string, Color>> Colors() => XamlHost.Ui(() =>
        Tokens.All.ToDictionary(t => t, t => ((ISolidColorBrush)Theme.Brush(t)).Color));

    private static string Row(Screen screen, string containing) => screen.Rows.Single(r => r.Contains(containing, StringComparison.Ordinal));

    private static (int X, int Y) At(Screen screen, string text) =>
        screen.Find(text) ?? throw new AssertFailedException($"`{text}` isn't on screen:\n{screen.Dump()}");
}
