using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class CleanupTests
{
    private const string File = @"/repo\windows-cleanup.work.txt";
    private const string Weather = "Microsoft.BingWeather_8wekyb3d8bbwe";
    private const string News = "Microsoft.BingNews_8wekyb3d8bbwe";
    private const string Store = "Microsoft.WindowsStore_8wekyb3d8bbwe";

    [TestMethod]
    public async Task The_collapsed_cleanup_group_keeps_its_draft_across_status_checks()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.WithFile(File, $"mode=automatic\n{News}\n")
            .Expect("powershell.exe", [], Results.Ok(Weather));
        var status = rig.Status;
        var cleanup = status.Cleanup!;
        rig.Transport.Calls.Should().BeEmpty();
        await status.CheckAsync();
        status.Rows.Last().Should().BeSameAs(cleanup);
        cleanup.Header.Should().Contain("Automatic").And.Contain("1 selected").And.Contain("0 pending");
        status.Rows.OfType<CleanupAppRow>().Should().BeEmpty();
        status.Selected.Should().BeOfType<ItemViewModel>();
        status.Selected = cleanup;
        status.Expand();
        status.Rows.OfType<CleanupAppRow>().Should().HaveCount(2);
        status.MoveSelection(2);
        status.SelectedItem.Should().BeNull();
        status.SelectedListGroup.Should().BeNull();
        await status.FixSelectedAsync();
        await status.FixGroupAsync();
        await status.ToggleTickAsync();
        cleanup.Current!.IsChecked = true;
        cleanup.Counts.Should().Contain("2 selected").And.Contain("1 pending").And.Contain("unsaved");
        cleanup.Current!.App.Family.Should().Be(Weather);
        await status.CheckAsync();
        cleanup.Dirty.Should().BeTrue();
        rig.Transport.Files[File].Should().StartWith("mode=automatic");
        await cleanup.SaveAsync(cleanup.Choices(), automatic: false, allAccounts: false);
        rig.Transport.Files[File].Should().Be($"mode=review\n{News}\n{Weather}\n");
        cleanup.Dirty.Should().BeFalse();
        cleanup.Header.Should().Contain("Review only").And.Contain("1 pending");
        cleanup.Move(-1);
        status.Selected.Should().BeSameAs(cleanup.Current);
        cleanup.Current!.App.Family.Should().Be(News);
        cleanup.Current!.IsChecked = false;
        cleanup.Apps.Single(a => a.IsChecked).App.Family.Should().Be(Weather);
        status.Collapse();
        status.Selected.Should().BeSameAs(cleanup);
        status.Options = status.Options with { GroupBy = GroupBy.Kind };
        status.Rows.Last().Should().BeSameAs(cleanup);
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
    }

    [TestMethod]
    public async Task Automatic_is_explicit_and_clearing_is_a_review_save()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.Expect("powershell.exe", [], Results.Ok($"{Weather}\n{Store}"));
        var cleanup = rig.Status.Cleanup!;
        await cleanup.RefreshAsync();
        cleanup.Current!.App.Manual.Should().BeTrue();
        foreach (var row in cleanup.Apps)
        {
            row.IsChecked = true;
        }

        rig.Transport.Files.Should().NotContainKey(File);
        await cleanup.SaveAsync(cleanup.Choices(), automatic: true, allAccounts: false);
        rig.Transport.Files[File].Should().Be($"mode=automatic\n{Weather}\n{Store}\n");
        foreach (var row in cleanup.Apps)
        {
            row.IsChecked = false;
        }

        await cleanup.RefreshAsync();
        cleanup.Counts.Should().Contain("0 selected");
        await cleanup.RefreshAsync(discard: true);
        cleanup.Counts.Should().Contain("2 selected");
        await cleanup.SaveAsync([], automatic: false, allAccounts: false);
        rig.Transport.Files[File].Should().Be("mode=review\n");
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
    }

    [TestMethod]
    public async Task Apply_only_removes_selected_installed_apps_then_refreshes()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        var installed = $"{Store}\n{Weather}";
        var saved = $"mode=automatic\n{News}\n{Store}\n{Weather}\n";
        rig.Transport.WithFile(File, saved)
            .Expect(c => c.ToString().Contains("Remove-AppxPackage") && c.ToString().Contains(Store), Results.Fail("In use"))
            .Expect(c => c.ToString().Contains("Remove-AppxPackage"), _ =>
            {
                installed = Store;
                return Results.Ok();
            })
            .Expect("powershell.exe", [], _ => Results.Ok(installed));
        var cleanup = rig.Status.Cleanup!;
        await cleanup.RefreshAsync();
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
        await cleanup.ApplyAsync(cleanup.Choices());
        var removals = rig.Transport.Calls.Where(c => c.ToString().Contains("Remove-AppxPackage")).ToArray();
        removals.Should().HaveCount(2).And.NotContain(c => c.ToString().Contains(News));
        rig.Status.Message.Should().Contain("Microsoft Store").And.Contain("In use");
        rig.Status.Cleanup!.Counts.Should().Contain("3 selected").And.Contain("1 pending");
        rig.Transport.Files[File].Should().Be(saved);
    }

    [TestMethod]
    public async Task Cleanup_only_machine_has_no_fixes_or_ticks()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work", items: []);
        rig.Transport.WithFile(File, $"mode=automatic\n{Weather}\n").Expect("powershell.exe", [], Results.Ok(Weather));
        var status = rig.Status;
        await status.CheckAsync();
        status.Expand();
        status.MoveSelection(1);
        status.Selected.Should().BeOfType<CleanupAppRow>();
        await status.FixAllAsync();
        await status.ToggleTickAsync();
        status.PendingFix.Should().BeNull();
        status.Items.Should().BeEmpty();
        await status.RecheckSelectedAsync();
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
        rig.Transport.Files[File].Should().Be($"mode=automatic\n{Weather}\n");
    }

    [TestMethod]
    public async Task Mixed_preview_and_automatic_setup_need_explicit_all_account_consent()
    {
        const string copilot = "Microsoft.Copilot_8wekyb3d8bbwe";
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work", items: []);
        var products = "True\nO365HomePremRetail\nOneNoteFreeRetail";
        var installed = copilot;
        rig.Transport.Expect(c => c.ToString().Contains("/configure"), _ =>
        {
            products = "True\nOneNoteFreeRetail";
            return Results.Ok();
        }).Expect(c => c.ToString().Contains("ProductReleaseIds"), _ => Results.Ok(products))
            .Expect(c => c.ToString().Contains("Remove-AppxPackage"), _ =>
            {
                installed = "";
                return Results.Ok();
            }).Expect("powershell.exe", [], _ => Results.Ok(installed));
        var cleanup = rig.Status.Cleanup!;
        await cleanup.RefreshAsync();
        rig.Status.Selected = cleanup;
        rig.Status.Expand();
        rig.Status.Rows.OfType<CleanupAppRow>().Should().HaveCount(3);
        foreach (var row in rig.Status.Rows.OfType<CleanupAppRow>().Where(a => a.App.Family != "office:onenote"))
        {
            row.IsChecked = true;
        }

        cleanup.Counts.Should().Contain("2 selected");
        cleanup.Apps.Single(a => a.App.Family == "office:microsoft-365").Detail.Should().Contain("all accounts");
        cleanup.Apps.Single(a => a.App.Family == copilot).Detail.Should().Contain("tester only");
        await cleanup.SaveAsync(cleanup.Choices(), automatic: true, allAccounts: false);
        rig.Transport.Files[File].Should().Be($"mode=automatic\n{copilot}\noffice:microsoft-365\n");
        await cleanup.SaveAsync(cleanup.Choices(), automatic: true, allAccounts: true);
        var saved = rig.Transport.Files[File];
        saved.Should().Be($"mode=automatic-all-accounts\n{copilot}\noffice:microsoft-365\n");
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Invoke-WebRequest") || c.ToString().Contains("Remove-AppxPackage"));
        await cleanup.ApplyAsync(cleanup.Choices());
        cleanup.Counts.Should().Contain("0 pending");
        cleanup.Apps.Single(a => a.App.Installed).App.Family.Should().Be("office:onenote");
        rig.Transport.Files[File].Should().Be(saved);
        rig.Transport.Calls.Single(c => c.ToString().Contains("/configure")).ToString().Should().NotContain("OneNoteFreeRetail");
    }

    [TestMethod]
    public async Task Unknown_saved_families_are_reported_and_survive_clearing_visible_apps()
    {
        const string future = "Example.Future_other12345678";
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.WithFile(File, $"mode=automatic\n{Weather}\n{future}\n").Expect("powershell.exe", [], Results.Ok(Weather));
        var cleanup = rig.Status.Cleanup!;
        await cleanup.RefreshAsync();
        cleanup.CanEdit.Should().BeTrue();
        cleanup.Counts.Should().Contain("1 skipped");
        cleanup.Skipped.Should().Equal(future);
        cleanup.Apps.Should().ContainSingle().Which.App.Family.Should().Be(Weather);
        await cleanup.SaveAsync([], automatic: false, allAccounts: false);
        rig.Transport.Files[File].Should().Be($"mode=review\n{future}\n");
    }

    [TestMethod]
    public async Task Invalid_profile_scan_and_write_errors_are_visible_and_recoverable()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        var result = Results.Fail("Appx unavailable");
        rig.Transport.WithFile(File, "bad").Expect("powershell.exe", [], _ => result);
        var cleanup = rig.Status.Cleanup!;
        await cleanup.RefreshAsync();
        cleanup.Error.Should().Contain("exact package");
        rig.Transport.Calls.Should().BeEmpty();
        rig.Transport.WithFile(File, "");
        await cleanup.RefreshAsync();
        cleanup.Error.Should().Contain("Appx unavailable");
        result = Results.Ok();
        await cleanup.RefreshAsync();
        cleanup.Apps.Should().BeEmpty();
        cleanup.Error.Should().BeNull();
        result = Results.Ok(Weather);
        await cleanup.RefreshAsync();
        cleanup.Current!.IsChecked = true;
        rig.Transport.FailWrite = path => path == File;
        Func<Task> save = () => cleanup.SaveAsync(cleanup.Choices(), automatic: false, allAccounts: false);
        await save.Should().ThrowAsync<IOException>().WithMessage("*Can't write*");
        cleanup.Dirty.Should().BeTrue();
        rig.Transport.WithFile(File, News);
        await cleanup.RefreshAsync();
        cleanup.Error.Should().Contain("changed");
        cleanup.CanEdit.Should().BeFalse();
        await cleanup.RefreshAsync(discard: true);
        cleanup.Apps.Single(a => a.IsChecked).App.Family.Should().Be(News);
    }
}
