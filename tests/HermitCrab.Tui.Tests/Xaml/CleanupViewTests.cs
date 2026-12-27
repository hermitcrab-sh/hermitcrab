using Avalonia.Input;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class CleanupViewTests
{
    [TestMethod]
    public async Task Windows_tab_shows_profile_mode_and_credit_and_only_Enter_opens_review()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.WithFile(@"/repo\windows-cleanup.work.txt", "Microsoft.BingWeather_8wekyb3d8bbwe\n");
        var reviews = 0;
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            ReviewWindowsApps = () => reviews++,
        };
        await using var window = await XamlHost.Open(shell, 140, 36);
        await window.WaitFor("Cleanup");
        await XamlHost.Ui(() => window.Console.Type('['));
        var screen = await window.WaitFor("Review only");
        shell.View.Should().Be(ShellView.Cleanup);
        screen.Find("Win11Debloat by Raphire").Should().NotBeNull();
        screen.Find("https://github.com/Raphire/Win11Debloat").Should().NotBeNull();
        screen.Find("windows-cleanup.work.txt").Should().NotBeNull();
        screen.Find("Weather").Should().NotBeNull();
        foreach (var (columns, rows) in new (ushort, ushort)[] { (156, 42), (80, 24), (50, 20) })
        {
            await window.Resize(columns, rows);
            foreach (var board in new[] { true, false })
            {
                await XamlHost.Ui(() => shell.Board = board && shell.Layout != LayoutMode.Compact);
                var layout = await window.WaitFor(s => s.Width == columns && s.Find("Windows app cleanup") is { Y: > 0 } at && at.Y < rows - 2,
                    $"Windows cleanup at {columns}×{rows}, board {shell.Board}");
                layout.Row(0).Should().Contain("Cleanup");
                layout.Find("Review apps and settings").Should().NotBeNull();
            }
        }

        reviews.Should().Be(0);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => reviews == 1, "Enter opens the review");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.View == ShellView.Status, "Escape goes to Status");
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, SessionKind.Desktop)]
    [DataRow(TargetOs.Linux, SessionKind.Desktop)]
    [DataRow(TargetOs.Windows, SessionKind.Ssh)]
    public async Task Other_sessions_cannot_open_cleanup(TargetOs os, SessionKind session)
    {
        var rig = StatusRig.Build(os: os, session: session);
        var shell = new ShellViewModel(rig.Status, () => { });
        shell.ShowCleanupTab.Should().BeFalse();
        shell.NextView(-1).Should().Be(ShellView.Log);
        await shell.ShowViewAsync(ShellView.Cleanup);
        shell.View.Should().Be(ShellView.Status);
    }
}
