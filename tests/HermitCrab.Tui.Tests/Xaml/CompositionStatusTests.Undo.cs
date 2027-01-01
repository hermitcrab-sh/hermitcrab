using Avalonia.Input;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using Press = HermitCrab.Ui.Shell.KeyPress;

namespace HermitCrab.Tui.Tests.Xaml;

public sealed partial class CompositionStatusTests
{
    private string DockFile => SettingUndo.Folder(_machine.Target) + "/com.apple.dock.autohide";
    private const string UndoDock = "Undo Dock auto-hide?";

    [TestMethod]
    public async Task Undo_from_ok_restores_rechecks_and_allows_fix_again()
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var pins = Path.Combine(_source, ProfileSettings.FileName);
        var original = _machine.Files[pins];
        var on = true;
        _machine.WithFile(DockFile, "boolean\n0\n");
        _machine.Hold(c => c.Executable == "/usr/bin/defaults" && c.Arguments.Contains("autohide"),
            _ => Task.FromResult(Results.Ok(on ? "1" : "0")));
        _machine.Expect(c => c.Executable == "defaults" && c.Arguments.SequenceEqual(
            new[] { "write", "com.apple.dock", "autohide", "-bool", "false" }), _ =>
        {
            on = false;
            return Results.Ok();
        }).Expect("killall", ["Dock"], Results.Ok());
        await using var window = await XamlHost.Open(() => Open(), 100, 24);
        var host = (ShellWindow)window.Window;
        await window.WaitFor(_ => XamlHost.Ui(() => host.Shell?.Status.Find(Dock)?.Result?.State == ItemState.Ok &&
            !host.Shell.Status.IsChecking).Result, "Dock OK");
        var shell = host.Shell!;
        var status = shell.Status;
        await XamlHost.Ui(() => status.Select(status.Find(Dock)!));
        await SelectFromItemsAsync(window, Dock);
        var other = await XamlHost.Ui(() => status.Find(Delay)!.Result);
        var calls = _machine.Calls.Count;
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Undo…");
        await KeyPress('u');
        var box = Dialog(await window.WaitFor(UndoDock), UndoDock, "undo");
        box.Should().Contain("Restore on this machine").And.Contain("autohide = 0").And.Contain("Dock will restart")
            .And.Contain("y undo").And.Contain("n cancel (default)").And.NotContain("terminal");
        await KeyPress('s');
        await window.WaitFor("defaults write");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("Nothing changed.");
        _machine.Calls.Should().HaveCount(calls);
        await KeyPress('u');
        await window.WaitFor(UndoDock);
        await KeyPress('y');
        await window.WaitFor("Original restored.");
        _machine.Calls.Skip(calls).Select(c => c.Executable).Should().Equal("defaults", "killall", "/usr/bin/defaults");
        _machine.Calls.Skip(calls).Should().OnlyContain(c => !c.Interactive);
        _machine.Files.Should().NotContainKey(DockFile);
        _machine.Files[pins].Should().Be(original);
        _machine.Files[Spec].Should().Be(FourRows);
        await XamlHost.Ui(() =>
        {
            shell.Overlay.Should().Be(Overlay.None);
            shell.Focus.Should().Be(Pane.Items);
            status.SelectedItem!.Id.Should().Be(Dock);
            status.SelectedItem.Result!.State.Should().Be(ItemState.Drifted);
            status.Find(Delay)!.Result.Should().BeSameAs(other);
        });
        await KeyPress('u');
        await window.WaitFor("No valid saved original");
        var profile = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        var runtime = await profile.LoadAsync(CancellationToken.None);
        ExpectScript(runtime.Items.Single(i => i.Id == "dock-autohide").Item.Apply!, () =>
        {
            _machine.WithFile(DockFile, "absent\n");
            on = true;
        });
        await KeyPress('f');
        await window.WaitFor(TurnOn);
        await KeyPress('y');
        await window.WaitFor("Setting applied and verified.");
        await KeyPress('u');
        await window.WaitFor("unset again");
        await KeyPress('n');
        await window.WaitFor("Nothing changed.");
        _machine.Files[DockFile].Should().Be("absent\n");
    }

    [TestMethod]
    [DataRow("pins")]
    [DataRow("person")]
    [DataRow("changed")]
    public async Task Undo_explains_blockers_only_when_requested(string blocker)
    {
        await PrepareSettingsAsync(FourRows, blocker == "pins" ? "settings: {macos: {dock-autohide: true}}\n" : FourRows);
        var status = await StatusForAsync(FourRows);
        var shell = new ShellViewModel(status, () => { });
        var row = status.Find(Dock)!;
        status.Select(row);
        _machine.WithFile(DockFile, "absent\n");
        if (blocker == "changed")
        {
            Save(FourRows + "# changed");
        }
        if (blocker == "person")
        {
            row.Result = new ItemResult(row.Item, ItemState.Drifted, "Requires approval") { NeedsPerson = PersonNeeded.Administrator };
        }
        status.Message = "Ready";
        await shell.HandleKeyAsync(Press.Named(KeyName.Enter));
        shell.Menu!.Actions.Should().NotContain(a => a.Key == "u");
        status.Message.Should().Be("Ready");
        await shell.HandleKeyAsync(Press.Named(KeyName.Escape));
        await shell.HandleKeyAsync(Press.Of('u'));
        shell.Question.Should().BeNull();
        status.Message.Should().Contain(blocker switch
        {
            "pins" => "review settings pins",
            "person" => "Undo is unavailable",
            _ => "reload the configuration",
        }).And.NotContain("No valid saved original");
        _machine.Files[DockFile].Should().Be("absent\n");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Undo_reports_interrupted_claims_without_using_them_as_originals(bool newOriginal)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var status = await StatusForAsync(FourRows);
        status.Select(status.Find(Dock)!);
        var shell = new ShellViewModel(status, () => { });
        var pending = $"{DockFile}.{Guid.NewGuid():N}.pending";
        var other = $"{DockFile}.other.{Guid.NewGuid():N}.pending";
        var link = $"{DockFile}.{Guid.NewGuid():N}.pending";
        _machine.WithFile(pending, "integer\n42\n").WithFile(other, "absent\n").WithLink(link);
        if (newOriginal)
        {
            _machine.WithFile(DockFile, "boolean\n0\n");
        }

        await shell.HandleKeyAsync(Press.Of('u'));

        if (newOriginal)
        {
            shell.Question!.What.Should().Contain("autohide = 0").And.Contain("Pending Undo files").And.NotContain("42");
            await shell.HandleKeyAsync(Press.Of('n'));
            _machine.Files[DockFile].Should().Be("boolean\n0\n");
        }
        else
        {
            shell.Question.Should().BeNull();
            status.Message.Should().Contain("Pending Undo files").And.Contain("Log (L)");
        }
        string.Join('\n', status.Log.Lines).Should().Contain(pending).And.NotContain(other).And.NotContain(link);
        _machine.Files[pending].Should().Be("integer\n42\n");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("No matching processes belonging to you were found")]
    [DataRow("No matching processes were found")]
    public async Task Undo_keeps_an_already_closed_app_informational(string diagnostic)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var status = await StatusForAsync(FourRows);
        status.Select(status.Find(Dock)!);
        var shell = new ShellViewModel(status, () => { });
        _machine.WithFile(DockFile, "absent\n")
            .Expect("defaults", ["delete"], Results.Ok())
            .Expect("killall", ["Dock"], Results.Fail(diagnostic + "\n"));

        await shell.HandleKeyAsync(Press.Of('u'));
        await shell.HandleKeyAsync(Press.Of('y'));

        status.Message.Should().StartWith("Original restored.").And.Contain("Dock wasn't running").And.NotContain("restart failed");
        status.Log.Lines.Should().Contain(diagnostic);
        _machine.Files.Should().NotContainKey(DockFile);
    }

    [TestMethod]
    [DataRow("displaced", false, false)]
    [DataRow("displaced", true, false)]
    [DataRow("displaced", true, true)]
    [DataRow("changed", true, false)]
    [DataRow("changed", true, true)]
    [DataRow("uncleared", true, true)]
    public async Task Undo_keeps_cleanup_notices_visible_and_logs_the_full_outcome(string cleanup, bool restartFails, bool checkFails)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var status = await StatusForAsync(FourRows);
        status.Select(status.Find(Dock)!);
        var restored = false;
        var shell = new ShellViewModel(status, () => { })
        {
            SavedDisabledBackends = () => restored && checkFails
                ? throw new IOException(new string('x', Engine.Processes.ToolText.MaxLine))
                : new HashSet<string>(),
        };
        var recovery = DockFile + ".displaced.pending";
        if (cleanup == "displaced")
        {
            _machine.ConsumeRecoveryPath = recovery;
        }
        if (cleanup == "uncleared")
        {
            _machine.FailDelete = path => path == DockFile;
        }
        _machine.WithFile(DockFile, "absent\n")
            .Expect(c => c.Executable == "defaults" && c.Arguments.Contains("delete"), _ =>
            {
                restored = true;
                if (cleanup == "changed")
                {
                    _machine.WithFile(DockFile, "integer\n42\n");
                }
                return Results.Ok();
            })
            .Expect("killall", ["Dock"], restartFails ? Results.Fail("permission denied\ntoken=private", stdout: "restart detail") : Results.Ok());

        await shell.HandleKeyAsync(Press.Of('u'));
        await shell.HandleKeyAsync(Press.Of('y'));

        var notice = cleanup switch
        {
            "displaced" => "Saved original kept separately. See Log (L).",
            "changed" => "The saved original changed and was left alone.",
            _ => "Could not clear the saved original.",
        };
        status.Message.Should().StartWith($"Original restored. {notice}")
            .And.Contain(checkFails ? "Could not check the profile" : "Differs from the profile");
        var log = string.Join('\n', status.Log.Lines);
        log.Should().Contain(notice).And.Contain("Undid dock-autohide.");
        log.Should().NotContain("Dock wasn't running").And.NotContain("private");
        if (restartFails)
        {
            status.Message.Should().Contain("Dock restart failed. See Log (L).");
            log.Should().Contain("permission denied").And.Contain("restart detail").And.Contain("killall failed");
        }
        else
        {
            status.Message.Should().NotContain("restart failed");
        }
        if (cleanup == "displaced")
        {
            status.Log.Lines.Should().Contain($"Saved original kept at {recovery}");
            status.Message.Should().NotContain("was left alone");
            log.Should().NotContain("was left alone");
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Undo_refuses_source_changes_during_the_confirmed_snapshot_read(bool changePins)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var status = await StatusForAsync(FourRows);
        status.Select(status.Find(Dock)!);
        var shell = new ShellViewModel(status, () => { });
        _machine.WithFile(DockFile, "absent\n");
        await shell.HandleKeyAsync(Press.Of('u'));
        shell.Question!.Title.Should().Be(UndoDock);

        var changed = false;
        _machine.FailRead = path =>
        {
            if (!changed && path == DockFile)
            {
                changed = true;
                if (changePins)
                {
                    Put(ProfileSettings.FileName, _machine.Files[Path.Combine(_source, ProfileSettings.FileName)] + "\n");
                }
                else
                {
                    Save(FourRows + "# edited during snapshot read");
                }
            }
            return false;
        };
        await shell.HandleKeyAsync(Press.Of('y'));

        changed.Should().BeTrue();
        status.Message.Should().Contain("reviewed inputs changed");
        _machine.Calls.Should().BeEmpty();
        _machine.Files[DockFile].Should().Be("absent\n");
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("malformed")]
    [DataRow("changed")]
    [DataRow("deleted")]
    [DataRow("selection")]
    [DataRow("source")]
    [DataRow("disabled")]
    [DataRow("failed")]
    [DataRow("replaced")]
    [DataRow("during-cleanup")]
    [DataRow("check")]
    [DataRow("success")]
    public async Task Undo_requires_the_reviewed_original_and_keeps_it_on_failure(string scenario)
    {
        await PrepareSettingsAsync(FourRows, FourRows);
        var status = await StatusForAsync(FourRows);
        var disabled = new HashSet<string>();
        var shell = new ShellViewModel(status, () => { }) { SavedDisabledBackends = () => disabled };
        status.Select(status.Find(Dock)!);
        if (scenario != "missing")
        {
            _machine.WithFile(DockFile, scenario == "malformed" ? "absent\nextra\n" : "absent\n");
        }
        await shell.HandleKeyAsync(Press.Of('u'));
        if (scenario is "missing" or "malformed")
        {
            shell.Question.Should().BeNull();
            await shell.HandleKeyAsync(Press.Named(KeyName.Enter));
            shell.Menu!.Actions.Should().NotContain(a => a.Key == "u");
            _machine.Calls.Should().BeEmpty();
            return;
        }
        shell.Question!.Title.Should().Be(UndoDock);
        switch (scenario)
        {
            case "changed": _machine.WithFile(DockFile, "integer\n1\n"); break;
            case "deleted": await _machine.DeleteFileAsync(DockFile); break;
            case "selection": status.Select(status.Find(Delay)!); break;
            case "source": Save(FourRows + "# changed"); break;
            case "disabled": disabled.Add("chezmoi"); break;
        }
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<Engine.Processes.CliResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _machine.Hold(c => c.Executable == "defaults" && c.Arguments.Contains("delete"), _ =>
        {
            start.SetResult();
            return finish.Task;
        });
        _machine.Expect("killall", ["Dock"], Results.Ok());
        var undo = shell.HandleKeyAsync(Press.Of('y'));
        if (scenario is "failed" or "success" or "check" or "replaced" or "during-cleanup")
        {
            await start.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await shell.HandleKeyAsync(Press.Named(KeyName.Enter));
            shell.Menu!.Actions.Should().NotContain(action => action.Key == "u");
            await shell.HandleKeyAsync(Press.Named(KeyName.Escape));
            await shell.HandleKeyAsync(Press.Of('u'));
            await shell.HandleKeyAsync(Press.Of('y'));
            if (scenario == "check")
            {
                disabled.Add("chezmoi");
            }
            if (scenario == "replaced")
            {
                _machine.WithFile(DockFile, "integer\n42\n");
            }
            if (scenario == "during-cleanup")
            {
                _machine.FailDelete = path =>
                {
                    if (path == DockFile)
                    {
                        _machine.WithFile(path, "integer\n42\n");
                    }
                    return false;
                };
            }
            finish.SetResult(scenario == "failed"
                ? Results.Fail("\u001b[31maccess denied\u001b[0m token=private", stdout: "writing preference") : Results.Ok());
            await undo;
            _machine.Calls.Count(c => c.Executable == "defaults").Should().Be(1);
            if (scenario is "replaced" or "during-cleanup")
            {
                _machine.Files[DockFile].Should().Be("integer\n42\n");
                status.Message.Should().Contain("saved original changed and was left alone");
            }
            else if (scenario == "failed")
            {
                _machine.Files[DockFile].Should().Be("absent\n");
                status.Message.Should().Contain("access denied").And.NotContain("private").And.NotContain("\u001b");
                string.Join('\n', status.Log.Lines).Should().Contain("access denied").And.Contain("writing preference")
                    .And.NotContain("private");
            }
            else
            {
                _machine.Files.Should().NotContainKey(DockFile);
            }
            status.Message.Should().Contain(scenario switch
            {
                "failed" => "Undo failed",
                "check" => "Original restored. Could not check",
                "replaced" or "during-cleanup" => "was left alone. Differs from the profile",
                _ => "Original restored. Differs",
            });
            return;
        }
        await undo;
        _machine.Calls.Should().BeEmpty();
        status.Message.Should().Contain("Failed");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Undo_administrator_guidance_matches_the_host_menu_without_starting_approval(bool enabled)
    {
        _machine.Target = _machine.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        var status = await StatusForAsync("settings: {windows: {long-paths: true}}\n");
        status.Select(status.Items.Single());
        var shell = new ShellViewModel(status, () => { });
        var plans = 0;
        if (enabled)
        {
            shell.PlanMachineSetting = (_, undo) =>
            {
                undo.Should().BeTrue();
                plans++;
                return Task.FromResult(new MachineSettingPlan("Restore long paths", "reg.exe preview",
                    () => throw new AssertFailedException("Administrator Undo was not approved.")));
            };
        }

        await shell.HandleKeyAsync(Press.Of('u'));
        shell.Question.Should().BeNull();
        plans.Should().Be(0);
        if (enabled)
        {
            status.Message.Should().Contain("Enter").And.Contain("Undo as administrator");
        }
        else
        {
            status.Message.Should().Contain("Administrator settings").And.NotContain("Enter");
        }
        await shell.HandleKeyAsync(Press.Named(KeyName.Enter));
        shell.Menu!.Actions.Any(a => a.Key == "u").Should().Be(enabled);
        await shell.HandleKeyAsync(Press.Of('u'));
        if (enabled)
        {
            plans.Should().Be(1);
            shell.Question!.Title.Should().Be("Undo for all users?");
            shell.Question.Commands.Should().Equal("reg.exe preview");
            await shell.HandleKeyAsync(Press.Named(KeyName.Enter));
        }
        shell.Question.Should().BeNull();
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Undo_windows_user_value_rechecks_only_after_restore()
    {
        const string yaml = "settings: {windows: {show-file-extensions: true}}\n";
        _machine.Target = _machine.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        Save(yaml);
        var pins = await ProfileSettings.PlanAsync(_machine, _source);
        Put(ProfileSettings.FileName, pins.LockJson!);
        _machine.WithFile(_source + "\\" + SpecLoader.FileName, yaml)
            .WithFile(_source + "\\" + ProfileSettings.FileName, pins.LockJson!);
        var file = SettingUndo.Folder(_machine.Target) + @"\windows-file-extensions.json";
        _machine.WithFile(file, """[{"path":"HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced","name":"HideFileExt","kind":"DWord","value":"1"}]""");
        _machine.Expect(c => c.Arguments.Any(a => a.Contains("-Name 'HideFileExt' -Value 1 -Type DWord")), Results.Ok())
            .Expect(c => c.Arguments.Any(a => a.Contains("Get-ItemProperty")), Results.Fail("drift"));
        var profile = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        var runtime = await profile.LoadAsync(CancellationToken.None);
        var item = runtime.Items.Single();
        var (_, review) = await profile.ReviewSettingUndoAsync(item);
        review!.Plan.What.Should().Contain("HideFileExt = 1");
        var calls = _machine.Calls.Count;
        var (result, outcome) = await profile.UndoBuiltInSettingAsync(runtime, item, review,
            () => Task.CompletedTask, () => Task.CompletedTask);
        outcome.Ok.Should().BeTrue(outcome.Summary);
        _machine.Files.Should().NotContainKey(file);
        _machine.Calls.Skip(calls).Should().HaveCount(2).And.OnlyContain(c => !c.Interactive);
        result.State.Should().Be(ItemState.Drifted);
    }
}
