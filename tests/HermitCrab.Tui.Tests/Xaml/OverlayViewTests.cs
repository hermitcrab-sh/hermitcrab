using System.Text;
using Avalonia.Input;
using Avalonia.Input.Raw;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Views.Overlays;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The overlays (<c>Views/Overlays</c>) over the wide Status screen, opened, used and closed with keys pressed
/// through Consolonia's input path; after each key the XAML screen must be what the renderer draws for the same
/// state, character for character and colour for colour (corners square, docs/consolonia-findings.md, finding 4).
/// </summary>
[TestClass]
public sealed class OverlayViewTests
{
    private static void Ctrl(TestConsole console, char c) => console.Press(Key.A + (c - 'a'), '\0', RawInputModifiers.Control);

    private static void Type(TestConsole console, string text)
    {
        foreach (var c in text)
        {
            if (c == ' ')
            {
                console.Press(Key.Space, ' ');
            }
            else
            {
                console.Type(c);
            }
        }
    }

    /// <summary>The command row while the <c>:</c> or <c>/</c> line is open: a TextBox there, with the terminal's caret,
    /// where the renderer draws its own block cursor and the ghost after it. Checked by the tests that open a line.</summary>
    private static IEnumerable<WideStatusViewTests.Region> OpenLine(ShellViewModel shell) =>
        shell.Overlay is Overlay.CommandLine or Overlay.Filter ? [new(0, shell.Rows - 2, shell.Columns, shell.Rows - 1)] : [];

    /// <summary>Press each step's keys, wait for the view model to take them, and compare with the renderer.</summary>
    private static async Task Steps(XamlHost.OpenWindow window, ShellViewModel shell,
        params (string Name, Action<TestConsole> Press, Func<ShellViewModel, bool> Took)[] steps)
    {
        var renderer = new ScreenRenderer();
        foreach (var (name, press, took) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            await window.WaitFor(_ => took(shell), $"`{name}` to take effect");
            await MatchesRenderer(window, shell, renderer, $"after `{name}`", masks: _ => OpenLine(shell));
        }
    }

