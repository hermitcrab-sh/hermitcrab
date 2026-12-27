using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class WindowsAppCleanupTests
{
    private const string ListPath = @"/repo\windows-cleanup.txt";
    private const string News = "Microsoft.BingNews_8wekyb3d8bbwe";
    private const string Weather = "Microsoft.BingWeather_8wekyb3d8bbwe";
    private const string Preview = "Preview selection";

    private sealed class Host(params string[] choices) : ISetupHost
    {
        private readonly Queue<string> _choices = new(choices);
        public List<string> Lines { get; } = [];
        public bool HasTerminal { get; init; } = true;
        public string? Path { get; set; }
        public bool OffersWindowsCleanup => true;
        public bool Review { get; init; } = true;
        public bool Save { get; init; }
        public bool Automatic { get; init; }
        public string? Remove { get; init; }

        public void Say(string text) => Lines.Add(text);

        public bool Confirm(string question)
        {
            Lines.Add(question);
            return question.StartsWith("Review optional") ? Review
                : question.StartsWith("Save this selection") ? Save
                : question.StartsWith("Automatically remove") ? Automatic
                : Remove is not null && question.StartsWith($"Remove {Remove} for tester only?");
        }

        public string? Choose(string question, IReadOnlyList<string> options)
        {
            Lines.AddRange(options);
            return _choices.TryDequeue(out var next) ? options.Single(o => o == next) : null;
        }
    }

    [TestMethod]
    public async Task Snapshot_keeps_absent_choices_but_rejects_removing_them_or_using_another_scan()
    {
        var transport = Machine(Results.Ok($"{Weather}\nMicrosoft.BingNews_other12345678")).WithFile(ListPath, News);
        var workspace = new Workspace(Context(transport), [], []);
        var inventory = await WindowsAppCleanup.InspectAsync(workspace);
        inventory.Apps.Should().HaveCount(2);
        var absent = inventory.Apps.Single(a => a.Saved);
        absent.Family.Should().Be(News);
        absent.Installed.Should().BeFalse();
        var fresh = await WindowsAppCleanup.InspectAsync(workspace);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.RemoveAsync(absent));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.RemoveAsync(fresh.Apps.Single(a => a.Installed)));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.SaveAsync(fresh.Apps, false));
        transport.WithFile(ListPath, "mode=automatic\n" + News);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.SaveAsync(inventory.Apps, false));
        transport.Files[ListPath].Should().Be("mode=automatic\n" + News);
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Snapshot_refuses_non_desktop_windows_before_scanning()
    {
        var transport = Machine();
        transport.Target = transport.Target with { Session = SessionKind.Ssh };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            WindowsAppCleanup.InspectAsync(new Workspace(Context(transport), [], [])));
        transport.Calls.Should().BeEmpty();
    }

    private static FakeTransport Machine(CliResult? scan = null, CliResult? remove = null)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        return transport.Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState":{},"scriptState":{}}"""))
            .Expect(c => c.Executable == "chezmoi", Results.Ok())
            .Expect(IsRemoval, remove ?? Results.Ok())
            .Expect(c => c.ToString().Contains("Get-AppxPackage"), scan ?? Results.Ok($"{News}\r\n{Weather}\r\n"));
    }

    private static bool IsRemoval(CommandRequest command) => command.ToString().Contains("Remove-AppxPackage");

    private static Task<int> Setup(FakeTransport transport, Host host, bool yes = false) =>
        new SetupRun(transport, host).MachineAsync(new Workspace(Context(transport), [], []), new SetupOptions(Yes: yes));

    [TestMethod]
    [DataRow(TargetOs.Windows, SessionKind.Desktop, true, true)]
    [DataRow(TargetOs.Windows, SessionKind.Desktop, false, false)]
    [DataRow(TargetOs.Windows, SessionKind.Ssh, true, false)]
    [DataRow(TargetOs.Linux, SessionKind.Desktop, true, false)]
    [DataRow(TargetOs.MacOS, SessionKind.Desktop, true, false)]
    public async Task Unattended_or_unsupported_setup_never_offers_or_scans(TargetOs os, SessionKind session, bool terminal, bool yes)
    {
        var transport = Machine().WithFile(ListPath, News);
        transport.Target = transport.Target with { Os = os, Session = session };
        var host = new Host(Preview) { HasTerminal = terminal, Remove = "Microsoft News" };
        (await Setup(transport, host, yes)).Should().Be(SetupRun.Done);
        host.Lines.Should().NotContain(s => s.StartsWith("Review optional"));
        transport.Calls.Should().NotContain(c => c.ToString().Contains("AppxPackage"));
    }

    [TestMethod]
    public async Task Declining_review_never_scans_even_with_a_saved_list()
    {
        var transport = Machine().WithFile(ListPath, Weather);
        var host = new Host { Review = false };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(s => s.StartsWith("Review optional"));
        transport.Calls.Should().NotContain(c => c.ToString().Contains("AppxPackage"));
    }

    [TestMethod]
    public async Task Cancel_discards_edits_and_never_removes()
    {
        var transport = Machine().WithFile(ListPath, News);
        var host = new Host("[x] Microsoft News", "[ ] Weather", "Cancel cleanup") { Save = true, Remove = "Weather" };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        transport.Files[ListPath].Should().Be(News);
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Can_save_a_preview_without_removing_and_must_confirm_each_app_again()
    {
        var transport = Machine();
        var preview = new Host("[ ] Weather", "[ ] Microsoft News", Preview) { Save = true };
        (await Setup(transport, preview)).Should().Be(SetupRun.Done);
        transport.Files[ListPath].Should().Be($"mode=review\n{News}\n{Weather}\n");
        transport.Calls.Where(IsRemoval).Should().BeEmpty();

        var host = new Host(Preview) { Remove = "Weather" };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        var firstPrompt = host.Lines.FindIndex(s => s.StartsWith("Remove Microsoft News for tester"));
        var before = host.Lines.Take(firstPrompt).ToList();
        before.Should().Contain(s => s.Contains(News));
        before.Should().Contain(s => s.Contains(Weather));
        var command = transport.Calls.Single(IsRemoval);
        command.Executable.Should().Be("powershell.exe");
        command.Arguments.Last().Should().Contain(Weather).And.NotContain(News).And.Contain("PackageFullName");
        transport.Calls.Should().NotContain(c => c.ToString().Contains("-AllUsers") || c.ToString().Contains("-User ") || c.ToString().Contains("Provisioned"));
    }

    [TestMethod]
    public async Task Unknown_or_unavailable_entries_cannot_be_removed()
    {
        var transport = Machine(Results.Ok(Weather + "\nMicrosoft.Unknown_8wekyb3d8bbwe\n"))
            .WithFile(ListPath, News);
        var host = new Host(Preview) { Remove = "Microsoft News" };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(s => s.Contains("Skip (unavailable)") && s.Contains(News));
        host.Lines.Should().NotContain(s => s.Contains("Microsoft.Unknown") || s.StartsWith("Remove "));
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_failed_scan_stops_before_selection()
    {
        var transport = Machine(Results.Fail("Appx unavailable"));
        var host = new Host(Preview);
        (await Setup(transport, host)).Should().Be(SetupRun.Left);
        host.Lines.Last().Should().Contain("Appx unavailable");
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Failed_removal_is_named_and_setup_reports_it()
    {
        var transport = Machine(remove: Results.Fail("App is in use")).WithFile(ListPath, Weather);
        var host = new Host(Preview) { Remove = "Weather" };
        (await Setup(transport, host)).Should().Be(SetupRun.Left);
        host.Lines.Should().Contain(s => s.Contains("Weather") && s.Contains("App is in use"));
        host.Lines.Last().Should().Contain("1 failed");
    }

    [TestMethod]
    public async Task PowerShell_matches_one_removable_family_and_refuses_a_changed_inventory()
    {
        var transport = Machine().WithFile(ListPath, Weather);
        (await Setup(transport, new Host(Preview) { Remove = "Weather" })).Should().Be(SetupRun.Done);
        var scan = transport.Calls.Single(c => c.ToString().Contains("Get-AppxPackage") && !IsRemoval(c));
        var remove = transport.Calls.Single(IsRemoval);
        scan.Arguments.Last().Should().NotContain("-Name ");
        remove.Arguments.Last().Should().Contain("Get-AppxPackage -Name 'Microsoft.BingWeather'");

        // Exercise the pipeline with pwsh on any OS. Neither Windows cmdlet is invoked.
        const string fixture = """
            function Get-TestPackage {
                [CmdletBinding()] param([ValidateSet('Main')] $PackageTypeFilter, [ValidateSet('Microsoft.BingWeather')] $Name)
                [pscustomobject]@{PackageFamilyName='Microsoft.BingWeather_8wekyb3d8bbwe';PackageFullName='protected';NonRemovable=$true}
                [pscustomobject]@{PackageFamilyName='Microsoft.BingWeather_other';PackageFullName='different';NonRemovable=$false}
                if ($installed) {
                    [pscustomobject]@{PackageFamilyName='Microsoft.BingWeather_8wekyb3d8bbwe';PackageFullName='exact';NonRemovable=$false}
                }
            }
            function Remove-TestPackage {
                [CmdletBinding()] param([string] $Package)
                Write-Output "Removed $Package"
            }
            """;
        static Task<CliResult> Run(CommandRequest command, bool installed)
        {
            var script = command.Arguments.Last().Replace("Get-AppxPackage", "Get-TestPackage").Replace("Remove-AppxPackage", "Remove-TestPackage");
            return new LocalTransport().RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command",
                fixture + "\n$installed = $" + installed + "\n" + script));
        }

        var inventory = await Run(scan, true);
        if (inventory.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows cleanup pipeline needs pwsh.");
        }

        inventory.Ok.Should().BeTrue(inventory.Stderr);
        inventory.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Should().Equal("Microsoft.BingWeather_other", Weather);
        var exact = await Run(remove, true);
        exact.Ok.Should().BeTrue(exact.Stderr);
        exact.Stdout.Trim().Should().Be("Removed exact");
        var changed = await Run(remove, false);
        changed.Ok.Should().BeFalse();
        changed.Stderr.Should().Contain("App selection changed");
        changed.Stdout.Should().BeEmpty();
    }

    [TestMethod]
    public void Catalog_has_groups_and_explicit_warnings_for_manual_apps()
    {
        WindowsAppCatalog.Apps.Should().HaveCount(161);
        WindowsAppCatalog.Apps.Select(a => a.Category).Should().Contain(["Gaming", "Productivity", "Entertainment", "Microsoft apps", "OEM software"]);
        WindowsAppCatalog.Apps.Where(a => a.Manual).Should().NotBeEmpty().And.OnlyContain(a => !string.IsNullOrWhiteSpace(a.Warning));
        WindowsAppCatalog.Find("Microsoft.BingWeather_other12345678").Should().BeNull();
        WindowsAppCatalog.Find("Microsoft.Edge_8wekyb3d8bbwe").Should().BeNull();
        WindowsAppCatalog.Find("Microsoft.Copilot_8wekyb3d8bbwe").Should().BeNull();
        WindowsAppCatalog.Find("Microsoft.OneDrive_8wekyb3d8bbwe").Should().BeNull();
        WindowsAppCatalog.Find("Microsoft.MicrosoftPCManager_8wekyb3d8bbwe")!.Title.Should().Be("PC Manager");
    }

    [TestMethod]
    public async Task Categories_keep_selections_and_show_impact_in_preview_and_confirmation()
    {
        const string game = "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe";
        var transport = Machine(Results.Ok($"{game}\n{Weather}\n"));
        var warning = WindowsAppCatalog.Find(game)!.Warning!;
        var host = new Host("Gaming (0/1 selected)", $"[ ] Game Bar {warning}", "Back to categories",
            "Microsoft apps (0/1 selected)", "[ ] Weather", Preview);
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain("Gaming (1/1 selected)");
        host.Lines.Should().Contain(s => s.Contains(game) && s.Contains(warning));
        host.Lines.Should().Contain(s => s.StartsWith("Remove Game Bar for tester") && s.Contains(warning));
        host.Lines.Should().Contain(s => s.Contains(Weather));
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_fresh_machine_uses_only_the_repo_profile_including_automatic_mode()
    {
        var transport = Machine().WithFile(@"/repo\.chezmoiignore", "fleet/**\n");
        var work = new Workspace(Context(transport) with { Profile = "work" }, [], []);
        var host = new Host("[ ] Weather", Preview) { Save = true, Automatic = true };
        (await new SetupRun(transport, host).ReviewWindowsAppsAsync(work)).Should().Be(SetupRun.Done);
        const string file = @"/repo\windows-cleanup.work.txt";
        transport.Files[file].Should().Be("mode=automatic\n" + Weather + "\n");
        transport.Files[@"/repo\.chezmoiignore"].Should().Be("fleet/**\nwindows-cleanup.work.txt\n");
        transport.Calls.Where(IsRemoval).Should().BeEmpty();

        // Only the file in the repo travels. Another desktop, different user, no local preferences.
        var second = Machine().WithFile(file, transport.Files[file]);
        second.Target = second.Target with { User = "alex", HomeDirectory = @"D:\Users\alex", Hostname = "new-pc" };
        var later = new Host { HasTerminal = false };
        var home = new Workspace(Context(second) with { Profile = "home" }, [], []);
        (await new SetupRun(second, later).MachineAsync(home, new SetupOptions(Yes: true))).Should().Be(SetupRun.Done);
        second.Calls.Where(IsRemoval).Should().BeEmpty();
        var replica = new Workspace(Context(second) with { Profile = "work" }, [], []);
        (await new SetupRun(second, later).MachineAsync(replica, new SetupOptions(Yes: true))).Should().Be(SetupRun.Done);
        later.Lines.Should().Contain(s => s.Contains("Applying windows-cleanup.work.txt for alex only"));
        second.Calls.Single(IsRemoval).ToString().Should().Contain(Weather).And.NotContain(News);
    }

    [TestMethod]
    public async Task Automatic_cleanup_skips_absent_and_manual_only_apps_and_keeps_the_saved_choices()
    {
        const string store = "Microsoft.WindowsStore_8wekyb3d8bbwe";
        var text = $"mode=automatic\n{News}\n{Weather}\n{store}\n";
        var transport = Machine(Results.Ok($"{Weather}\n{store}")).WithFile(ListPath, text);
        var host = new Host { HasTerminal = false };
        (await Setup(transport, host, yes: true)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(s => s.Contains("Skip (unavailable)") && s.Contains(News));
        host.Lines.Should().Contain(s => s.Contains("Skip (review required)") && s.Contains(store));
        transport.Calls.Single(IsRemoval).ToString().Should().Contain(Weather).And.NotContain(store);
        transport.Files[ListPath].Should().Be(text);
    }

    [TestMethod]
    [DataRow("Microsoft.BingWeather_*")]
    [DataRow("anything")]
    [DataRow("mode=review")]
    [DataRow("mode=unknown")]
    public async Task Invalid_config_refuses_the_entire_batch(string invalid)
    {
        var transport = Machine().WithFile(ListPath, $"mode=automatic\n{Weather}\n{invalid}");
        (await Setup(transport, new Host(), yes: true)).Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.ToString().Contains("AppxPackage"));
    }

    [TestMethod]
    public async Task Standalone_review_never_auto_applies_and_can_change_the_repo_to_review_only()
    {
        var transport = Machine().WithFile(ListPath, $"mode=automatic\n{Weather}\n");
        var workspace = new Workspace(Context(transport), [], []);
        var review = new Host(Preview) { Save = true };
        (await new SetupRun(transport, review).ReviewWindowsAppsAsync(workspace)).Should().Be(SetupRun.Done);
        transport.Files[ListPath].Should().Be($"mode=review\n{Weather}\n");
        transport.Calls.Should().NotContain(c => c.Executable == "chezmoi");
        (await Setup(transport, new Host(), yes: true)).Should().Be(SetupRun.Done);
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }
}
