using Avalonia.Input;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Pty;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Where installs, uninstalls, undos and setup run (<see cref="TerminalWork"/>): in the terminal pane, which runs the
/// request through a command and reads back what it found once the person closes the pane; or handed over to the plain
/// terminal, for the editor, when the pane is turned off, and when the pseudo-terminal won't start. The command is a stand-in
/// here (a test host isn't hermitcrab): it shows the request it was given and writes a result as
/// <c>hermitcrab --run-in-pane</c> does.
/// </summary>
[TestClass]
public sealed class TerminalWorkTests
{
    private static readonly UninstallPlan Plan = new("ripgrep", "Homebrew formula ripgrep 14.1.1",
        [new UninstallCommand("brew", ["uninstall", "--formula", "ripgrep"])], []);

    private static readonly EditRequest Edit = new("/repo/hermitcrab.yaml", "hermitcrab.yaml", new EditorChoice("vi", "$EDITOR"));

    [TestMethod]
    [DataRow("uninstall", false, TerminalPlace.Pane)]
    [DataRow("setup", false, TerminalPlace.Pane)]
    [DataRow("fix", false, TerminalPlace.Pane)]
    [DataRow("edit", false, TerminalPlace.Handoff)]
    [DataRow("1password", false, TerminalPlace.Handoff)]
    [DataRow("uninstall", true, TerminalPlace.Handoff)]
    [DataRow("fix", true, TerminalPlace.Handoff)]
    public void The_editor_and_1password_use_the_parent_terminal_even_with_the_pane_on(string kind, bool off, TerminalPlace place)
    {
        TerminalRoute.For(Request(kind), off).Should().Be(place);
    }

    private static HandoffRequest Request(string kind) => kind switch
    {
        "uninstall" => new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true),
        "setup" => new HandoffRequest(SetupSource: "/repo"),
        "fix" => new HandoffRequest(Fix: new HandoffFix("/repo", ["ripgrep"])),
        "edit" => new HandoffRequest(Edit: Edit),
        "1password" => new HandoffRequest(OnePasswordSetup: true),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static Task<XamlHost.OpenWindow> Open() => XamlHost.OpenTerminal();

    private sealed class Recorded
    {
        public List<(string Text, MessageTone Tone)> Messages { get; } = [];

        public List<HandoffRequest> HandedOver { get; } = [];

        public TaskCompletionSource<(HandoffRequest Request, TuiStart? Start, int? Code)> Finished { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<(string Request, string Result)> Commands { get; } = [];
    }

    /// <summary>A TerminalWork on the window's own pane, with a stand-in command running <paramref name="script"/>, given
    /// the request file as $1 and the result file as $2.</summary>
    private static Task<(TerminalWork Work, Recorded Recorded)> Work(XamlHost.OpenWindow window, string script, bool paneOff = false) =>
        XamlHost.Ui(() =>
        {
            var recorded = new Recorded();
            var pane = XamlHost.Pane(window);
            var work = new TerminalWork(pane, recorded.HandedOver.Add, (request, start, code) =>
            {
                recorded.Finished.SetResult((request, start, code));
                return Task.CompletedTask;
            }, (text, tone) => recorded.Messages.Add((text, tone)))
            {
                PaneTurnedOff = () => paneOff,
                Command = (request, result) =>
                {
                    recorded.Commands.Add((request, result));
                    return ("/bin/sh", ["-c", script, "stand-in", request, result]);
                },
            };
            return (work, recorded);
        });

    private static Task<TerminalPlace> Run(TerminalWork work, HandoffRequest request, string title) =>
        XamlHost.Ui(() => work.RunAsync(request, title)).Unwrap();

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_request_runs_in_the_pane_and_what_it_found_comes_back_once_the_person_closes_it()
    {
        await using var window = await Open();
        var (work, recorded) = await Work(window, """
            printf 'mode %s · ' "$(stat -c %a "$1" 2>/dev/null || stat -f %Lp "$1")"
            grep -o '"ConfirmedByPerson":true' "$1"
            printf '{"Source":null,"Lead":"Uninstalled ripgrep.","OfferRemove":"ripgrep","ShowSpec":null,"OpenSettings":false}' > "$2"
            """);

        (await Run(work, new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true), "Uninstall ripgrep")).Should().Be(TerminalPlace.Pane);

