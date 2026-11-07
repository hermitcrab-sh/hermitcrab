using Avalonia.Input;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The Log (<c>L</c>) as the XAML view draws it, against the renderer: the empty Log, following new output, and
/// scrolling back with j/k, g and G, the offset clamped to what there is as the renderer clamps it.
/// </summary>
[TestClass]
public sealed class LogViewTests
{
    /// <summary>The body holds 36 lines at 156×42: the pane from row 2 to row 39, less its frame.</summary>
    private const int Shown = 36;

    private static async Task<ShellViewModel> Build()
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""));
        await rig.Status.CheckAsync();
        rig.Status.Log.Lines.Clear();   // whatever the check logged; each test writes its own
        return new ShellViewModel(rig.Status, () => { });
    }

    /// <summary>Every kind of line the renderer colours: a rule, errors and warnings, a diff, plain output, and
    /// lines too long for the pane (a context line is cut, an added one ends in …).</summary>
    private static IEnumerable<string> Lines(int count) => Enumerable.Range(1, count).Select(i => (i % 9) switch
    {
        0 => $"── chezmoi apply · run {i} ──",
        1 => $"error: run {i} failed",
        2 => $"Warning: run {i} skipped a file",
        3 => $"--- a/.zshrc {i}",
        4 => $"@@ -{i},2 +{i},2 @@",
        5 => $"-alias ll=\"ls -la\" {i}",
        6 => $"+alias ll=\"eza -la --git\" {i} {new string('x', 200)}",
        7 => $" context {i} {new string('y', 200)}",
        _ => $"line {i}",
    });

    private static Task Append(ShellViewModel shell, IEnumerable<string> lines) => XamlHost.Ui(() =>
    {
        foreach (var line in lines)
        {
            shell.Status.Log.Append(line);
        }
    });

    private static Task Matches(XamlHost.OpenWindow window, ShellViewModel shell, string when)
        => MatchesRenderer(window, shell, new ScreenRenderer(), when);

    [TestMethod]
    public async Task The_empty_log_says_what_will_print_there()
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type('L'));
        var screen = await window.WaitFor("Nothing yet. Fixes and dry runs print here.");

        shell.View.Should().Be(ShellView.Log);
        screen.Find("┌─ Log · 0 lines ─").Should().NotBeNull();
        screen.Row(2).TrimEnd().Should().EndWith(" j/k scroll · G end · esc back ─┐");
        await Matches(window, shell, "with nothing logged");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.View == ShellView.Status, "esc to go back to Status");
        await window.WaitFor("[3] Items · 6");
    }

    [TestMethod]
    public async Task The_log_follows_new_output_at_the_bottom()
    {
        var shell = await Build();
        await Append(shell, ["the first line"]);
        await using var window = await XamlHost.Open(shell);
        await XamlHost.Ui(() => window.Console.Type('L'));

        await window.WaitFor("Log · 1 line ");
        await Matches(window, shell, "with one line");

        await Append(shell, Lines(60));
        var screen = await window.WaitFor("Log · 61 lines");
        screen.Find("the first line").Should().BeNull("it has scrolled off the top");
        screen.Find("line 53").Should().NotBeNull();
        await Matches(window, shell, "with more lines than fit");

        await Append(shell, Lines(70).Skip(60));
        await window.WaitFor("Log · 71 lines");
        shell.LogScroll.Should().Be(0, "following the end");
        await Matches(window, shell, "after more output, still at the end");
    }

    [TestMethod]
    public async Task J_k_g_and_G_scroll_the_log_and_the_offset_is_clamped()
    {
        var shell = await Build();
        await Append(shell, Lines(80));
        await using var window = await XamlHost.Open(shell);
        await XamlHost.Ui(() => window.Console.Type('L'));
        await window.WaitFor("Log · 80 lines");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Type('k');
            window.Console.Type('k');
        });
        await window.WaitFor(_ => shell.LogScroll == 3, "three k");
        await Matches(window, shell, "three lines up from the end");

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.LogScroll == 2, "j");
        await Matches(window, shell, "after j");

        // g asks for the top; the view clamps it to the first full screen and writes that back, so one j moves.
        await XamlHost.Ui(() => window.Console.Type('g'));
        await window.WaitFor(_ => shell.LogScroll == 80 - Shown, "g, clamped to the first screenful");
        var top = await window.WaitFor("error: run 1 failed");
        top.Find("line 80").Should().BeNull();
        await Matches(window, shell, "at the top");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.LogScroll == 80 - Shown - 1, "j to move at once from the clamped top");

        await XamlHost.Ui(() => window.Console.Type('G'));
        await window.WaitFor(_ => shell.LogScroll == 0, "G back to the end");
        await Matches(window, shell, "back at the end");
    }

    /// <summary>The overlays are drawn over the Log too, as the renderer draws them.</summary>
    [TestMethod]
    public async Task Help_opens_over_the_log()
    {
        var shell = await Build();
        await Append(shell, Lines(20));
        await using var window = await XamlHost.Open(shell);
        await XamlHost.Ui(() => window.Console.Type('L'));
        await window.WaitFor("Log · 20 lines");

        await XamlHost.Ui(() => window.Console.Type('?'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Help, "? over the Log");
        await Matches(window, shell, "with help over the Log");
    }
}
