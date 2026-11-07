using Avalonia.Input;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml.Board;

/// <summary>
/// What <see cref="XamlCoverage"/> says the XAML draws, and the screens that came into it only once the narrow,
/// compact and board layouts joined the overlays, Settings and the Log: the Log at every width and under the
/// board, and the compact layout's full-screen detail in the whole window.
/// </summary>
[TestClass]
public sealed class ScreenCoverageTests
{
    /// <summary>Every screen and overlay is XAML but one: Settings below 120 columns (no Sections pane, the help
    /// under the form), which no hunt has built. WideStatusViewTests' fallback test draws that one.</summary>
    [TestMethod]
    public async Task Xaml_covers_every_view_layout_and_overlay_but_narrow_settings()
    {
        var (shell, _) = await Build();
        foreach (var view in Enum.GetValues<ShellView>())
        {
            foreach (var columns in new[] { 156, 80, 50 })
            {
                foreach (var board in new[] { false, true })
                {
                    shell.Resize(columns, 30);
                    shell.View = view;
                    shell.Board = board && shell.Layout != LayoutMode.Compact;
                    var expected = !(view == ShellView.Settings && shell.Layout != LayoutMode.Wide);
                    XamlCoverage.CoversScreen(shell).Should().Be(expected, $"{view} at {columns} columns, board {shell.Board}");
                }
            }
        }

        Enum.GetValues<Overlay>().Should().OnlyContain(o => XamlCoverage.CoversOverlay(o), "every overlay is built");
    }

    [TestMethod]
    public async Task The_log_matches_the_renderer_narrow_compact_and_under_the_board()
    {
        var (shell, _) = await Build();
        await XamlHost.Ui(() =>
        {
            for (var i = 1; i <= 40; i++)
            {
                shell.Status.Log.Append(i % 7 == 0 ? $"error: run {i} failed" : $"line {i} {new string('x', i * 2)}");
            }
        });
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow screen");
        var renderer = new ScreenRenderer();

        await XamlHost.Ui(() => window.Console.Type('L'));
        await window.WaitFor(_ => shell.View == ShellView.Log, "L to open the Log");
        await window.WaitFor("Log · ");
        await MatchesRenderer(window, shell, renderer, "on the narrow Log");

        await window.Resize(50, 20);
        await MatchesRenderer(window, shell, renderer, "on the compact Log");

        // The board stays on behind the Log: the renderer then draws the tab bar, and the board's key hints.
        await window.Resize(156, 42);
        await XamlHost.Ui(() => shell.Board = true);
        await window.WaitFor("h/l column");
        await MatchesRenderer(window, shell, renderer, "on the Log with the board on");
    }

    /// <summary>Enter on an item in the compact layout opens its detail full screen (design: below 60 columns),
    /// over the compact tab bar and status bar, all in XAML.</summary>
    [TestMethod]
    public async Task Compact_enter_opens_the_full_screen_detail_in_the_window()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 50, rows: 20);
        await window.WaitFor(s => s.Width == 50 && s.Find("? keys") is not null, "the compact screen");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Detail, "Enter to open the detail");
        XamlCoverage.Covers(shell).Should().BeTrue();
        await MatchesRenderer(window, shell, new ScreenRenderer(), "with the compact detail open");
    }
}
