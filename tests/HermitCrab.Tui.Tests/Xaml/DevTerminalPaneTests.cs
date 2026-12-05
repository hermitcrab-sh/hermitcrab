using Avalonia.Input;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Spike: the developer-only terminal pane, a real command in a pseudo-terminal (Porta.Pty) drawn from
/// XTerm.NET's buffer by Consolonia, in the real window. Its output and colours, typing and ↵ reaching a program
/// that reads the terminal, Ctrl+C reaching it as SIGINT, a resize reaching it, and its exit code shown.
/// </summary>
[TestClass]
public sealed class DevTerminalPaneTests
{
    private static async Task<XamlHost.OpenWindow> Open(ushort columns = 100, ushort rows = 24)
    {
        var rig = StatusRig.Build();
        return await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), columns, rows);
    }

    private static Task Run(XamlHost.OpenWindow window, string script) =>
        XamlHost.Ui(() => ((ShellWindow)window.Window).RunInPaneAsync("probe", "/bin/sh", ["-c", script])).Unwrap();

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_commands_output_is_drawn_in_the_themes_colours_and_its_exit_code_shown()
    {
        await using var window = await Open();
        await Run(window, @"printf 'plain \033[31mred\033[0m \033[38;2;120;210;140mrgb\033[0m \033[34mblue\033[0m \033[95mpink\033[0m \033[1;34mbold\033[0m \033[38;5;21mcube\033[0m\n'; exit 3");

        var screen = await window.WaitFor("exited 3");
        var colors = await Colors();
        var line = screen.Find("plain red rgb blue pink bold cube") ?? throw new AssertFailedException(screen.Dump());
        screen.Fg(line.X, line.Y).Should().Be(colors[Tokens.Text]);
        screen.Fg(line.X + 6, line.Y).Should().Be(colors[Tokens.Ansi1], "ANSI red is the theme's Hc.Ansi1");
        screen.Fg(line.X + 10, line.Y).Should().Be(colors[Tokens.Ansi2], "an RGB colour is drawn as the nearest ANSI token");
        screen.Fg(line.X + 14, line.Y).Should().Be(colors[Tokens.Ansi4], "ANSI blue is Hc.Ansi4");
        screen.Fg(line.X + 19, line.Y).Should().Be(colors[Tokens.Ansi13], "SGR 95 is bright magenta, Hc.Ansi13");
        screen.Fg(line.X + 24, line.Y).Should().Be(colors[Tokens.Ansi12], "bold brightens blue to Hc.Ansi12, as xterm does");
        screen.Fg(line.X + 29, line.Y).Should().Be(colors[Tokens.Ansi4], "256-colour 21 (pure blue) is drawn as the nearest token, the blue");
        screen.Find("probe").Should().NotBeNull("the pane is titled with the command");
    }

    /// <summary>The theme's ANSI palette is a real one: 16 different colours, a blue and a magenta of its own rather than
    /// the accent, and each bright colour lighter than its normal one.</summary>
    [TestMethod]
    public void The_theme_has_sixteen_distinct_ansi_colours_with_its_own_blue_and_magenta_and_lighter_brights()
    {
        var ansi = Tokens.Ansi.Select(t => ThemeColors.Of(t) ?? throw new AssertFailedException($"{t} isn't in the theme")).ToList();

        ansi.Should().OnlyHaveUniqueItems();
        ansi[4].Should().NotBe(ThemeColors.Of(Tokens.Accent)!.Value, "blue is its own, not the accent");
        ansi[5].Should().NotBe(ThemeColors.Of(Tokens.Accent)!.Value);
        ansi[4].B.Should().BeGreaterThan(ansi[4].R, "blue is blue").And.BeGreaterThan(ansi[4].G);
        ansi[5].R.Should().BeGreaterThan(ansi[5].G, "magenta has more red and blue than green");
        ansi[5].B.Should().BeGreaterThan(ansi[5].G);
        static int Light((byte R, byte G, byte B) c) => c.R * 299 + c.G * 587 + c.B * 114;
        for (var i = 0; i < 8; i++)
        {
            Light(ansi[i + 8]).Should().BeGreaterThan(Light(ansi[i]), $"bright {i} is lighter than {i}");
        }
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Typing_and_enter_reach_a_program_reading_the_terminal_and_esc_closes_once_it_exits()
    {
        await using var window = await Open();
        await Run(window, "printf 'Password: '; stty -echo; read secret; stty echo; echo; echo \"got [$secret]\"");
        await window.WaitFor("Password:");

        await XamlHost.Ui(() =>
        {
            foreach (var c in "hunter2")
            {
                window.Console.Type(c);
            }

            window.Console.Press(Key.Enter);
        });

        var screen = await window.WaitFor("exited 0");
        screen.Find("got [hunter2]").Should().NotBeNull(screen.Dump());
        screen.Find("Password: hunter2").Should().BeNull("echo was off, as sudo turns it off");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor(s => s.Find("got [hunter2]") is null, "the pane to close");
    }

    /// <summary>A paste arrives as one text input with no keys behind it, and `[` then a letter in one burst looks like a
    /// leaked escape sequence to the shell's filter, which would drop both: in the pane, both reach the program.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_paste_and_a_bracket_typed_with_a_letter_reach_the_program()
    {
        await using var window = await Open();
        await Run(window, "read a; read b; echo \"got [$a] [$b]\"");
        await window.WaitFor("running");

        await XamlHost.Ui(() =>
        {
            window.Console.Paste("pasted words");
            window.Console.Press(Key.Enter);
            foreach (var c in "[a]")
            {
                window.Console.Type(c);
            }

            window.Console.Press(Key.Enter);
        });

        var screen = await window.WaitFor("exited 0");
        screen.Find("got [pasted words] [[a]]").Should().NotBeNull(screen.Dump());
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Ctrl_c_reaches_the_program_as_an_interrupt()
    {
        await using var window = await Open();
        await Run(window, "trap 'echo caught; exit 7' INT; echo ready; while :; do sleep 0.1; done");
        await window.WaitFor("ready");

        await XamlHost.Ui(() => window.Console.Press(Key.C, '\0', RawInputModifiers.Control));

        var screen = await window.WaitFor("exited 7");
        screen.Find("caught").Should().NotBeNull(screen.Dump());
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_resize_reaches_the_program()
    {
        await using var window = await Open(100, 24);
        await Run(window, "echo \"before $(stty size)\"; read x; echo \"after $(stty size)\"");
        var before = await window.WaitFor("before ");

        await window.Resize(80, 30);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));

        var screen = await window.WaitFor("exited 0");
        var sizeBefore = Words(before, "before ");
        var sizeAfter = Words(screen, "after ");
        sizeAfter.Should().NotBe(sizeBefore, screen.Dump());
        // The pty is the cells inside the pane: less the header, command and status rows (3), the pane's top margin
        // (1) and its frame (2) down; less the frame (2) and the surface's margin (2) across.
        sizeAfter.Should().Be($"{30 - 6} {80 - 4}", screen.Dump());
    }

    private static string Words(Screen screen, string label)
    {
        var at = screen.Find(label) ?? throw new AssertFailedException(screen.Dump());
        return screen.Row(at.Y)[(at.X + label.Length)..].Split('│')[0].Trim();
    }
}
