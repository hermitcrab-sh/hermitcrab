using Avalonia.Input;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Settings (<c>,</c>, design S1) as the XAML view draws it, against the renderer: while the backends are probed,
/// the table with its found / not found / not used marks, toggling a checkbox, and editing the Spec repo field,
/// kept with ↵ and thrown away with esc.
/// </summary>
[TestClass]
public sealed class SettingsViewTests
{
    private static readonly IReadOnlyList<BackendStatus> Found =
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, null, "not on PATH"),
        new("winget", false, null, "not used on macOS"),
    ];

    private sealed record Rig(ShellViewModel Shell, HermitCrabPreferences Prefs, TaskCompletionSource<IReadOnlyList<BackendStatus>> Probe);

    /// <summary>The six-item machine with Settings on it. Its probe answers when the test completes it.</summary>
    private static async Task<Rig> Build()
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""));
        await rig.Status.CheckAsync();
        var prefs = new HermitCrabPreferences();
        var probe = new TaskCompletionSource<IReadOnlyList<BackendStatus>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(prefs, Path.Combine(home, "Library", "Application Support", "HermitCrab", "preferences.json"),
                rig.Status, _ => probe.Task),
        };
        return new Rig(shell, prefs, probe);
    }

    private static Task Matches(XamlHost.OpenWindow window, ShellViewModel shell, string when)
        => MatchesRenderer(window, shell, new ScreenRenderer(), when);

    private static async Task<XamlHost.OpenWindow> OpenSettings(Rig rig, bool probed = true)
    {
        var window = await XamlHost.Open(rig.Shell);
        await window.WaitFor("checked 0s ago");
        await XamlHost.Ui(() => window.Console.Type(','));
        await window.WaitFor(_ => rig.Shell.View == ShellView.Settings, "`,` to open Settings");
        if (probed)
        {
            rig.Probe.SetResult(Found);
            await window.WaitFor("NAME");
        }

        return window;
    }

    [TestMethod]
    public async Task While_the_backends_are_probed_the_form_says_so()
    {
        var rig = await Build();
        await using var window = await OpenSettings(rig, probed: false);

        var screen = await window.WaitFor("Looking for chezmoi, brew and winget…");
        screen.Find("NAME").Should().BeNull();
        await Matches(window, rig.Shell, "while probing");

        rig.Probe.SetResult(Found);
        await window.WaitFor("NAME");
        await Matches(window, rig.Shell, "once the backends are found");
    }

    [TestMethod]
    public async Task The_screen_has_sections_the_backends_table_toggles_the_field_and_help()
    {
        var rig = await Build();
        await using var window = await OpenSettings(rig);
        var screen = await window.Settled();
        var colors = await Colors();

        Row(screen, "┌─ Sections").Should().Contain("┌─ General ─").And.Contain(" writes ~/Library/Application Support/HermitCrab/pref… ─┐", "cut to the room the form leaves");
        Row(screen, "› General").Should().NotBeNull();
        Row(screen, "chezmoi    2.73.3").Should().MatchRegex(@"✓  chezmoi +2\.73\.3 +/opt/homebrew/bin/chezmoi");
        var (fx, fy) = At(screen, "✓  chezmoi");
        screen.Fg(fx, fy).Should().Be(colors[Tokens.OkFg], "found is green");
        var (nx, ny) = At(screen, "✗  brew");
        screen.Fg(nx, ny).Should().Be(colors[Tokens.MissingFg], "not found is rose");
        var (ux, uy) = At(screen, "–  winget");
        screen.Fg(ux, uy).Should().Be(colors[Tokens.Neutral600], "not used here is dim");
        var check = At(screen, "[x] Run all checks on launch");
        screen.Fg(check.X, check.Y).Should().Be(colors[Tokens.OkFg]);
        screen.Bg(check.X + 4, check.Y).Should().Be(colors[Tokens.Accent900], "it's the selected row");
        Row(screen, "Spec repo").Should().NotBeNull();
        Row(screen, "where `chezmoi source-path` says").Should().NotBeNull("the field's placeholder while it's empty");
        Row(screen, "┌─ Run all checks on launch").Should().NotBeNull("the help pane is titled with the row");
        screen.Row(41).Should().StartWith(" SETTINGS   saved as you go");
        screen.Row(41).TrimEnd().Should().EndWith("j/k move · ␣ toggle · ↵ edit · esc back");

        await Matches(window, rig.Shell, "on opening");
    }

    [TestMethod]
    public async Task Moving_onto_a_backend_shows_its_version_and_path_in_the_help()
    {
        var rig = await Build();
        await using var window = await OpenSettings(rig);

        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Type('k');
            window.Console.Type('k');
        });
        await window.WaitFor(_ => rig.Shell.Settings!.SelectedIndex == 0, "k to the first backend");
        await window.WaitFor("┌─ Backends ─");
        await Matches(window, rig.Shell, "on chezmoi");

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => rig.Shell.Settings!.SelectedIndex == 1, "j to brew");
        await Matches(window, rig.Shell, "on brew, which wasn't found");
    }

    [TestMethod]
    public async Task Space_toggles_a_setting_and_saves_it()
    {
        var rig = await Build();
        await using var window = await OpenSettings(rig);

        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("[ ] Run all checks on launch");
        rig.Prefs.Status.CheckOnLaunch.Should().BeFalse();
        await Matches(window, rig.Shell, "after turning Run all checks on launch off");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Type('j');
            window.Console.Press(Key.Space, ' ');
        });
        await window.WaitFor("[x] Show ok items expanded");
        rig.Prefs.Status.ShowOkExpanded.Should().BeTrue();
        await Matches(window, rig.Shell, "after turning Show ok items expanded on");
    }

    [TestMethod]
    public async Task Enter_edits_the_spec_repo_and_enter_again_keeps_it()
    {
        var rig = await Build();
        await using var window = await OpenSettings(rig);
        await MoveToSpecRepo(window, rig);
        await Matches(window, rig.Shell, "on the Spec repo field");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "", "↵ to start editing");
        await Matches(window, rig.Shell, "editing, empty, with the caret");

        await XamlHost.Ui(() =>
        {
            foreach (var c in "~/dotfilesx")
            {
                window.Console.Type(c);
            }

            window.Console.Press(Key.Back, '\b');
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "~/dotfiles", "typing and a backspace");
        await window.WaitFor("~/dotfiles");
        await Matches(window, rig.Shell, "with ~/dotfiles typed");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => rig.Shell.Settings!.Editing is null, "↵ to keep it");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dotfiles");
        await window.WaitFor("Saved. The spec repo takes effect the next time HermitCrab starts.");
        await Matches(window, rig.Shell, "after keeping the edit");
    }

    [TestMethod]
    public async Task Esc_throws_an_edit_away()
    {
        var rig = await Build();
        rig.Prefs.Status.SpecRepo = "~/dotfiles";
        await using var window = await OpenSettings(rig);
        await MoveToSpecRepo(window, rig);

        await XamlHost.Ui(() =>
        {
            window.Console.Press(Key.Enter, '\r');
            window.Console.Type('x');
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "~/dotfilesx", "editing");
        await Matches(window, rig.Shell, "editing the saved value");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        // Escape is held back by LeakedEscapeFilter until the next tick, as in a terminal.
        await window.WaitFor(_ => rig.Shell.Settings!.Editing is null, "esc to throw the edit away");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dotfiles");
        rig.Shell.View.Should().Be(ShellView.Settings, "esc ends the edit, not the screen");
        await Matches(window, rig.Shell, "after esc");
    }

    /// <summary>The overlays are drawn over Settings too, as the renderer draws them.</summary>
    [TestMethod]
    public async Task The_palette_opens_over_settings()
    {
        var rig = await Build();
        await using var window = await OpenSettings(rig);

        await XamlHost.Ui(() => window.Console.Press(Key.P, '\0', RawInputModifiers.Control));
        await window.WaitFor(_ => rig.Shell.Overlay == Overlay.Palette, "^p over Settings");
        await Matches(window, rig.Shell, "with the palette over Settings");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => rig.Shell.Overlay == Overlay.None, "esc to close the palette");
        rig.Shell.View.Should().Be(ShellView.Settings);
        await Matches(window, rig.Shell, "back on Settings");
    }

    private static async Task MoveToSpecRepo(XamlHost.OpenWindow window, Rig rig)
    {
        await XamlHost.Ui(() =>
        {
            for (var i = 0; i < 3; i++)
            {
                window.Console.Type('j');
            }
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Kind == SettingKind.Text, "j to the Spec repo field");
        await window.WaitFor("┌─ Spec repo ─");
    }

    private static string Row(Screen screen, string containing) => screen.Rows.Single(r => r.Contains(containing, StringComparison.Ordinal));

}