        var screen = await window.WaitFor("exited 0");
        screen.Find("Uninstall ripgrep").Should().NotBeNull("the pane is titled with what runs");
        screen.Find("mode 600 · \"ConfirmedByPerson\":true").Should().NotBeNull(screen.Dump());
        recorded.Finished.Task.IsCompleted.Should().BeFalse("the output stays until the person closes the pane");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var (request, start, code) = await recorded.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        request.Uninstall.Should().Be(Plan);
        start.Should().Be(new TuiStart(null, "Uninstalled ripgrep.", OfferRemove: "ripgrep"));
        code.Should().Be(0);
        recorded.HandedOver.Should().BeEmpty();
        Directory.Exists(Path.GetDirectoryName(recorded.Commands.Single().Request)).Should().BeFalse("the request's folder is removed");
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_command_that_fails_shows_its_exit_code_and_the_TUI_gets_it_with_no_result()
    {
        await using var window = await Open();
        var (work, recorded) = await Work(window, "echo 'brew: no such formula'; exit 4");

        await Run(work, new HandoffRequest(SetupSource: "/repo"), "Set up this machine");

        var screen = await window.WaitFor("exited 4");
        screen.Find("brew: no such formula").Should().NotBeNull("the output stays on screen");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        var (_, start, code) = await recorded.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        start.Should().BeNull();
        code.Should().Be(4);
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task When_the_pseudo_terminal_wont_start_the_request_is_handed_over()
    {
        await using var window = await Open();
        var (work, recorded) = await Work(window, "exit 0");
        var start = TerminalPane.Start;
        TerminalPane.Start = (_, _, _, _) => throw new DllNotFoundException("Unable to load shared library 'libporta_pty'");
        try
        {
            var request = new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true);

            (await Run(work, request, "Uninstall ripgrep")).Should().Be(TerminalPlace.Handoff);

            recorded.HandedOver.Should().Equal(request with { PaneDidntStart = true });
            (await XamlHost.Ui(() => XamlHost.Pane(window).IsVisible)).Should().BeFalse();
            Directory.Exists(Path.GetDirectoryName(recorded.Commands.Single().Request)).Should().BeFalse();
        }
        finally
        {
            TerminalPane.Start = start;
        }
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task The_editor_and_a_turned_off_pane_hand_over_without_starting_anything()
    {
        await using var window = await Open();
        var (on, onRecorded) = await Work(window, "exit 0");
        var (off, offRecorded) = await Work(window, "exit 0", paneOff: true);
        var uninstall = new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true);

        (await Run(on, new HandoffRequest(Edit: Edit), "Edit")).Should().Be(TerminalPlace.Handoff);
        (await Run(off, uninstall, "Uninstall ripgrep")).Should().Be(TerminalPlace.Handoff);

        onRecorded.HandedOver.Should().ContainSingle(r => r.Edit != null);
        offRecorded.HandedOver.Should().Equal(uninstall);
        onRecorded.Commands.Should().BeEmpty();
        offRecorded.Commands.Should().BeEmpty();
    }

    /// <summary>The host's answers to a handoff, for reading the lead the TUI comes back with.</summary>
    private sealed class Leads : IHandoffs
    {
        public Task<string> SetUpAsync(string source) => Task.FromResult("Set up.");

        public Task<(string Lead, bool Uninstalled)> UninstallAsync(UninstallPlan plan) => Task.FromResult(($"Uninstalled {plan.ItemId}.", true));

        public Task<(string Lead, bool Undone)> UndoAsync(UndoPlan plan) => Task.FromResult(($"Undid {plan.ItemId}.", true));

        public Task<string> EditAsync(EditRequest edit) => Task.FromResult("Back from the editor.");

        public Task<string> InstallMiseAsync(string source) => Task.FromResult("mise is installed.");

        public Task<string> FixAsync(HandoffFix fix) => Task.FromResult("Fixed.");

        public Task<string> SetUpOnePasswordAsync(string? source, string? profile) => Task.FromResult("1Password CLI is ready.");