    [TestMethod]
    public async Task The_palette_opens_filters_moves_and_closes_as_the_renderer_draws_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell,
            ("^p", c => Ctrl(c, 'p'), s => s.Overlay == Overlay.Palette),
            ("fix", c => Type(c, "fix"), s => s.Palette?.Query == "fix"),
            ("Down", c => c.Press(Key.Down), s => s.Palette?.SelectedIndex == 1),
            ("Backspace", c => c.Press(Key.Back, '\b'), s => s.Palette?.Query == "fi"),
            ("no match", c => Type(c, "zzzz"), s => s.Palette?.Results.Count == 0),
            ("Escape", c => c.Press(Key.Escape, '\u001b'), s => s.Overlay == Overlay.None));
    }

    [TestMethod]
    public async Task The_palette_shows_its_query_count_rows_and_footer_in_the_designs_colours()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await XamlHost.Ui(() => { Ctrl(window.Console, 'p'); Type(window.Console, "fix"); });
        var screen = await window.WaitFor("› fix");
        screen.Rows.Single(r => r.Contains("› fix", StringComparison.Ordinal)).Should().MatchRegex(@"│ › fix +\d+ of \d+ │");
        screen.Find("Fixes run via chezmoi apply · ↵ run · ⇥ dry-run").Should().NotBeNull();

        var (x, y) = At(screen, "Fix selected · .zshrc");
        screen.Bg(x, y).Should().Be(colors[Tokens.Accent900], "the first match is selected");
        screen.Fg(x, y).Should().Be(colors[Tokens.Accent300], "F matches the query");
        screen.Fg(x + 4, y).Should().Be(colors[Tokens.Accent100], "s, unmatched, is the selected row's text");
        var frame = At(screen, "› fix");
        screen.Fg(frame.X - 2, frame.Y).Should().Be(colors[Tokens.Accent], "the palette's border is the accent");
        screen.Bg(frame.X + 5, frame.Y).Should().Be(colors[Tokens.Accent300], "the block cursor");
    }

    /// <summary>Enter runs the selected command: Keys and commands opens the help, also drawn in XAML.</summary>
    [TestMethod]
    public async Task Enter_in_the_palette_runs_the_command()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell,
            ("^p keys", c => { Ctrl(c, 'p'); Type(c, "keys and"); }, s => s.Palette?.Results.Count == 1),
            ("Enter", c => c.Press(Key.Enter, '\r'), s => s.Overlay == Overlay.Help),
            ("any key", c => c.Type('x'), s => s.Overlay == Overlay.None));
    }

    [TestMethod]
    public async Task The_command_line_completes_as_it_is_typed()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell,
            (":", c => c.Type(':'), s => s.Overlay == Overlay.CommandLine),
            ("f", c => c.Type('f'), s => s.CommandLine.Completions.Count == 1),
            ("Backspace to empty", c => c.Press(Key.Back, '\b'), s => s.CommandLine.Text == "" && s.CommandLine.Completions.Count == CommandLineViewModel.Verbs.Count),
            ("fix g", c => Type(c, "fix g"), s => s.CommandLine.Text == "fix g"),
            ("Down", c => c.Press(Key.Down), s => s.CommandLine.SelectedIndex == 1),
            ("Up", c => c.Press(Key.Up), s => s.CommandLine.SelectedIndex == 0),
            ("Tab", c => c.Press(Key.Tab), s => s.CommandLine.Text == "fix ghostty "),
            ("Backspace", c => c.Press(Key.Back, '\b'), s => s.CommandLine.Text == "fix ghostty"),
            ("Escape", c => c.Press(Key.Escape, '\u001b'), s => s.Overlay == Overlay.None));
    }

    [TestMethod]
    public async Task The_command_line_has_the_cursor_ghost_and_a_popup_above_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await XamlHost.Ui(() => Type(window.Console, ":fix g"));
        // The line is a TextBox: the terminal's own caret sits after the text, on the ghost's first letter, as the
        // design draws it (`:fix ghostty`); the renderer drew its own block cursor between the two.
        var screen = await window.WaitFor(s => s.Row(40).StartsWith(":fix ghostty", StringComparison.Ordinal), "`:fix g` and its ghost");
        screen.Fg(5, 40).Should().Be(colors[Tokens.Neutral200], "what's typed");
        screen.Fg(6, 40).Should().Be(colors[Tokens.Neutral700], "the ghost completion");
        Row(screen, "package · brew · ✗").Should().MatchRegex(@"│ ghostty +package · brew · ✗ │");
        var (x, y) = At(screen, "⇥ complete · ↑↓ choose · ^p for all commands");
        screen.Fg(x - 2, y).Should().Be(colors[Tokens.Neutral700], "a popup's border is neutral-700");
        // The popup's row, not the Items pane's `✗ ghostty` above it.
        var gy = At(screen, "package · brew · ✗").Y;
        var gx = screen.Row(gy).IndexOf("ghostty", StringComparison.Ordinal);
        screen.Fg(gx, gy).Should().Be(colors[Tokens.Accent300], "g matches the word typed");
        screen.Bg(gx, gy).Should().Be(colors[Tokens.Accent900], "the selected row");
    }

    [TestMethod]
    public async Task Enter_on_the_command_line_runs_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell,
            (":help", c => Type(c, ":help"), s => s.CommandLine.Text == "help"),
            ("Enter", c => c.Press(Key.Enter, '\r'), s => s.Overlay == Overlay.Help));
    }

    [TestMethod]
    public async Task Help_opens_with_question_mark_and_any_key_closes_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell,
            ("?", c => c.Type('?'), s => s.Overlay == Overlay.Help),
            ("j", c => c.Type('j'), s => s.Overlay == Overlay.None));
        shell.Status.SelectedItem?.Id.Should().Be(".zshrc", "the key that closes the help does nothing else");
    }

    [TestMethod]
    public async Task The_filter_line_shows_its_hint_then_what_is_typed()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell,
            ("/", c => c.Type('/'), s => s.Overlay == Overlay.Filter),
            ("-state:ok kind:package", c => Type(c, "-state:ok kind:package"), s => s.FilterText == "-state:ok kind:package"),
            ("Enter", c => c.Press(Key.Enter, '\r'), s => s.Overlay == Overlay.None),
            ("Escape clears", c => c.Press(Key.Escape, '\u001b'), s => s.Status.Filter.IsEmpty));
    }

    [TestMethod]
    public async Task Fix_all_asks_first_and_n_cancels()
    {
        var (shell, rig) = await FixableOnlyZshrc();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell,
            ("A", c => c.Type('A'), s => s.Overlay == Overlay.Confirm),
            ("n", c => c.Type('n'), s => s.Overlay == Overlay.None));
        rig.Status.Message.Should().Be("Fix all cancelled; nothing changed.");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"));
    }

    [TestMethod]
    public async Task The_confirmation_titles_the_fix_and_y_applies_it()
    {
        var (shell, rig) = await FixableOnlyZshrc();
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), Results.Ok("wrote ~/.zshrc\n"));
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await XamlHost.Ui(() => window.Console.Type('A'));
        var screen = await window.WaitFor("Fix all · 1 item");
        screen.Rows.Single(r => r.Contains("Fix all · 1 item", StringComparison.Ordinal)).Should().Contain("┌─ Fix all · 1 item ─");
        screen.Find("• Overwrite ~/.zshrc").Should().NotBeNull();
        var add = At(screen, "+export EDITOR=vim");
        screen.Bg(add.X, add.Y).Should().Be(colors[Tokens.DiffAddBg]);
        screen.Bg(add.X + 30, add.Y).Should().Be(colors[Tokens.DiffAddBg], "an added line is shaded the dialog's width");
        var (yx, yy) = At(screen, "y apply   n cancel");
        screen.Fg(yx, yy).Should().Be(colors[Tokens.Accent200]);
        screen.Fg(yx + 2, yy).Should().Be(colors[Tokens.Neutral400]);

        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor(_ => rig.Transport.Calls.Any(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run")), "the fix to run");
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "the confirmation to close");
        await MatchesRenderer(window, shell, new ScreenRenderer(), "after y");
    }

    /// <summary>A dry run longer than the dialog: cut, with a line saying how much more there is.</summary>
    [TestMethod]
    public async Task A_long_dry_run_is_cut_and_says_how_many_more_lines()
    {
        var preview = string.Concat(Enumerable.Range(1, 60).Select(i => $"+line {i}\n"));
        var (shell, _) = await FixableOnlyZshrc(preview);
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await Steps(window, shell, ("A", c => c.Type('A'), s => s.Overlay == Overlay.Confirm));
        (await window.Settled()).Find("more lines (d writes the whole dry run to the Log)").Should().NotBeNull();
    }

    /// <summary>The compact layout's full-screen detail on its own, at the body's size, against the rows the
    /// renderer draws between the tab bar and the command row. (Compact's tab bar, list and status bar are the
    /// narrow and compact hunt's, so the window shows it once those land.)</summary>
    [TestMethod]
    public async Task The_compact_detail_matches_the_renderers_body_and_scrolls()
    {
        var (shell, _) = await Build();
        const int columns = 50, rows = 16;
        shell.Resize(columns, rows);
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        shell.Overlay.Should().Be(Overlay.Detail);

        await using var window = await XamlHost.OpenContent(() => new DetailOverlay(), shell, columns, rows - 3);
        await window.WaitFor(".zshrc");
        var renderer = new ScreenRenderer();
        await BodyMatches(window, shell, renderer, "on opening");

        await XamlHost.Ui(() => shell.HandleKeyAsync(KeyPress.Of('j')));
        await XamlHost.Ui(() => shell.HandleKeyAsync(KeyPress.Of('j')));
        await window.WaitFor(_ => shell.DetailScroll == 2, "two lines down");
        await BodyMatches(window, shell, renderer, "after j j");

        await XamlHost.Ui(() => { for (var i = 0; i < 40; i++) { _ = shell.HandleKeyAsync(KeyPress.Of('j')); } });
        await BodyMatches(window, shell, renderer, "scrolled past the end, clamped");
    }

    private static string Row(Screen screen, string containing) => screen.Row(At(screen, containing).Y);

    /// <summary>Only the dotfile is fixable, so Fix all plans one item.</summary>
    private static async Task<(ShellViewModel Shell, StatusRig.Rig Rig)> FixableOnlyZshrc(string preview = "+export EDITOR=vim\n")
    {
        var (shell, rig) = await Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok(preview));
        rig.Backend.Answers["caps-to-escape"] = (Engine.Status.ItemState.Ok, "fine", null);
        rig.Backend.Answers["ghostty"] = (Engine.Status.ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();
        return (shell, rig);
    }

    private static async Task BodyMatches(XamlHost.OpenWindow window, ShellViewModel shell, ScreenRenderer renderer, string when)
    {
        var colors = await Colors();
        var problems = new List<string>();
        Screen? screen = null;
        CellBuffer? body = null;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            screen = await window.Settled();
            body = await XamlHost.Ui(() =>
            {
                var full = renderer.Render(shell, shell.Columns, shell.Rows, 0);
                var cut = new CellBuffer(full.Width, full.Height - 3);
                for (var y = 0; y < cut.Height; y++)
                {
                    for (var x = 0; x < cut.Width; x++)
                    {
                        var cell = full[x, y + 1];
                        cut.Text(x, y, cell.Ch.ToString(), cell.Fg, cell.Bg);
                    }
                }

                return cut;
            });
            problems = Compare(screen, body, colors, corners: true);
            if (problems.Count == 0)
            {
                return;
            }
        }

        var report = new StringBuilder($"The XAML detail differs from the renderer's body {when}:\n");
        foreach (var p in problems.Take(15))
        {
            report.AppendLine(p);
        }

        report.AppendLine("XAML:").AppendLine(screen!.Dump()).AppendLine("Renderer:").AppendLine(body!.Dump());
        throw new AssertFailedException(report.ToString());
    }
}
