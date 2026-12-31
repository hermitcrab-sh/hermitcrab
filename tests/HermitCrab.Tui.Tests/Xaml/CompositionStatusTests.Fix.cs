using Avalonia.Input;
using HermitCrab.Cli;
using HermitCrab.Engine;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Tests.Xaml;

public sealed partial class CompositionStatusTests
{
    private const string Dock = "settings.macos.dock-autohide";
    private const string FourRows = SavedApps + "settings: {macos: {dock-autohide: true, keyboard-repeat-delay-standard: true}}\n";
    private const string DockTarget = "Dock auto-hide → On";
    private const string DockEffect = "The Dock hides when you move the pointer away.";
    private const string TurnOn = "Turn on Dock auto-hide?";

    [TestMethod]
    [DataRow((ushort)100, (ushort)14, true)]
    [DataRow((ushort)160, (ushort)38, true)]
    [DataRow((ushort)100, (ushort)14, false)]
    public async Task Dock_fix_is_scoped_and_requires_a_separate_save_when_unpinned(ushort width, ushort height, bool pinned)
    {
        await PrepareSettingsAsync(FourRows, pinned ? FourRows : null);
        await using var window = await XamlHost.Open(() => Open(), width, height);
        var host = (ShellWindow)window.Window;
        await window.WaitFor(_ => XamlHost.Ui(() => host.Shell?.Status.Find(Dock)?.Result?.State == ItemState.Drifted &&
            !host.Shell.Status.IsChecking).Result, "Dock drift");
        await SelectFromItemsAsync(window, Dock);
        var calls = _machine.Calls.Count;
        var snapshot = _machine.Files.GetValueOrDefault(Fleet);
        await KeyPress('f');
        if (!pinned)
        {
            const string title = "Save setting instructions?";
            var save = Dialog(await window.WaitFor(title), title, "fix-save");
            save.Should().Contain("the selected fix").And.Contain("no system preferences").And.Contain("y save");
            await KeyPress('n');
            await window.WaitFor("Nothing changed.");
            _machine.Files.Should().NotContainKey(Path.Combine(_source, ProfileSettings.FileName));
            await KeyPress('f');
            await window.WaitFor(title);
            await KeyPress('y');
        }
        var box = Dialog(await window.WaitFor(DockTarget), DockTarget, "fix");
        box.Split('\n')[1].Should().StartWith("│ Check now");
        box.Should().Contain(DockEffect).And.Contain("restart briefly").And.Contain("Only if you confirm")
            .And.Contain("This reads your current setting without changing it.")
            .And.Contain("If a change is needed, the terminal asks for your approval.")
            .And.NotContain(TurnOn).And.NotContain("idle")
            .And.Contain("y check now").And.Contain("n cancel (default)").And.Contain("i details").And.Contain("s commands")
            .And.NotContain("defaults").And.NotContain("settings.").And.NotContain("dock-autohide")
            .And.NotContain("chezmoi").And.NotContain("firefox").And.NotContain("dropbox").And.NotContain("Keyboard");
        await KeyPress('i');
        var details = await window.WaitFor("i summary");
        var expanded = Dialog(details, DockTarget, "fix-details");
        expanded.Split('\n')[1].Should().StartWith("│ Check now · no changes");
        expanded.Should().Contain(DockEffect).And.Contain("restart briefly").And.Contain("Only if you confirm")
            .And.Contain("The terminal asks for approval only if a change is needed.")
            .And.Contain("After the change").And.Contain("HermitCrab checks again.")
            .And.Contain("Undo restores the first saved value")
            .And.NotContain("defaults").And.NotContain("chezmoi").And.NotContain("Expected output").And.NotContain("Keyboard");
        var heading = details.Find("Only if you confirm")!.Value;
        details.Fg(heading.X, heading.Y).Should().NotBe(details.Fg(heading.X, heading.Y + 1));
        var scripts = details.Find("s commands")!.Value;
        await XamlHost.Ui(() => window.Console.Click(scripts.X + 2, scripts.Y));
        var commands = Dialog(await window.WaitFor("s back"), DockTarget, "fix-commands");
        commands.Should().Contain("/usr/bin/defaults read com.apple.dock autohide").And.Contain("Expected output")
            .And.Contain("│ 1 ").And.Contain("Change script").And.Contain(".chezmoiscripts/");
        await XamlHost.Ui(() =>
        {
            host.Shell!.Question!.Setting!.Commands.Last().Text.Should().Contain("defaults write com.apple.dock")
                .And.Contain("killall Dock").And.Contain("undo").And.NotContain("InitialKeyRepeat")
                .And.NotContain("firefox").And.NotContain("dropbox");
            if (height == 14)
            {
                window.Console.Press(Key.PageDown);
                window.Console.Press(Key.PageDown);
                window.Console.Press(Key.PageDown);
            }
        });
        var end = await window.WaitFor("killall Dock");
        Dialog(end, DockTarget, "fix-end").Should().Contain("{{ end -}}").And.Contain("s back");
        var before = await XamlHost.Ui(() => host.Shell!.Question);
        await KeyPress('i');
        await XamlHost.Ui(() => host.Shell!.Question.Should().BeSameAs(before));
        var back = end.Find("s back")!.Value;
        await XamlHost.Ui(() => window.Console.Click(back.X + 2, back.Y));
        Dialog(await window.WaitFor("i summary"), DockTarget, "fix-back").Should().Be(expanded);
        await KeyPress('i');
        await window.WaitFor("i details");
        await KeyPress('s');
        Dialog(await window.WaitFor("s back"), DockTarget, "fix-reopen").Should().Be(commands);
        if (!pinned)
        {
            await KeyPress('n');
        }
        else if (height == 14)
        {
            await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        }
        else
        {
            await KeyPress('s');
            Dialog(await window.WaitFor("i details"), DockTarget, "fix-summary").Should().Be(box);
            await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        }
        await window.WaitFor(pinned ? "Nothing changed." : "Instructions saved. No setting changed.");
        _machine.Calls.Should().HaveCount(calls);
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(snapshot);
        _machine.Files.Should().ContainKey(Path.Combine(_source, ProfileSettings.FileName));
        await KeyPress('f');
        await window.WaitFor(DockTarget);
        Save(FourRows + "# changed");
        await KeyPress('y');
        await window.WaitFor("Save or reload");
        _machine.Calls.Should().HaveCount(calls);
    }

