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
    [DataRow("missing")]
    [DataRow("malformed")]
    [DataRow("changed")]
    [DataRow("deleted")]
    [DataRow("selection")]
    [DataRow("source")]
    [DataRow("disabled")]
    [DataRow("failed")]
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
        if (scenario is "failed" or "success" or "check")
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
            finish.SetResult(scenario == "failed" ? Results.Fail("denied") : Results.Ok());
            await undo;
            _machine.Calls.Count(c => c.Executable == "defaults").Should().Be(1);
            _machine.Files.ContainsKey(DockFile).Should().Be(scenario == "failed");
            status.Message.Should().Contain(scenario switch
            {
                "failed" => "Undo failed",
                "check" => "Original restored. Could not check",
                _ => "Original restored. Differs",
            });
            return;
        }
        await undo;
        _machine.Calls.Should().BeEmpty();
        status.Message.Should().Contain("Failed");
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
        var review = await profile.ReviewSettingUndoAsync(item);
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
