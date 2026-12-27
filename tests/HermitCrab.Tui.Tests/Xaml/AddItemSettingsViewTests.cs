using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class AddItemSettingsViewTests
{
    [TestMethod]
    public async Task Windows_shows_current_default_and_advice_above_the_commands_at_80_columns()
    {
        var rig = StatusRig.Build();
        var target = rig.Transport;
        target.Target = target.Target with { Os = TargetOs.Windows };
        target.Expect("pwsh", [], Results.Ok("windows-task-view-off\r\nwindows-clipboard-sync\r\n"));
        var workspace = new HermitCrab.Engine.Workspace(rig.Workspace.Context with { Target = target.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 80, 24);

        await XamlHost.Ui(() =>
        {
            form.Browse();
            form.Query = "task view shown";
        });

        var screen = await window.WaitFor("Current Hidden");
        screen.Find("Task View button · Shown").Should().NotBeNull();
        screen.Find("Windows 11 default Shown").Should().NotBeNull();
        screen.Find("Win+Tab").Should().NotBeNull();
        screen.Find("Test-Path").Should().NotBeNull();
        screen.Find("Get-ItemProperty").Should().NotBeNull();

        await XamlHost.Ui(() => { form.Query = "clipboard sync blocked"; });
        screen = await window.WaitFor("Current Not configured");
        screen.Find("Cross-device clipboard sync · Blocked").Should().NotBeNull();
        screen.Find("Windows 11 default Allowed").Should().NotBeNull();
        screen.Find("on this PC.").Should().NotBeNull();
        screen.Find("Administrator approval").Should().NotBeNull();
    }

    /// <summary>Widgets' description says Group Policy can set it when Windows won't let apps, and still fits its two lines.</summary>
    [TestMethod]
    public async Task Widgets_advice_names_group_policy_within_its_two_lines_at_80_columns()
    {
        var rig = StatusRig.Build();
        var target = rig.Transport;
        target.Target = target.Target with { Os = TargetOs.Windows };
        target.Expect("pwsh", [], Results.Ok("windows-widgets\r\n"));
        var workspace = new HermitCrab.Engine.Workspace(rig.Workspace.Context with { Target = target.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 80, 24);

        await XamlHost.Ui(() =>
        {
            form.Browse();
            form.Query = "widgets blocked";
        });

        var screen = await window.WaitFor("Widgets · Blocked");
        await window.WaitFor("Group Policy can.");
        screen.Find("Windows 11 Pro or higher.").Should().NotBeNull();
    }
}