    [TestMethod]
    [DataRow((ushort)60)]
    [DataRow((ushort)48)]
    public async Task Dock_fix_keeps_inspection_buttons_clickable_after_narrowing(ushort width)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        await using var window = await XamlHost.Open(() => Open(), 100, 20);
        var host = (ShellWindow)window.Window;
        await window.WaitFor(_ => XamlHost.Ui(() => host.Shell?.Status.Find(Dock)?.Result?.State == ItemState.Drifted &&
            !host.Shell.Status.IsChecking).Result, "Dock drift");
        await SelectFromItemsAsync(window, Dock);
        await KeyPress('f');
        await window.WaitFor(DockTarget);
        await window.Resize(width, 20);
        foreach (var label in new[] { "i details", "s commands", "s back" })
        {
            var screen = await window.WaitFor(label);
            Dialog(screen, DockTarget, label).Should().Contain("y check now").And.Contain("n cancel (default)").And.Contain(label);
            var button = screen.Find(label)!.Value;
            await XamlHost.Ui(() => window.Console.Click(button.X + 2, button.Y));
        }
        await window.WaitFor("i summary");
        await KeyPress('n');
        await window.WaitFor("Nothing changed.");
    }

    [TestMethod]
    [DataRow("custom", "n\n")]
    [DataRow("custom", "y\n\n")]
    [DataRow("custom", "y\ny\n")]
    [DataRow("pin", "y\nn\n")]
    public async Task Custom_or_replaced_commands_need_visible_review_and_separate_terminal_consent(string kind, string answers)
    {
        var custom = kind == "custom";
        const string yaml = "settings: {macos: {dock-autohide: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}}}\n";
        const string check = "echo check-start\n#\u001b]\necho check-end";
        const string change = "echo change-start\n#\u202e\necho change-end";
        if (custom)
        {
            Put(".hermitcrab/settings/check.sh", check);
            Put(".hermitcrab/settings/change.sh", change);
            Save(yaml);
        }
        else
        {
            Save(FourRows);
            var plan = await ProfileSettings.PlanAsync(_machine, _source);
            var json = System.Text.Json.Nodes.JsonNode.Parse(plan.LockJson!)!;
            var definition = json["pins"]![0]!["definition"]!;
            definition["check"] = check;
            definition["set"] = change;
            Put(ProfileSettings.FileName, json.ToJsonString());
        }

        var applied = false;
        _machine.Expect(c => c.Arguments.Any(a => a.Contains(custom ? "check.sh" : "check-start")),
            _ => applied ? Results.Ok() : Results.Fail("drift"));
        var status = await StatusForAsync(custom ? yaml : FourRows);
        var shell = new ShellViewModel(status, () => { })
        {
            StartReviewedFix = (_, _, _) => throw new AssertFailedException("Unexpected handoff"),
        };
        var row = status.Find(Dock)!;
        status.Select(row);
        await status.CheckAsync([row]);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('y'));
        row.Result!.State.Should().Be(ItemState.Drifted);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('f'));
        var question = shell.Question!;
        question.Title.Should().Be("Review setting commands?");
        question.What.Should().Contain("trust");
        question.Setting.Should().BeNull();
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('s'));
        shell.Question.Should().BeSameAs(question);
        var review = string.Join('\n', question.Review);
        review.Should().Contain("check-end").And.Contain("change-end").And.Contain("<U+001B>").And.Contain("<U+202E>")
            .And.NotContain("InitialKeyRepeat").And.NotContain("firefox");

        var profile = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        var runtime = await ProfileProvisioning.OpenReviewedAsync(_machine, _source, profile.Review, ["dock-autohide"]);
        var item = runtime.Items.Single(i => i.Id == "dock-autohide");
        ExpectScript(item.Item.Apply!, () => applied = true, Results.Ok("Log out to finish.\nRestart the app."));
        var calls = _machine.Calls.Count;
        using var input = new StringReader(answers);
        using var output = new StringWriter();
        var declined = false;
        var result = await SettingFixCommand.RunAsync(runtime, item, input, output, () => { }, _ => { }, () => declined = true);
        var text = output.ToString();
        text.Should().Contain("trust").And.Contain("<U+001B>").And.Contain("check-end").And.NotContain(TurnOn);
        if (answers.StartsWith('n'))
        {
            _machine.Calls.Should().HaveCount(calls);
        }
        else
        {
            text.Should().Contain("<U+202E>").And.Contain("change-end").And.Contain("repeat the check");
        }
        applied.Should().Be(answers == "y\ny\n");
        if (applied)
        {
            text.Should().Contain("Log out to finish.\nRestart the app.");
        }
        result.Fixed.Should().Be(applied);
        declined.Should().Be(!applied);
        _machine.Calls.Should().NotContain(c => c.Executable == "/usr/bin/defaults");
    }

    [TestMethod]
    [DataRow("manual")]
    [DataRow("decline")]
    [DataRow("approve")]
    public async Task Windows_setting_fix_requires_its_own_approval_or_gives_manual_instructions(string scenario)
    {
        var manual = scenario == "manual";
        var choice = manual ? "windows-copilot-key: Context menu" : "long-paths: true";
        var yaml = "settings: {windows: {" + choice + "}}\n";
        _machine.Target = _machine.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        Save(yaml);
        var pins = await ProfileSettings.PlanAsync(_machine, _source);
        Put(ProfileSettings.FileName, pins.LockJson!);
        // The composer reads the local fixture. The Windows transport uses backslashes.
        _machine.WithFile(_source + "\\" + SpecLoader.FileName, yaml)
            .WithFile(_source + "\\" + ProfileSettings.FileName, pins.LockJson!);
        var profile = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        var runtime = await profile.LoadAsync(CancellationToken.None);
        var item = runtime.Items.Single();
        var applied = false;
        var declined = false;
        ItemState? verified = null;
        _machine.Expect(c => c.Arguments.Contains(item.Item.Check!), _ => applied ? Results.Ok() : Results.Fail(""));
        using var input = new StringReader(scenario == "approve" ? "y\ny\n" : "y\nn\n");
        using var output = new StringWriter();
        Task<MachineSettingPlan> Plan()
        {
            manual.Should().BeFalse();
            return Task.FromResult(new MachineSettingPlan("Long paths · On", "reg.exe fake-command", () =>
            {
                output.ToString().Should().Contain("reg.exe fake-command").And.Contain("Apply with administrator approval?");
                applied = true;
                return Task.FromResult(new SetupResult(null, "Applied"));
            }));
        }

        var result = await SettingFixCommand.RunAsync(runtime, item, input, output, () => { },
            rows => verified = rows.Single().State, () => declined = true, Plan);
        if (manual)
        {
            result.Lead.Should().Contain("Context menu");
            output.ToString().Should().BeEmpty();
            _machine.Calls.Should().BeEmpty();
            verified.Should().BeNull();
            return;
        }
        output.ToString().Should().Contain("all users").And.Contain("reg.exe fake-command")
            .And.Contain("Apply with administrator approval? [y/N]");
        applied.Should().Be(scenario == "approve");
        declined.Should().Be(!applied);
        result.Fixed.Should().Be(applied);
        verified.Should().Be(applied ? ItemState.Ok : ItemState.Drifted);
        _machine.Calls.Should().HaveCount(applied ? 2 : 1).And.OnlyContain(c => c.Arguments.Contains(item.Item.Check!));
    }

    private sealed class Answers(string text, Action? answering = null) : StringReader(text)
    {
        public override string? ReadLine()
        {
            answering?.Invoke();
            return base.ReadLine();
        }
    }

    private void ExpectScript(string path, Action applied, CliResult? result = null)
    {
        _machine.Expect(c => c.Arguments.Contains("managed"), Results.Ok(path + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState":{},"scriptState":{}}"""))
            .Expect(c => c.Arguments.Contains("delete"), Results.Ok())
            .Expect(c => c.Arguments.Contains("apply"), c =>
            {
                var root = c.Arguments.SkipWhile(a => a != "--source").Skip(1).First();
                _machine.Files.Keys.Where(p => p.StartsWith(root + "/.chezmoiscripts/", StringComparison.Ordinal))
                    .Should().Equal(root + "/" + path);
                c.Arguments.Last().Should().Contain("dock");
                applied();
                return result ?? Results.Ok();
            });
    }

    [TestMethod]
    public async Task Reviewed_cask_keeps_its_install_prompt_and_cancels_before_checking()
    {
        Save(SavedApps);
        var profile = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        var fix = new HandoffFix(_source, ["firefox"], profile.Review);
        using var input = new StringReader("\n");
        using var output = new StringWriter();
        var declined = false;
        var result = await FixCommand.RunForTuiAsync(_machine, fix, false, _ => Assert.Fail("No check was approved."),
            () => declined = true, new(input, output, () => null));
        declined.Should().BeTrue();
        result.Fixed.Should().BeFalse();
        output.ToString().Should().Contain("Install Firefox using Homebrew?").And.NotContain("dropbox");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("source")]
    [DataRow("disabled")]
    [DataRow("failed")]
    public async Task Setting_handoff_reports_apply_output_and_pauses_when_verification_is_blocked(string scenario)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var profile = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        var runtime = await profile.LoadAsync(CancellationToken.None);
        var item = runtime.Items.Single(i => i.Id == "dock-autohide");
        var fix = new HandoffFix(_source, [item.Id], profile.Review);
        var preferences = new StatusPreferences();
        var applied = false;
        var reported = false;
        using var input = new StringReader("y\n\n");
        using var output = new StringWriter();
        const string diagnostics = "first line\n\u001b[31msecond line\u001b[0m\ntoken=private";
        ExpectScript(item.Item.Apply!, () =>
        {
            applied = true;
            if (scenario == "source")
            {
                Save(FourRows + "# edited during apply");
            }
            else
            {
                preferences.DisabledBackends = ["chezmoi"];
            }
        }, scenario == "failed" ? Results.Fail(new string('x', ToolText.MaxLine) + diagnostics) : Results.Ok(diagnostics));

        StatusPreferences ReadStatus()
        {
            if (applied)
            {
                output.ToString().Should().Contain("first line\nsecond line").And.NotContain("\u001b").And.NotContain("private");
            }
            return preferences;
        }
        var result = await FixCommand.RunForTuiAsync(_machine, fix, true, _ => reported = true,
            () => Assert.Fail("The change was confirmed."), new(input, output, ReadStatus));
        applied.Should().BeTrue();
        reported.Should().BeFalse();
        result.Fixed.Should().BeFalse();
        result.Lead.Should().Contain(scenario == "failed" ? "failed and could not be verified" : "ran but could not be verified")
            .And.Contain(scenario == "source" ? "changed" : "Turn on chezmoi");
        if (scenario == "failed")
        {
            output.ToString().Should().Contain("chezmoi apply failed").And.NotContain("private");
            result.Lead.Should().NotContain("chezmoi apply failed");
        }
        output.ToString().Should().Contain(result.Lead).And.Contain("Press ↵ to go back");
        input.ReadToEnd().Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("yes")]
    [DataRow("default")]
    [DataRow("no")]
    [DataRow("stale")]
    [DataRow("off-at-start")]
    [DataRow("disabled")]
    [DataRow("drift")]
    [DataRow("already")]
    public async Task Dock_handoff_checks_applies_and_returns_only_the_verified_selection(string scenario)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var status = await StatusForAsync(FourRows);
        HandoffFix? sent = null;
        ReviewedChecks? previous = null;
        var shell = new ShellViewModel(status, () => { })
        {
            StartReviewedFix = (ids, checks, pane) =>
            {
                pane.Title.Should().Be("Review setting");
                previous = checks;
                sent = new(_source, ids, Review: checks.Review);
                return Task.CompletedTask;
            },
        };
        await status.OpenCompositionAsync(true, null, CancellationToken.None);
        status.Select(status.Find(Dock)!);
        var snapshot = _machine.Files[Fleet];
        var calls = _machine.Calls.Count;
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('f'));
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('i'));
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('s'));
        shell.Question!.ShowsCommands.Should().BeTrue();
        sent.Should().BeNull();
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('y'));
        sent!.Items.Should().Equal("dock-autohide");
        var runtime = await ProfileProvisioning.OpenReviewedAsync(_machine, sent.Source, sent.Review!, sent.Items);
        var setting = runtime.Items.Single(i => i.Id == sent.Items.Single());
        var applied = false;
        var answered = false;
        _machine.Hold(c => c.Executable == "/usr/bin/defaults", c =>
        {
            c.Arguments.Should().Equal("read", "com.apple.dock", "autohide");
            c.WorkingDirectory.Should().Be("/");
            return Task.FromResult(Results.Ok(scenario == "already" || applied && scenario != "drift" ? "1" : "0"));
        });
        ExpectScript(setting.Item.Apply!, () => applied = true);
        using var input = new Answers(scenario switch { "default" => "\n", "no" => "n\n", _ => "y\n" }, () =>
        {
            answered = true;
            if (scenario == "stale")
            {
                Save(FourRows + "# changed while waiting");
            }
        });
        using var output = new StringWriter();
        ReviewedFixResult? verified = null;
        var declined = false;
        StatusPreferences SavedStatus() => new()
        {
            DisabledBackends = scenario == "off-at-start" || scenario == "disabled" && answered ? ["chezmoi"] : [],
        };
        var result = await FixCommand.RunForTuiAsync(_machine, sent, false,
            rows => verified = new(sent.Review!, rows.Single().Id, rows.Single().State, DateTimeOffset.UtcNow),
            () => declined = true, new(input, output, SavedStatus));
        if (scenario is "stale" or "disabled" or "off-at-start")
        {
            result.Fixed.Should().BeFalse();
            result.Lead.Should().Contain(scenario == "stale" ? "changed" : "Turn on chezmoi");
            verified.Should().BeNull();
            applied.Should().BeFalse();
            answered.Should().Be(scenario != "off-at-start");
            _machine.Calls.Skip(calls).Should().NotContain(c => c.Arguments.Contains("delete") || c.Arguments.Contains("apply"));
            if (scenario == "off-at-start")
            {
                _machine.Calls.Should().HaveCount(calls);
            }
            return;
        }
        var log = output.ToString();
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, $"terminal-{scenario}.txt"), log);
        }
        if (scenario != "already")
        {
            log.Should().Contain(TurnOn + " [y/N]").And.Contain(DockEffect).And.Contain("restart briefly")
                .And.NotContain("idle");
            log.Split("[y/N]").Should().HaveCount(2);
        }
        else
        {
            answered.Should().BeFalse();
        }
        log.Should().NotContain("defaults").And.NotContain("dock-autohide").And.NotContain("chezmoi")
            .And.NotContain("firefox").And.NotContain("dropbox").And.NotContain("keyboard");
        applied.Should().Be(scenario is "yes" or "drift");
        declined.Should().Be(scenario is "default" or "no");
        result.Fixed.Should().Be(scenario is "yes" or "already");
        var expected = result.Fixed ? ItemState.Ok : ItemState.Drifted;
        verified!.State.Should().Be(expected);
        var after = await StatusForAsync(FourRows);
        await after.OpenCompositionAsync(false, null, CancellationToken.None, verified, sent.Review, previous);
        after.Find(Dock)!.Result!.State.Should().Be(expected);
        after.Find(Delay)!.Result!.State.Should().Be(ItemState.Ok);
        after.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
        after.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
        _machine.Files[Fleet].Should().Be(snapshot);
        _machine.Calls.Skip(calls).Where(c => c.Executable == "/usr/bin/defaults").Should().HaveCount(applied ? 2 : 1);
        _machine.Calls.Skip(calls).Should().NotContain(c => c.Executable == "/bin/sh" || c.Arguments.Contains("brew"));
    }
}
