using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Rendering;
using Avalonia.VisualTree;
using Consolonia.Core.Drawing.PixelBufferImplementation;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Board;
using HermitCrab.Tui.Views.Log;
using HermitCrab.Tui.Views.Settings;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Tui.Views.Spec;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Shell;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The harness itself: a <see cref="Screen"/> answers in terminal cells, so a glyph two cells wide doesn't shift
/// the columns and colours after it (cubic's review of #2: the colours were kept per UTF-16 character).
/// </summary>
[TestClass]
public sealed class TestConsoleTests
{
    /// <summary>A two-cell glyph whose text is one character (中), and one that is a surrogate pair (🐚), each
    /// followed by text in another colour: that text is found at its cell column, and has its own colour there.</summary>
    [TestMethod]
    [DataRow("中")]
    [DataRow("🐚")]
    public async Task A_wide_glyph_takes_two_cells_and_the_colours_after_it_stay_in_their_cells(string wide)
    {
        await using var window = await XamlHost.OpenContent(() => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                new TextBlock { Text = wide, Foreground = Theme.Brush(Tokens.DriftedFg) },
                new TextBlock { Text = "after", Foreground = Theme.Brush(Tokens.OkFg), Background = Theme.Brush(Tokens.Accent900) },
            },
        }, new object(), 20, 3);
        var colors = await Colors();

        var screen = await window.WaitFor("after");
        screen.Find("after").Should().Be((2, 0), "the wide glyph takes cells 0 and 1");
        screen.Find(wide + "after").Should().Be((0, 0), "the row reads as the terminal shows it");
        screen.Row(0).Length.Should().Be(20, "one character per cell");
        screen.Fg(0, 0).Should().Be(colors[Tokens.DriftedFg]);
        screen.Fg(1, 0).Should().Be(colors[Tokens.DriftedFg], "the glyph's second cell is the glyph's");
        screen.Fg(2, 0).Should().Be(colors[Tokens.OkFg], "the text after it keeps its colour in its own cell");
        screen.Bg(2, 0).Should().Be(colors[Tokens.Accent900]);
        screen.Fg(6, 0).Should().Be(colors[Tokens.OkFg], "to the last letter");
        screen.Bg(7, 0).Should().NotBe(colors[Tokens.Accent900], "and no further");
    }

    /// <summary>A letter with a combining mark (e + U+0301, a decomposed é) takes one cell, and the columns after it
    /// don't move. Consolonia drops the mark before the frame reaches the console (docs/consolonia-findings.md,
    /// finding 13): the cell it renders holds the plain e. So this asserts what Consolonia draws.</summary>
    [TestMethod]
    public async Task A_combining_mark_takes_no_cell_of_its_own()
    {
        await using var window = await XamlHost.OpenContent(() => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                new TextBlock { Text = "e\u0301", Foreground = Theme.Brush(Tokens.DriftedFg) },
                new TextBlock { Text = "after", Foreground = Theme.Brush(Tokens.OkFg) },
            },
        }, new object(), 20, 3);
        var colors = await Colors();

        var screen = await window.WaitFor("after");
        screen.Find("after").Should().Be((1, 0), "the letter and its mark take one cell");
        screen.Rows.First().Should().StartWith("eafter", "Consolonia renders the e without its mark (finding 13)");
        screen.Fg(0, 0).Should().Be(colors[Tokens.DriftedFg]);
        screen.Fg(1, 0).Should().Be(colors[Tokens.OkFg]);
    }

    /// <summary>The harness keeps a cell's whole text: given a frame whose cell holds a letter and its combining mark
    /// (as Consolonia would send one, if it kept the mark), the mark stays in the text, and the columns stay cells.
    /// Emoji presentation selectors (U+FE0F, which Consolonia appends to 🐚) read as the glyph alone.</summary>
    [TestMethod]
    public void A_frame_keeps_a_combining_mark_with_its_letter()
    {
        var buffer = new PixelBuffer(10, 1);
        var cells = new (string Text, ushort Width)[] { ("e\u0301", 1), ("🐚\uFE0F", 2), ("x", 1) };
        ushort x = 0;
        foreach (var (text, width) in cells)
        {
            buffer[x, 0] = new Pixel(new PixelForeground(new Symbol(text, (byte)width), Avalonia.Media.Colors.White, null, null, null),
                new PixelBackground(Avalonia.Media.Colors.Black), default);
            x += width;
        }

        var screen = Screen.From(buffer);

        screen.Find("e\u0301🐚x").Should().Be((0, 0), "the mark kept with its letter, the selector dropped");
        screen.Find("🐚").Should().Be((1, 0));
        screen.Find("x").Should().Be((3, 0), "the emoji takes cells 1 and 2");
        screen.Row(0).Length.Should().Be(10, "one character per cell");
    }

    /// <summary>Consolonia's platform binds a 30 FPS <see cref="SleepLoopRenderTimer"/> (33 ms per frame), which
    /// pushed the TUI test suite well past the one-minute rule. <see cref="XamlHost"/> replaces it with an immediate
    /// wakeup-driven timer and binds the render loop to it so frames render on demand.</summary>
    [TestMethod]
    public async Task XamlHost_uses_an_immediate_render_timer_instead_of_consolonias_30fps_sleep_loop()
    {
        TextBlock text = null!;
        await using var window = await XamlHost.OpenContent(() =>
        {
            text = new TextBlock { Text = "tick" };
            return text;
        }, new object(), 20, 3);
        await window.WaitFor("tick");

        var timer = await XamlHost.Ui(() => AvaloniaLocator.Current.GetRequiredService<IRenderTimer>());
        var immediate = timer.Should().BeOfType<ImmediateRenderTimer>().Subject;
        timer.Should().NotBeOfType<SleepLoopRenderTimer>();

        var ticksBefore = immediate.Ticks;
        await XamlHost.Ui(() => text.Text = "tock");
        await window.WaitFor("tock");

        immediate.Ticks.Should().BeGreaterThan(ticksBefore,
            "the compositor's render loop must actually be driven by ImmediateRenderTimer when frames are drawn");
    }

    /// <summary><see cref="TestConsole.WaitForFrameAfterAsync"/> wakes as soon as <see cref="TestConsole.EndUpdate"/>
    /// records a new frame, so <see cref="XamlHost.OpenWindow.WaitFor"/> doesn't sleep through a polling interval.</summary>
    [TestMethod]
    public async Task TestConsole_signals_waiters_immediately_when_a_frame_finishes()
    {
        var console = new TestConsole(10, 2);
        var (_, v0) = console.LatestWithVersion;
        var waiting = console.WaitForFrameAfterAsync(v0, CancellationToken.None);
        waiting.IsCompleted.Should().BeFalse();

        console.EndUpdate(new PixelBuffer(10, 2));
        await waiting.WaitAsync(TimeSpan.FromSeconds(1));

        var (screen, v1) = console.LatestWithVersion;
        screen.Should().NotBeNull();
        v1.Should().BeGreaterThan(v0);
        console.WaitForFrameAfterAsync(v0, CancellationToken.None).IsCompleted.Should().BeTrue();
    }

    /// <summary><see cref="ShellWindow"/> and <see cref="StatusLayouts"/> instantiate inactive views on first display
    /// rather than constructing every screen and layout up front on every open.</summary>
    [TestMethod]
    public async Task ShellWindow_defers_inactive_views_until_first_display()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() =>
        {
            window.Window.GetVisualDescendants().OfType<WideStatusView>().Should().ContainSingle();
            window.Window.GetVisualDescendants().OfType<NarrowStatusView>().Should().BeEmpty();
            window.Window.GetVisualDescendants().OfType<BoardView>().Should().BeEmpty();
            window.Window.GetVisualDescendants().OfType<SpecView>().Should().BeEmpty();
            window.Window.GetVisualDescendants().OfType<LogView>().Should().BeEmpty();
            window.Window.GetVisualDescendants().OfType<SettingsView>().Should().BeEmpty();
            window.Window.GetVisualDescendants().OfType<CleanupView>().Should().BeEmpty();
            window.Window.GetVisualDescendants().OfType<GuideView>().Should().BeEmpty();
            window.Window.GetVisualDescendants().OfType<AddItemView>().Should().BeEmpty();
        });

        await XamlHost.Ui(() => window.Console.Type('v'));
        await window.WaitFor(_ => shell.Board, "board view");
        await XamlHost.Ui(() => window.Window.GetVisualDescendants().OfType<BoardView>().Should().ContainSingle());

        await XamlHost.Ui(() => window.Console.Type('L'));
        await window.WaitFor(_ => shell.View == ShellView.Log, "log view");
        await XamlHost.Ui(() => window.Window.GetVisualDescendants().OfType<LogView>().Should().ContainSingle());
    }
}
