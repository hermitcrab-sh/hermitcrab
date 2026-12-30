using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Log;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The Log (<c>L</c>) on a focusable Consolonia <see cref="ScrollViewer"/>: the empty Log, following new output,
/// scrolling back with j/k, PgUp, g and the mouse wheel (and staying put while scrolled back), G to the end and
/// following again, and the colours of each kind of line.
/// </summary>
[TestClass]
public sealed class LogViewTests
{
    /// <summary>The body holds 36 lines at 156×42: the pane from row 2 to row 39, less its frame.</summary>
    private const int Shown = 36;

    /// <summary>The first and last rows of the pane's body.</summary>
    private const int Top = 3;
    private const int Bottom = Top + Shown - 1;

    private static async Task<ShellViewModel> Build()
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""));
        await rig.Status.CheckAsync();
        rig.Status.Log.Lines.Clear();   // whatever the check logged; each test writes its own
        return new ShellViewModel(rig.Status, () => { });
    }

    /// <summary>Every kind of line the Log colours, each short enough for one row: a rule, errors and warnings, a
    /// diff and plain output. (Lines that wrap are <see cref="Leftover"/>'s and <see cref="LongAdded"/>.)</summary>
    private static IEnumerable<string> Lines(int count) => Enumerable.Range(1, count).Select(i => (i % 9) switch
    {
        0 => $"── chezmoi apply · run {i} ──",
        1 => $"error: run {i} failed",
        2 => $"Warning: run {i} skipped a file",
        3 => $"--- a/.zshrc {i}",
        4 => $"@@ -{i},2 +{i},2 @@",
        5 => $"-alias ll=\"ls -la\" {i}",
        6 => $"+alias ll=\"eza -la --git\" {i}",
        7 => $" context {i}",
        _ => $"line {i}",
    });

    /// <summary>The warning a leftover setting script gives (RepoActions.Remove), as the Log prints it: wider than
    /// the pane at 140 columns, and four rows at 80. <paramref name="run"/> tells them apart.</summary>
    private static string Leftover(int? run = null) =>
        $"warning: {(run is null ? "" : $"run {run}: ")}.chezmoiscripts/run_onchange_keyboard-repeat-delay-standard.sh.tmpl is a setting's script, "
        + "but no item in hermitcrab.yaml names it. chezmoi still runs it on each machine that hasn't run it yet. "
        + "Delete it from the repo to stop that, or add the setting again.";

    /// <summary>An added diff line wider than the pane: it wraps like any other line, shaded on every row.</summary>
    private static readonly string LongAdded =
        "+alias ll=\"eza -la --git\" # " + string.Join(' ', Enumerable.Range(1, 40).Select(n => $"word{n}")) + " end.";

    /// <summary>The last row of the pane's body at any size: the frame's bottom and the two bars are below it.</summary>
    private static int BottomOf(Screen screen) => screen.Height - 4;

    /// <summary>A body row's text, without the frame, the margin and the scroll bar.</summary>
    private static string Body(Screen screen, int y) => screen.Row(y)[1..^2].Trim();

    /// <summary>The wrapped line that starts on row <paramref name="y"/>, read on to the row that ends it with
    /// <paramref name="end"/>: its rows joined as the words were. A line wraps at a space, which the row break
    /// stands for, or after a hyphen, which stays on the row.</summary>
    private static (string Text, int Rows) ReadFrom(Screen screen, int y, string end = "again.")
    {
        var text = "";
        var rows = 0;
        for (; y <= BottomOf(screen); y++, rows++)
        {
            var row = Body(screen, y);
            text += text.Length == 0 || text.EndsWith('-') ? row : " " + row;
            if (row.EndsWith(end, StringComparison.Ordinal))
            {
                return (text, rows + 1);
            }
        }

        return (text, rows);
    }

    /// <summary>The Log ends with the last row of <see cref="Leftover"/>(<paramref name="run"/>): that line is the
    /// last one, whole, its end on the pane's last row.</summary>
    private static bool EndsWithLeftover(Screen screen, int run)
    {
        if (!Body(screen, BottomOf(screen)).EndsWith("again.", StringComparison.Ordinal))
        {
            return false;
        }

        for (var y = BottomOf(screen); y >= Top; y--)
        {
            if (Body(screen, y).StartsWith("warning: ", StringComparison.Ordinal))
            {
                var (text, _) = ReadFrom(screen, y);
                return text == Leftover(run);
            }
        }

        return false;
    }

    private static Task<bool> AtTheEnd(XamlHost.OpenWindow window) => XamlHost.Ui(() =>
    {
        var scroller = Scroller(window);
        return scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 0.5;
    });

    private static Task Append(ShellViewModel shell, IEnumerable<string> lines) => XamlHost.Ui(() =>
    {
        foreach (var line in lines)
        {
            shell.Status.Log.Append(line);
        }
    });

    private static async Task<XamlHost.OpenWindow> OpenLog(ShellViewModel shell, string title, ushort columns = XamlHost.Columns, ushort rows = XamlHost.Rows)
    {
        var window = await XamlHost.Open(shell, columns, rows);
        try
        {
            await window.WaitFor("checked 0s ago");
            await XamlHost.Ui(() => window.Console.Type('L'));
            await window.WaitFor(title);
            return window;
        }
        catch
        {
            await window.DisposeAsync();   // or the next test waits on this window for ever
            throw;
        }
    }

    /// <summary>The text of the pane's last body row, without its frame and the scroll bar in its last column.</summary>
    private static string Last(Screen screen) => screen.Row(Bottom)[1..^2].TrimEnd();

    private static string First(Screen screen) => screen.Row(Top)[1..^2].TrimEnd();

    /// <summary>The pane's last body row is log line <paramref name="n"/> (every line carries its number).</summary>
    private static bool EndsAt(Screen screen, int n) => Regex.IsMatch(screen.Row(Bottom), $@"(?<!\d){n}(?!\d)");

    [TestMethod]
    public async Task Bullets_in_ordinary_output_are_neutral_and_diff_lines_keep_their_colours()
    {
        var shell = await Build();
        await Append(shell, ["- skipped package", "+ added choice", "@@ -1 +1 @@", "-  old", "+  new", "-flag", "+alias"]);
        await using var window = await OpenLog(shell, "Log · 7 lines");
        var screen = await window.Settled();
        var colors = await Colors();
        foreach (var bullet in new[] { "- skipped package", "+ added choice", "-flag", "+alias" })
        {
            var at = At(screen, bullet);
            screen.Fg(at.X, at.Y).Should().Be(colors[Tokens.Neutral300]);
        }
        var old = At(screen, "-  old");
        var added = At(screen, "+  new");
        screen.Bg(old.X, old.Y).Should().Be(colors[Tokens.DiffDelBg]);
        screen.Bg(added.X, added.Y).Should().Be(colors[Tokens.DiffAddBg]);
    }

    [TestMethod]
    public async Task The_empty_log_says_what_will_print_there()
    {
        var shell = await Build();
        await using var window = await OpenLog(shell, "Nothing yet. Fixes and dry runs print here.");

        var screen = await window.Settled();
        shell.View.Should().Be(ShellView.Log);
        screen.Find("┌─ Log · 0 lines ─").Should().NotBeNull();
        screen.Row(2).TrimEnd().Should().EndWith(" j/k scroll · G end · esc back ─┐");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) == Scroller(window)).Result, "the scroll viewer to have the keys");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.View == ShellView.Status, "esc to go back to Status");
        await window.WaitFor("[3] Items · 6");
    }

    [TestMethod]
    public async Task The_log_follows_new_output_at_the_bottom()
    {
        var shell = await Build();
        await Append(shell, ["the first line"]);
        await using var window = await OpenLog(shell, "Log · 1 line ");
        var colors = await Colors();

        var screen = await window.Settled();
        First(screen).Should().Be(" the first line");

        await Append(shell, Lines(60));
        screen = await window.WaitFor(s => s.Find("Log · 61 lines") is not null && EndsAt(s, 60), "the end in view");
        screen.Find("the first line").Should().BeNull("it has scrolled off the top");

        // Each kind of line in its colour.
        var error = At(screen, "error: run 55 failed");
        screen.Fg(error.X, error.Y).Should().Be(colors[Tokens.DriftedFg]);
        var rule = At(screen, "── chezmoi apply · run 54 ──");
        screen.Fg(rule.X, rule.Y).Should().Be(colors[Tokens.Neutral600]);
        var added = At(screen, "+alias ll=\"eza -la --git\" 51");
        screen.Fg(added.X, added.Y).Should().Be(colors[Tokens.DiffAddFg]);
        screen.Bg(added.X, added.Y).Should().Be(colors[Tokens.DiffAddBg]);
        screen.Row(added.Y)[^2].Should().BeOneOf(['░', '█', '▴', '▾'], "the scroll bar, while there's more than fits");
        var plain = At(screen, "line 53");
        screen.Fg(plain.X, plain.Y).Should().Be(colors[Tokens.Neutral300]);

        await Append(shell, Lines(70).Skip(60));
        screen = await window.WaitFor(s => s.Find("Log · 71 lines") is not null && EndsAt(s, 70), "still at the end after more output");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
    }

    [TestMethod]
    public async Task J_k_PgUp_g_and_G_scroll_it_and_it_stays_put_while_scrolled_back()
    {
        var shell = await Build();
        await Append(shell, Lines(80));
        await using var window = await OpenLog(shell, "Log · 80 lines");
        await window.WaitFor(s => Last(s) == " line 80", "the end");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Type('k');
            window.Console.Type('k');
        });
        await window.WaitFor(s => EndsAt(s, 77), "three k: three lines up");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(s => EndsAt(s, 78), "j: one line down");

        // New output while scrolled back doesn't move the view.
        var before = await window.Settled();
        await Append(shell, ["line 81"]);
        var after = await window.WaitFor("Log · 81 lines");
        Last(after).Should().Be(Last(before), "scrolled back, the Log stays where it is");

        await XamlHost.Ui(() => window.Console.Press(Key.PageUp));
        await window.WaitFor(s => EndsAt(s, 78 - Shown), "PgUp: a page up");

        await XamlHost.Ui(() => window.Console.Type('g'));
        var top = await window.WaitFor(s => First(s) == " error: run 1 failed", "g: the top");
        top.Find("line 80").Should().BeNull();

        await XamlHost.Ui(() => window.Console.Type('G'));
        await window.WaitFor(s => Last(s) == " line 81", "G: the end");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue("back at the end, it follows again");
        await Append(shell, ["line 82"]);
        await window.WaitFor(s => Last(s) == " line 82", "following new output again");
    }

    [TestMethod]
    public async Task The_mouse_wheel_scrolls_it()
    {
        var shell = await Build();
        await Append(shell, Lines(80));
        await using var window = await OpenLog(shell, "Log · 80 lines");
        await window.WaitFor(s => Last(s) == " line 80", "the end");

        await XamlHost.Ui(() => window.Console.Wheel(40, 20, 1));
        var up = await window.WaitFor(s => Last(s) != " line 80", "the wheel to scroll up");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();
        up.Find("line 80").Should().BeNull();

        await XamlHost.Ui(() => window.Console.Wheel(40, 20, -50));
        await window.WaitFor(s => Last(s) == " line 80", "the wheel back down to the end");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
    }

    /// <summary>A warning wider than the pane wraps, so what to do about it can be read; so does a diff line, in its
    /// colours, shaded the pane's full width on every row it takes.</summary>
    [TestMethod]
    [DataRow((ushort)80, (ushort)24, 4)]
    [DataRow((ushort)140, (ushort)40, 2)]
    public async Task A_long_warning_wraps_so_all_of_it_can_be_read(ushort columns, ushort rows, int wrapped)
    {
        var shell = await Build();
        await Append(shell, [Leftover(), "@@ -0,0 +1 @@", LongAdded, "line after"]);
        await using var window = await OpenLog(shell, "Log · 4 lines");
        var colors = await Colors();

        var screen = await window.Resize(columns, rows);
        screen = await window.WaitFor(s => s.Find("add the setting again.") is not null, "the warning rewrapped");
        screen = await window.Settled();
        var start = At(screen, "warning: .chezmoiscripts/");
        start.Y.Should().Be(Top);
        var (text, count) = ReadFrom(screen, start.Y);
        text.Should().Be(Leftover(), "every word of it is on the screen, in order");
        count.Should().Be(wrapped);
        for (var y = start.Y; y < start.Y + count; y++)
        {
            screen.Fg(2, y).Should().Be(colors[Tokens.DriftedFg], $"row {y} of the warning is in the warning's colour");
        }

        var added = start.Y + count + 1;
        var (diff, diffRows) = ReadFrom(screen, added, "end.");
        diff.Should().Be(LongAdded, "every word of the diff line is on the screen too");
        diffRows.Should().BeGreaterThan(1);
        for (var y = added; y < added + diffRows; y++)
        {
            screen.Fg(2, y).Should().Be(colors[Tokens.DiffAddFg], $"row {y} of the added line is in its colour");
            screen.Bg(2, y).Should().Be(colors[Tokens.DiffAddBg], $"row {y} is shaded from its first column");
            screen.Bg(screen.Width - 4, y).Should().Be(colors[Tokens.DiffAddBg], $"row {y} is shaded to the pane's edge");
        }

        Body(screen, added + diffRows).Should().Be("line after");
        screen.Bg(2, added + diffRows).Should().NotBe(colors[Tokens.DiffAddBg], "the shading stops with the line");
        screen.Find("Log · 4 lines").Should().NotBeNull("the title counts lines, not rows");
    }

    /// <summary>With lines of different heights, the Log still reaches its very end, follows new wrapped lines and
    /// a resize that rewraps them, stays put while scrolled back, and g, G, PgUp, End, j and k still move it.</summary>
    [TestMethod]
    public async Task It_follows_and_scrolls_back_with_wrapped_lines()
    {
        var shell = await Build();
        await Append(shell, ["the first line"]);
        await using var window = await OpenLog(shell, "Log · 1 line ", 140, 40);

        await Append(shell, Enumerable.Range(1, 40).SelectMany(i => new[] { $"line {i}", Leftover(i) }));
        await window.WaitFor(s => s.Find("Log · 81 lines") is not null && EndsWithLeftover(s, 40), "the last warning whole at the end");
        (await AtTheEnd(window)).Should().BeTrue("ScrollToEnd reached the real end, not an estimate of it");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();

        await Append(shell, [Leftover(41)]);
        await window.WaitFor(s => s.Find("Log · 82 lines") is not null && EndsWithLeftover(s, 41), "a new wrapped line followed");

        // Narrower, every warning takes more rows; wider again, fewer. The end stays in view both ways.
        await window.Resize(80, 24);
        await window.WaitFor(s => EndsWithLeftover(s, 41), "the end at 80×24");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue("a resize doesn't stop it following");
        await Append(shell, [Leftover(42)]);
        await window.WaitFor(s => s.Find("Log · 83 lines") is not null && EndsWithLeftover(s, 42), "following at 80×24");
        await window.Resize(140, 40);
        await window.WaitFor(s => EndsWithLeftover(s, 42), "the end at 140×40 again");
        (await AtTheEnd(window)).Should().BeTrue();

        // k a row up stops following; new output then leaves the view where it is.
        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Type('k');
            window.Console.Type('k');
        });
        await window.WaitFor(s => !EndsWithLeftover(s, 42), "k to scroll up");
        var back = await window.Settled();
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();
        await Append(shell, [Leftover(43), "line 44"]);
        await window.WaitFor("Log · 85 lines");
        var after = await window.Settled();
        Enumerable.Range(Top, BottomOf(after) - Top + 1).Select(y => after.Row(y)[..^2])
            .Should().Equal(Enumerable.Range(Top, BottomOf(back) - Top + 1).Select(y => back.Row(y)[..^2]), "scrolled back, the Log stays where it is");

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(s => s.Row(Top) != after.Row(Top), "j a row down");

        await XamlHost.Ui(() => window.Console.Press(Key.PageUp));
        await window.WaitFor(s => s.Find("warning: run 42: ") is null && s.Find("line 44") is null, "PgUp: a page up");

        await XamlHost.Ui(() => window.Console.Type('g'));
        await window.WaitFor(s => Body(s, Top) == "the first line", "g: the top");

        await XamlHost.Ui(() => window.Console.Type('G'));
        await window.WaitFor(s => Body(s, BottomOf(s)) == "line 44", "G: the end");
        (await AtTheEnd(window)).Should().BeTrue();
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue("back at the end, it follows again");
        await Append(shell, [Leftover(45)]);
        await window.WaitFor(s => EndsWithLeftover(s, 45), "following a wrapped line again");

        // Home while following: going there measures lines the panel had only guessed at, which mustn't count as
        // new output to follow.
        await XamlHost.Ui(() => window.Console.Press(Key.Home));
        await window.WaitFor(s => Body(s, Top) == "the first line", "Home: the top");
        await window.Settled();
        Body(await window.Settled(), Top).Should().Be("the first line", "it stays at the top");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();
        await XamlHost.Ui(() => window.Console.Press(Key.End));
        await window.WaitFor(s => EndsWithLeftover(s, 45), "End: the end");
        (await AtTheEnd(window)).Should().BeTrue();
    }

    /// <summary>Lines <paramref name="from"/> on, of mixed heights at 140 columns: one row, two (<see cref="Leftover"/>)
    /// and four. Every third, from the second, is a warning, so a count that ends on one ends the Log with it.</summary>
    private static IEnumerable<string> Mixed(int from, int count) => Enumerable.Range(from, count).Select(i => (i % 3) switch
    {
        0 => $"line {i}",
        1 => Leftover(i),
        _ => $"note {i}: {string.Join(' ', Enumerable.Repeat("long", 100))}",
    });

    /// <summary>The rows the scroll bar's thumb takes, top to bottom.</summary>
    private static List<int> Thumb(Screen screen) =>
        [.. Enumerable.Range(Top, BottomOf(screen) - Top + 1).Where(y => screen.Row(y)[^2] == '█')];

    private static string[] BodyRows(Screen screen) =>
        [.. Enumerable.Range(Top, BottomOf(screen) - Top + 1).Select(y => screen.Row(y)[..^2])];

    /// <summary>The wheel up from the end over lines of mixed heights scrolls back and stays there. Far enough up
    /// (15 notches, 45 rows) it reaches lines the panel had only estimated, so measuring them changes the extent in
    /// the same event as the wheel's offset: that's still the user scrolling, not the panel settling.</summary>
    [TestMethod]
    public async Task The_wheel_scrolls_back_over_wrapped_lines_and_stays_there()
    {
        var shell = await Build();
        await Append(shell, Mixed(1, 58));
        await using var window = await OpenLog(shell, "Log · 58 lines", 140, 40);
        await window.WaitFor(s => EndsWithLeftover(s, 58), "the end");

        await XamlHost.Ui(() => window.Console.Wheel(40, 20, 15));
        await window.WaitFor(s => !EndsWithLeftover(s, 58), "the wheel to scroll up");
        var up = await window.Settled();
        BodyRows(await window.Settled()).Should().Equal(BodyRows(up), "it stays where the wheel left it");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();
        (await AtTheEnd(window)).Should().BeFalse();

        await Append(shell, Mixed(59, 60));
        await window.WaitFor("Log · 118 lines");
        BodyRows(await window.Settled()).Should().Equal(BodyRows(up), "new output leaves it there");

        await XamlHost.Ui(() => window.Console.Wheel(40, 20, -500));
        await window.WaitFor(s => EndsWithLeftover(s, 118), "the wheel back down to the end");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
        await Append(shell, Mixed(119, 60));
        await window.WaitFor(s => EndsWithLeftover(s, 178), "following again");
    }

    /// <summary>Dragging the scroll bar's thumb up from the end over lines of mixed heights scrolls back and stays
    /// there for as long as the button is held, and after the drag loses the pointer; dragged back to the end and
    /// let go, the Log follows again. Neither the release nor the lost capture leaves the drag counting as held, so
    /// output after either is followed once the Log is at its end.</summary>
    [TestMethod]
    public async Task Dragging_the_scroll_bar_scrolls_back_over_wrapped_lines_and_stays_there()
    {
        var shell = await Build();
        await Append(shell, Mixed(1, 58));
        await using var window = await OpenLog(shell, "Log · 58 lines", 140, 40);
        var screen = await window.WaitFor(s => EndsWithLeftover(s, 58), "the end");
        IPointer? pointer = null;
        await XamlHost.Ui(() => Scroller(window).AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true));
        var bar = screen.Width - 2;

        var thumb = Thumb(screen);
        thumb.Should().NotBeEmpty();
        thumb[^1].Should().Be(BottomOf(screen) - 1, "at the end, the thumb is at the bottom, above the ▾");

        // The press, and only later the moves, as a terminal sends a drag. The first move reaches lines the panel
        // had only estimated, so the extent changes with the offset.
        await XamlHost.Ui(() => window.Console.Down(bar, thumb[0]));
        await window.Settled();
        await XamlHost.Ui(() => window.Console.Drag(bar, thumb[0] - 15));
        await window.WaitFor(s => !EndsWithLeftover(s, 58), "the drag to scroll up");
        await window.Settled();
        await XamlHost.Ui(() => window.Console.Drag(bar, thumb[0] - 20));
        var dragged = await window.WaitFor(s => Thumb(s).FirstOrDefault() < thumb[0] - 17, "the thumb further up");
        dragged = await window.Settled();
        BodyRows(await window.Settled()).Should().Equal(BodyRows(dragged), "it stays where it was dragged");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();
        (await AtTheEnd(window)).Should().BeFalse();

        // The drag loses the pointer while the button is still down; new output then leaves the view where it is.
        await XamlHost.Ui(() => pointer!.Capture(null));
        await XamlHost.Ui(() => window.Console.Up(bar, thumb[0] - 20));
        await Append(shell, Mixed(59, 60));
        await window.WaitFor("Log · 118 lines");
        BodyRows(await window.Settled()).Should().Equal(BodyRows(dragged), "scrolled back, new output leaves it there");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();

        // G to the end: following again, and a batch of wrapped lines settling isn't taken for a drag.
        await XamlHost.Ui(() => window.Console.Type('G'));
        await window.WaitFor(s => EndsWithLeftover(s, 118), "G: the end");
        await Append(shell, Mixed(119, 60));
        await window.WaitFor(s => EndsWithLeftover(s, 178), "following after the lost capture");

        // Drag up, then back down past the end, and let go: following again.
        screen = await window.Settled();
        thumb = Thumb(screen);
        await XamlHost.Ui(() => window.Console.Down(bar, thumb[0]));
        await window.Settled();
        await XamlHost.Ui(() => window.Console.Drag(bar, thumb[0] - 15));
        await window.WaitFor(s => !EndsWithLeftover(s, 178), "the drag to scroll up again");
        await window.Settled();
        await XamlHost.Ui(() => window.Console.Drag(bar, BottomOf(screen) + 2));
        await window.Settled();
        await XamlHost.Ui(() => window.Console.Up(bar, BottomOf(screen) + 2));
        await window.WaitFor(s => EndsWithLeftover(s, 178), "dragged back to the end");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue("let go at the end, it follows");
        await Append(shell, Mixed(179, 60));
        await window.WaitFor(s => s.Find("Log · 238 lines") is not null && EndsWithLeftover(s, 238), "following after the release");
        (await AtTheEnd(window)).Should().BeTrue();
    }

    /// <summary>A quick click (press and release together) on the scroll bar's track above the thumb pages up and
    /// stays there. Four-row notes sit above a tail of one-row lines, so the panel guesses their height from the
    /// short lines it measured at the end, and the page the click reaches changes the extent with the offset: the
    /// click has let go by then, so it's the press that marks the scroll as the user's.</summary>
    [TestMethod]
    public async Task A_click_on_the_scroll_bar_track_pages_back_and_stays_there()
    {
        var shell = await Build();
        await Append(shell, Enumerable.Range(1, 40).Select(i => $"note {i}: {string.Join(' ', Enumerable.Repeat("long", 100))}")
            .Concat(Enumerable.Range(41, 20).Select(i => $"line {i}")));
        await using var window = await OpenLog(shell, "Log · 60 lines", 140, 40);
        var screen = await window.WaitFor(s => Body(s, BottomOf(s)) == "line 60", "the end");
        var bar = screen.Width - 2;
        Thumb(screen)[0].Should().BeGreaterThan(Top + 2, "there's track above the thumb to click");

        await XamlHost.Ui(() => window.Console.Click(bar, Top + 1));
        await window.WaitFor(s => s.Find("line 60") is null, "the click to page up");
        var up = await window.Settled();
        BodyRows(await window.Settled()).Should().Equal(BodyRows(up), "it stays where the click left it");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();
        (await AtTheEnd(window)).Should().BeFalse();

        await Append(shell, Enumerable.Range(61, 20).Select(i => $"line {i}"));
        await window.WaitFor("Log · 80 lines");
        BodyRows(await window.Settled()).Should().Equal(BodyRows(up), "new output leaves it there");
    }

    /// <summary>The button held on the Log's text, not its scroll bar, isn't scrolling: wrapped output streaming in
    /// meanwhile is still followed to the end. The Log holds one line, so the panel guesses a row a line, and the
    /// batch of wrapped lines' jump to the end corrects that guess as it lands: the offset and the extent move in the
    /// same event, with the pointer captured on the Log's content.</summary>
    [TestMethod]
    public async Task Holding_the_button_on_the_text_leaves_it_following()
    {
        var shell = await Build();
        await Append(shell, ["the first line"]);
        await using var window = await OpenLog(shell, "Log · 1 line ", 140, 40);

        await XamlHost.Ui(() => window.Console.Down(20, Top));
        await window.Settled();
        await Append(shell, Enumerable.Range(1, 40).SelectMany(i => new[] { $"line {i}", Leftover(i) }));
        await window.WaitFor(s => s.Find("Log · 81 lines") is not null && EndsWithLeftover(s, 40), "the new end in view while the button is held");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
        (await AtTheEnd(window)).Should().BeTrue();

        await XamlHost.Ui(() => window.Console.Up(20, Top));
        await Append(shell, Enumerable.Range(41, 20).SelectMany(i => new[] { $"line {i}", Leftover(i) }));
        await window.WaitFor(s => s.Find("Log · 121 lines") is not null && EndsWithLeftover(s, 60), "still following once let go");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
    }

    /// <summary>A key that doesn't scroll (j at the end) leaves the Log following: when a batch of wrapped lines then
    /// arrives and the panel settles its estimate of their height, that isn't the user scrolling back.</summary>
    [TestMethod]
    public async Task A_key_that_doesnt_scroll_leaves_it_following()
    {
        var shell = await Build();
        await Append(shell, Enumerable.Range(1, 20).SelectMany(i => new[] { $"line {i}", Leftover(i) }));
        await using var window = await OpenLog(shell, "Log · 40 lines");
        await window.WaitFor(s => EndsWithLeftover(s, 20), "the end");

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.Settled();
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue("j at the end goes nowhere");

        await Append(shell, Enumerable.Range(21, 40).SelectMany(i => new[] { $"line {i}", Leftover(i) }));
        await window.WaitFor(s => s.Find("Log · 120 lines") is not null && EndsWithLeftover(s, 60), "the new end in view");
        (await AtTheEnd(window)).Should().BeTrue();
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
    }

    /// <summary>Wrapped lines are still realized only as they come into view: 5000 of them cost about a screenful,
    /// at the end and at the top.</summary>
    [TestMethod]
    public async Task Five_thousand_wrapped_lines_cost_about_a_screenful()
    {
        var shell = await Build();
        await Append(shell, Enumerable.Range(1, 2500).SelectMany(i => new[] { $"line {i}", Leftover(i) }));
        await using var window = await OpenLog(shell, "Log · 5000 lines");
        await window.WaitFor(s => EndsWithLeftover(s, 2500), "the end");
        (await XamlHost.Ui(() => LineItems(window).GetRealizedContainers().Count())).Should().BeLessThan(2 * Shown);

        await XamlHost.Ui(() => window.Console.Type('g'));
        await window.WaitFor(s => Body(s, Top) == "line 1", "g: the top");
        (await XamlHost.Ui(() => LineItems(window).GetRealizedContainers().Count())).Should().BeLessThan(2 * Shown);
    }

    /// <summary>The overlays are drawn over the Log too; the Log has the keys again once they close.</summary>
    [TestMethod]
    public async Task Help_opens_over_the_log()
    {
        var shell = await Build();
        await Append(shell, Lines(80));
        await using var window = await OpenLog(shell, "Log · 80 lines");

        await XamlHost.Ui(() => window.Console.Type('?'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Help, "? over the Log");
        await window.WaitFor("Log · 80 lines");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "esc to close help");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) == Scroller(window)).Result, "the scroll viewer to have the keys");
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(s => EndsAt(s, 79), "k scrolls the Log");
    }

    private static LogView View(XamlHost.OpenWindow window) => window.Window.GetVisualDescendants().OfType<LogView>().Single();

    private static ScrollViewer Scroller(XamlHost.OpenWindow window) => View(window).FindControl<ScrollViewer>("Scroller")!;

    private static ItemsControl LineItems(XamlHost.OpenWindow window) => View(window).FindControl<ItemsControl>("Lines")!;

    private static Control? Focused(XamlHost.OpenWindow window) => window.Window.FocusManager?.GetFocusedElement() as Control;
}