        public Task<string> SignInToGitHubAsync(bool forClone = false) => Task.FromResult("Signed in to GitHub as tester.");
    }

    /// <summary>When the pane can't start, the work runs in the plain terminal, and the status line says so first when the
    /// TUI is back. The editor and the off switch hand over on purpose, and say nothing of the kind.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Only_a_pane_that_couldnt_start_says_so_when_the_TUI_is_back()
    {
        await using var window = await Open();
        var (on, onRecorded) = await Work(window, "exit 0");
        var (off, offRecorded) = await Work(window, "exit 0", paneOff: true);
        var uninstall = new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true);
        var start = TerminalPane.Start;
        TerminalPane.Start = (_, _, _, _) => throw new DllNotFoundException("Unable to load shared library 'libporta_pty'");
        try
        {
            await Run(on, uninstall, "Uninstall ripgrep");
        }
        finally
        {
            TerminalPane.Start = start;
        }

        await Run(on, new HandoffRequest(Edit: Edit), "Edit");
        await Run(off, uninstall, "Uninstall ripgrep");

        var host = new HandoffLoop((_, _) => Task.FromResult(0), new Leads(), TextWriter.Null);
        var failed = await host.HandOverAsync(null, onRecorded.HandedOver[0]);
        var editor = await host.HandOverAsync(null, onRecorded.HandedOver[1]);
        var turnedOff = await host.HandOverAsync(null, offRecorded.HandedOver.Single());

        failed.Lead.Should().Be("The pane couldn't start, so this ran in the terminal. Uninstalled ripgrep.");
        failed.OfferRemove.Should().Be("ripgrep", "the rest of what the TUI comes back with is unchanged");
        HandoffLoop.PaneDidntStartNote.Length.Should().BeLessThan(80, "the note fits the status line at 80 columns");
        editor.Lead.Should().Be("Back from the editor.");
        turnedOff.Lead.Should().Be("Uninstalled ripgrep.");
    }

    [TestMethod]
    [DataRow(0, MessageTone.Ok)]
    [DataRow(4, MessageTone.Failed)]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_fix_reports_running_then_the_exit_status_and_returns_the_result_on_close(int exit, MessageTone tone)
    {
        await using var window = await Open();
        var (work, recorded) = await Work(window, exit == 0
            ? """read -r go; printf '{"Source":null,"Lead":"Installed git.","OfferRemove":null,"ShowSpec":null,"OpenSettings":false}' > "$2" """
            : "read -r go; exit 4");
        var request = new HandoffRequest(Fix: new HandoffFix("/repo", ["git"]));
        await XamlHost.Ui(() => work.RunAsync(request, "Install git", "Installing git")).Unwrap();
        await window.WaitFor("running");
        recorded.Messages.Should().ContainSingle().Which.Should().Be(("Installing git in the pane. ^] stops it.", MessageTone.Plain));

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var screen = await window.WaitFor($"exited {exit}");
        var at = XamlHost.At(screen, $"exited {exit}");
        var colors = await XamlHost.Colors();
        screen.Fg(at.X, at.Y).Should().Be(colors[exit == 0 ? Tokens.OkFg : Tokens.MissingFg]);
        var message = exit == 0 ? "Done, exit 0. ↵ or esc closes the pane." : "Failed, exit 4. ↵ or esc closes the pane.";
        recorded.Messages.Last().Should().Be((message, tone));
        recorded.Finished.Task.IsCompleted.Should().BeFalse();

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var (_, result, code) = await recorded.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        code.Should().Be(exit);
        (result?.Lead).Should().Be(exit == 0 ? "Installed git." : null);
    }

    [TestMethod]
    [DataRow(80)]
    [DataRow(56)]
    public void Terminal_status_messages_fit_even_at_compact_widths(int columns)
    {
        TerminalWork.Running("Installing git").Length.Should().BeLessThan(columns - 2);
        TerminalWork.Exited(127).Text.Length.Should().BeLessThan(columns - 2);
        TerminalWork.Exited(0).Text.Length.Should().BeLessThan(columns - 2);
    }
}
