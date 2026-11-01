using System.Reflection;
using System.Text.Json;
using HermitCrab.Engine;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// The TUI as the user sees it: the shared six-item status screen drawn at the design's two frame sizes, read
/// back off the cell buffer (text and color tokens), with no terminal involved.
/// </summary>
[TestClass]
public sealed class ScreenRendererTests
{
    private static async Task<(ShellViewModel Shell, StatusRig.Rig Rig)> Build(int columns = 156, int rows = 42, SessionKind session = SessionKind.Desktop)
    {
        var rig = StatusRig.Build(session: session);
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(
            "--- a/.zshrc\n+++ b/.zshrc\n@@ -1,2 +1,2 @@\n eval \"$(starship init zsh)\"\n-alias ll=\"ls -la\"\n+alias ll=\"eza -la --git\"\n"));
        await rig.Status.CheckAsync();
        await rig.Status.Detail.ShowAsync(rig.Status.SelectedItem);
        var shell = new ShellViewModel(rig.Status, () => { });
        shell.Resize(columns, rows);
        return (shell, rig);
    }

    [TestMethod]
    [DataRow(Avalonia.Input.Key.F, Avalonia.Input.KeyModifiers.Alt, "f")]
    [DataRow(Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.Alt | Avalonia.Input.KeyModifiers.Shift, null)]
    [DataRow(Avalonia.Input.Key.PageUp, Avalonia.Input.KeyModifiers.Alt | Avalonia.Input.KeyModifiers.Control, null)]
    [DataRow(Avalonia.Input.Key.Up, Avalonia.Input.KeyModifiers.Control, null)]
    public void Chords_nothing_is_bound_to_dont_act_as_the_bare_key(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers, string? symbol)
    {
        Host.KeyTranslator.Translate(key, modifiers, symbol).Should().BeNull();
    }

    private static string Row(CellBuffer screen, string containing) =>
        Enumerable.Range(0, screen.Height).Select(screen.RowText).Single(r => r.Contains(containing, StringComparison.Ordinal));

    private static (int X, int Y) At(CellBuffer screen, string text) =>
        screen.Find(text) ?? throw new AssertFailedException($"`{text}` isn't on screen:\n{screen.Dump()}");

    [TestMethod]
    public async Task The_wide_screen_has_the_designs_panes_groups_and_status_bar()
    {
        var (shell, _) = await Build();

        var screen = new ScreenRenderer().Render(shell, 156, 42);

        var tabs = screen.RowText(0);
        tabs.Should().StartWith(" test-mac local ~2 ✗1 ");
        tabs.TrimEnd().Should().EndWith("Status  Spec  Log  Settings");
        At(screen, "╭─ [1] States ─").X.Should().Be(0);
        At(screen, "╭─ [2] Repo ─").X.Should().Be(0);
        At(screen, "╭─ [3] Items · 6 ─").X.Should().Be(ScreenRenderer.LeftWidth + 1);
        At(screen, "╭─ [4] .zshrc ─").X.Should().Be(156 - ScreenRenderer.RightWidth);
        At(screen, "╭─ [5] chezmoi diff ─").X.Should().Be(156 - ScreenRenderer.RightWidth);
        Row(screen, "[3] Items").Should().Contain(" list board v ─╮");

        // The groups in the design's order, Ok closed.
        var headers = new[] { "▾ Drifted (2)", "▾ Missing (1)", "▾ Can't check here (1)", "▾ Manual (1)", "▸ Ok (1)" }.Select(h => At(screen, h).Y).ToList();
        headers.Should().BeInAscendingOrder();
        screen.Find("✓ git").Should().BeNull("Ok is collapsed, so its item isn't listed");

        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +dotfile +chezmoi");
        Row(screen, "✗ missing").Should().MatchRegex(@"✗ missing +1 │");

        var bar = screen.RowText(41);
        bar.Should().StartWith(" LOCAL   test-mac · ");
        bar.Should().Contain("main@4f2a1c · checked 0s ago");
        bar.TrimEnd().Should().EndWith("f fix  F fix all  ␣ tick  v board  L log  : cmd  ^p palette");
    }

    [TestMethod]
    public async Task The_selected_row_is_accent_and_state_is_glyph_plus_color()
    {
        var (shell, _) = await Build();

        var screen = new ScreenRenderer().Render(shell, 156, 42);

        var (x, y) = At(screen, "~ .zshrc");
        x += 2;
        screen[x, y].Fg.Should().Be(Tokens.Accent100, "the selected id");
        screen[x, y].Bg.Should().Be(Tokens.Accent900, "the selected row's background");
        screen[x - 2, y].Should().Be(new Cell('~', Tokens.DriftedFg, Tokens.Accent900), "the glyph keeps its state color when selected");
        screen[ScreenRenderer.LeftWidth + 2, y].Bg.Should().Be(Tokens.Accent900, "the shading is the pane's full width");

        var ghostty = At(screen, "✗ ghostty");
        screen[ghostty.X + 2, ghostty.Y].Fg.Should().Be(Tokens.Neutral200);
        screen[ghostty.X, ghostty.Y].Should().Be(new Cell('✗', Tokens.MissingFg, null));

        var dock = At(screen, "⊘ dock-autohide");
        screen[dock.X + 2, dock.Y].Fg.Should().Be(Tokens.Neutral500, "a can't-check row is dimmed whole");

        var items = At(screen, "[3] Items");
        screen[items.X, items.Y].Fg.Should().Be(Tokens.Accent300, "the focused pane's title");
        screen[items.X - 3, items.Y].Fg.Should().Be(Tokens.Accent, "the focused pane's border");
        var states = At(screen, "[1] States");
        screen[states.X - 3, states.Y].Fg.Should().Be(Tokens.Neutral800, "an unfocused pane's border");
    }

    [TestMethod]
    public async Task The_detail_shows_facts_and_note_and_the_diff_is_colored_by_line()
    {
        var (shell, _) = await Build();

        var screen = new ScreenRenderer().Render(shell, 156, 42);

        Row(screen, "state     ").Should().Contain("state     ~ drifted");
        Row(screen, "# Shell setup.").Should().NotBeNull();
        var removed = At(screen, "-alias ll=\"ls -la\"");
        screen[removed.X, removed.Y].Should().Be(new Cell('-', Tokens.DiffDelFg, Tokens.DiffDelBg));
        screen[removed.X + 40, removed.Y].Bg.Should().Be(Tokens.DiffDelBg, "a removed line is shaded the pane's width");
        var added = At(screen, "+alias ll=\"eza");
        screen[added.X, added.Y].Should().Be(new Cell('+', Tokens.DiffAddFg, Tokens.DiffAddBg));
        var hunk = At(screen, "@@ -1,2 +1,2 @@");
        screen[hunk.X, hunk.Y].Fg.Should().Be(Tokens.DiffHunk);
    }

    [TestMethod]
    public async Task Narrow_drops_the_side_panes_and_puts_the_detail_in_a_bottom_split()
    {
        var (shell, _) = await Build(80, 24);

        var screen = new ScreenRenderer().Render(shell, 80, 24);

        screen.Find("[1] States").Should().BeNull();
        screen.Find("[2] Repo").Should().BeNull();
        screen.RowText(0).Should().StartWith(" test ~2 ✗1 ", "narrow tabs shorten the host, as the design's `mini` does");
        screen.RowText(0).TrimEnd().Should().EndWith("Status");
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +chezmoi\s*$", "narrow lists glyph, id and backend only");

        var split = screen.Height - 2 - ScreenRenderer.NarrowDetailHeight;
        screen.RowText(split).Should().Be(new string('─', 80));
        screen.RowText(split + 1).Should().StartWith(" .zshrc ~ drifted  dotfile · chezmoi");
        screen.RowText(split + 2).Should().StartWith(" # Shell setup.");
        screen.RowText(23).TrimEnd().Should().EndWith("f fix · : cmd · ? keys");
    }

    [TestMethod]
    public async Task At_the_120_column_breakpoint_the_detail_narrows_so_the_list_keeps_its_columns()
    {
        var (shell, _) = await Build(120, 30);

        var screen = new ScreenRenderer().Render(shell, 120, 30);

        ScreenRenderer.RightWidthFor(120).Should().BeLessThan(ScreenRenderer.RightWidth);
        At(screen, "╭─ [4] .zshrc").X.Should().Be(120 - ScreenRenderer.RightWidthFor(120));
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +dotfile +chezmoi", "the kind column still fits");
    }

    [TestMethod]
    public async Task Over_ssh_a_cant_check_group_says_it_needs_a_local_session_only_when_that_is_why()
    {
        var (shell, rig) = await Build(session: SessionKind.Ssh);
        rig.Backend.Answers["dock-autohide"] = (Engine.Status.ItemState.CantCheckHere, "Needs a logged-in desktop session.", null);
        await rig.Status.CheckAsync();

        var screen = new ScreenRenderer().Render(shell, 156, 42);
        Row(screen, "▾ Can't check here (1)").Should().Contain("▾ Can't check here (1) — needs local session");
        screen.RowText(41).Should().StartWith(" SSH ");

        // A brew package on this list can't be checked for another reason; the suffix would then be untrue.
        rig.Backend.Answers["git"] = (Engine.Status.ItemState.CantCheckHere, "Homebrew isn't on this machine.", null);
        await rig.Status.CheckAsync();
        screen = new ScreenRenderer().Render(shell, 156, 42);
        Row(screen, "▾ Can't check here (2)").Should().NotContain("needs local session");
    }

    [TestMethod]
    public async Task The_list_scrolls_to_keep_the_selection_on_screen()
    {
        var (shell, _) = await Build(80, 14);
        var renderer = new ScreenRenderer();
        renderer.Render(shell, 80, 14);

        shell.Status.MoveSelection(100);
        var screen = renderer.Render(shell, 80, 14);

        screen.Find("▸ Ok (1)").Should().NotBeNull("the selection went to the last row, and the list followed it");
        screen.Find("▾ Drifted (2)").Should().BeNull("the top scrolled away");
    }

    [TestMethod]
    public async Task The_palette_and_command_line_draw_over_the_screen()
    {
        var (shell, _) = await Build();
        var renderer = new ScreenRenderer();

        await shell.HandleKeyAsync(KeyPress.CtrlOf('p'));
        foreach (var c in "fix")
        {
            await shell.HandleKeyAsync(KeyPress.Of(c));
        }

        var palette = renderer.Render(shell, 156, 42);
        Row(palette, "› fix").Should().MatchRegex(@"› fix +\d+ of \d+ │");
        Row(palette, "Fix selected · .zshrc").Should().MatchRegex(@"│ Fix selected · \.zshrc +f │");
        Row(palette, "↵ run").Should().Contain("Fixes run via chezmoi apply · ↵ run · ⇥ dry-run");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        foreach (var c in ":fix g")
        {
            await shell.HandleKeyAsync(KeyPress.Of(c));
        }

        var line = renderer.Render(shell, 156, 42);
        line.RowText(40).Should().StartWith(":fix g hostty");
        line[6, 40].Bg.Should().Be(Tokens.Accent300, "the block cursor");
        line[7, 40].Fg.Should().Be(Tokens.Neutral700, "the ghost completion");
        Row(line, "⇥ complete").Should().Contain("⇥ complete · ↑↓ choose · ^p for all commands");
        Row(line, "package · brew · ✗").Should().MatchRegex(@"│ ghostty +package · brew · ✗ │", "the popup's first row: what needs fixing first");
    }

    [TestMethod]
    public async Task Fix_all_shows_the_plan_and_the_dry_run_before_anything_runs()
    {
        var (shell, rig) = await Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));
        rig.Backend.Answers["caps-to-escape"] = (Engine.Status.ItemState.Ok, "fine", null);
        rig.Backend.Answers["ghostty"] = (Engine.Status.ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();

        await shell.HandleKeyAsync(KeyPress.Of('A'));
        var screen = new ScreenRenderer().Render(shell, 156, 42);

        Row(screen, "Fix all · 1 item").Should().Contain("╭─ Fix all · 1 item ─");
        Row(screen, "• Overwrite ~/.zshrc").Should().Contain("with the source version");
        Row(screen, "+export EDITOR=vim").Should().NotBeNull();
        Row(screen, "y apply").Should().Contain("y apply   n cancel");
    }

    [TestMethod]
    public async Task F_on_a_group_with_a_drifted_dotfile_shows_the_confirmation_titled_for_the_group()
    {
        var (shell, rig) = await Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));
        rig.Backend.Answers["caps-to-escape"] = (Engine.Status.ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();

        await shell.HandleKeyAsync(KeyPress.Of('F'));
        var screen = new ScreenRenderer().Render(shell, 156, 42);

        Row(screen, "Fix drifted · 1 item").Should().Contain("╭─ Fix drifted · 1 item ─");
        Row(screen, "y apply").Should().Contain("y apply   n cancel");

        await shell.HandleKeyAsync(KeyPress.Of('n'));
        rig.Status.Message.Should().Be("Fix drifted cancelled; nothing changed.");
    }

    [TestMethod]
    public async Task The_filter_line_narrows_the_list_and_the_pane_shows_the_filter()
    {
        var (shell, _) = await Build();
        var renderer = new ScreenRenderer();

        foreach (var c in "/-state:ok kind:package")
        {
            await shell.HandleKeyAsync(KeyPress.Of(c));
        }

        var screen = renderer.Render(shell, 156, 42);
        screen.RowText(40).Should().StartWith("/ -state:ok kind:package ");
        Row(screen, "[3] Items").Should().Contain("/ filter: -state:ok kind:package ─╮");
        Row(screen, "▾ Missing").Should().Contain("▾ Missing (1 of 1)");
        screen.Find("▾ Drifted").Should().BeNull("no drifted package");
        screen.Find("~ .zshrc").Should().BeNull();

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        screen = renderer.Render(shell, 156, 42);
        screen.Find("~ .zshrc").Should().NotBeNull("Esc on the list clears the filter");
        Row(screen, "[3] Items").Should().Contain("list board v");
    }

    [TestMethod]
    public async Task The_board_draws_a_column_per_state_cards_and_the_drawer()
    {
        var (shell, _) = await Build();
        await shell.HandleKeyAsync(KeyPress.Of('v'));
        await shell.HandleKeyAsync(KeyPress.Of('j'));

        var screen = new ScreenRenderer().Render(shell, 156, 42);

        screen.RowText(0).Should().StartWith(" test-mac  6 items · 1 ok · 17%  ");
        var columns = new[] { "~ Drifted 2", "✗ Missing 1", "⊘ Can't check here 1", "☐ Manual 1" }.Select(t => At(screen, t)).ToList();
        columns.Select(c => c.Y).Distinct().Should().ContainSingle("the columns sit side by side");
        columns.Select(c => c.X).Should().BeInAscendingOrder();
        screen.Find("✓ git").Should().BeNull("ok items are only counted");

        var caps = At(screen, "~ caps-to-escape");
        screen[caps.X + 2, caps.Y].Should().Be(new Cell('c', Tokens.Accent100, Tokens.Accent900), "the selected card");
        screen[caps.X - 2, caps.Y - 1].Should().Be(new Cell('╭', Tokens.Accent600, Tokens.Accent900));
        var dock = At(screen, "⊘ dock-autohide");
        screen[dock.X - 2, dock.Y - 1].Ch.Should().Be('╭');
        screen[dock.X, dock.Y - 1].Ch.Should().Be('┄', "a can't-check card is dashed");
        Row(screen, "F fix column").Should().Contain("␣ tick · commits to fleet/");

        Row(screen, "╭─ caps-to-escape ─").Should().NotBeNull("the drawer is titled with the selected item");
        var expected = At(screen, "{ Src: 0x700000039");
        screen[expected.X, expected.Y].Fg.Should().Be(Tokens.OkFg, "expected in green");
        var got = At(screen, "(null)");
        screen[got.X, got.Y].Fg.Should().Be(Tokens.MissingFg, "got in rose");
        screen.RowText(41).TrimEnd().Should().EndWith("h/l column · j/k card · f fix · ^p palette · ? help");
    }

    [TestMethod]
    public async Task Settings_shows_sections_the_backends_table_toggles_and_help()
    {
        var (shell, rig) = await Build();
        shell.Settings = new Ui.Settings.SettingsViewModel(new Ui.Settings.HermitCrabPreferences(), "/prefs/preferences.json", rig.Status,
            _ => Task.FromResult<IReadOnlyList<Engine.Backends.BackendStatus>>(
                [new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"), new("winget", false, null, "not used on macOS")]));
        await shell.HandleKeyAsync(KeyPress.Of(','));

        var screen = new ScreenRenderer().Render(shell, 156, 42);

        Row(screen, "╭─ Sections").Should().Contain("╭─ General ─").And.Contain("writes /prefs/preferences.json");
        Row(screen, "› General").Should().NotBeNull();
        Row(screen, "chezmoi    2.73.3").Should().MatchRegex(@"✓  chezmoi +2\.73\.3 +/opt/homebrew/bin/chezmoi");
        Row(screen, "winget").Should().MatchRegex(@"–  winget +— +not used on macOS");
        var check = At(screen, "[x] Run all checks on launch");
        screen[check.X, check.Y].Fg.Should().Be(Tokens.OkFg);
        screen[check.X + 4, check.Y].Bg.Should().Be(Tokens.Accent900, "it's the selected row");
        Row(screen, "[ ] Show ok items expanded").Should().NotBeNull();
        Row(screen, "╭─ Run all checks on launch").Should().NotBeNull("the help pane is titled with the row");
        screen.RowText(41).Should().StartWith(" SETTINGS ");
        screen.RowText(41).TrimEnd().Should().EndWith("j/k move · ␣ toggle · ↵ edit · esc back");
    }

    [TestMethod]
    public void Every_token_the_renderer_uses_is_in_the_theme_preset()
    {
        var theme = ThemeTokens();

        Tokens.All.Should().NotBeEmpty();
        theme.Should().Contain(Tokens.All, "a token missing from the theme would throw when painted");
    }

    [TestMethod]
    public async Task Every_cell_on_every_screen_uses_a_theme_token()
    {
        var theme = ThemeTokens();
        var (shell, _) = await Build();
        var renderer = new ScreenRenderer();
        var screens = new List<CellBuffer> { renderer.Render(shell, 156, 42), renderer.Render(shell, 80, 24), renderer.Render(shell, 50, 20) };
        foreach (var key in new[] { KeyPress.CtrlOf('p'), KeyPress.Named(KeyName.Escape), KeyPress.Of('?'), KeyPress.Of('x'), KeyPress.Of('v') })
        {
            await shell.HandleKeyAsync(key);
            screens.Add(renderer.Render(shell, 156, 42));
        }

        var used = screens.SelectMany(s => Enumerable.Range(0, s.Height).SelectMany(y => s.Spans(y)))
            .SelectMany(span => new[] { span.Fg, span.Bg }).OfType<string>().Distinct().ToList();

        theme.Should().Contain(used);
    }

    [TestMethod]
    public void The_first_run_and_load_error_screens_say_what_to_do()
    {
        var notFound = new WorkspaceLoad(null,
            [new SpecDiagnostic(DiagnosticSeverity.Error, "Couldn't find the spec repo: chezmoi isn't installed. Pass --source to name it.", null)], "");
        var welcome = StartupRenderer.Failed(notFound, 100, 30).Dump();
        welcome.Should().Contain("Welcome to HermitCrab").And.Contain("chezmoi init").And.Contain("r try again   q quit");

        var broken = new WorkspaceLoad(null,
            [new SpecDiagnostic(DiagnosticSeverity.Error, "Item has no `id`.", new SourceLocation(4, 5))], "/repo/hermitcrab.yaml");
        var error = StartupRenderer.Failed(broken, 100, 30).Dump();
        error.Should().Contain("The spec repo didn't load").And.Contain("✗ line 4: Item has no `id`.").And.Contain("press r to load it again");
    }

    private static HashSet<string> ThemeTokens()
    {
        using var stream = typeof(ScreenRenderer).Assembly.GetManifestResourceStream("HermitCrab.Tui.Themes.hermitcrab-nocturne.json")
            ?? throw new InvalidOperationException("theme not embedded");
        using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        return [.. json.RootElement.GetProperty("tokens").EnumerateObject().Select(p => p.Name)];
    }
}
