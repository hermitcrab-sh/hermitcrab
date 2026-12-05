using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>What's next, drawn in the Items pane: where a new user can't miss it, and only when nothing needs fixing.</summary>
[TestClass]
public sealed class WhatsNextPanelTests
{
    private static readonly IReadOnlyList<WhatsNextRow>? Fresh = WhatsNext.For(3, false, new RepoState(true, 2, null));

    [TestMethod]
    public async Task All_clear_shows_it_above_the_list_and_g_opens_the_guide()
    {
        var rig = StatusRig.Build(items: [StatusRig.Git]);
        await rig.Status.CheckAsync();
        var opened = 0;
        var shell = new ShellViewModel(rig.Status, () => { }) { OpenGuide = () => opened++, NextSteps = Fresh };
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("What's next");

        screen.Find("3 found on this machine").Should().NotBeNull();
        screen.Find("2 file(s) not committed").Should().NotBeNull();
        screen.Find("a  Add packages, toolchains or settings  ").Should().NotBeNull("the whole name, before its detail");
        screen.Find("What's next")!.Value.Y.Should().BeLessThan(screen.Find("▸ Ok (1)")!.Value.Y);

        await XamlHost.Ui(() => window.Console.Type('g'));
        await window.WaitFor(_ => opened == 1, "g to open the guide");
    }

    [TestMethod]
    public async Task It_stays_out_of_the_way_while_something_needs_fixing()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { }) { NextSteps = Fresh };
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("ghostty");

        screen.Find("What's next").Should().BeNull();
    }

    [TestMethod]
    public async Task With_nothing_left_to_suggest_it_isnt_there()
    {
        var rig = StatusRig.Build(items: [StatusRig.Git]);
        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }));

        var screen = await window.WaitFor("Ok (1)");

        screen.Find("What's next").Should().BeNull();
    }
}
