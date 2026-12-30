using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileChecklistTests
{
    private const string Source = "/repo";
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Fleet = "/repo/fleet/test-mac.yaml";
    private const string Yaml = """
        groups:
          first:
            manual: { updates: Check OS updates, login: Sign in }
            wishes: { login: Automate sign-in }
          work:
            manual: { login: Sign in, vpn: Connect VPN }
          empty: {}
        profiles:
          office:
            includes: [first, work, empty]
            excludes: [manual.updates]
            overrides:
              manual: { login: Use work account, extra: Register device }
          home: { includes: [first] }
        """;

    private static async Task<FakeTransport> AssignAsync(FakeTransport? fake = null, string profile = "office",
        string[]? exclude = null, string? overrides = null)
    {
        fake ??= new FakeTransport().WithFile(Spec, Yaml);
        var plan = await MachineAssignment.PlanAsync(fake, Source, profile, exclude, overrides);
        plan.Selection.Problem.Should().BeNull();
        await MachineAssignment.SaveAsync(fake, plan, plan.Review);
        return fake;
    }

    [TestMethod]
    public async Task Checklist_uses_the_runtime_hostname_for_read_write_and_revalidation()
    {
        var fake = new FakeTransport().WithFile(Spec, "manual: {login: Sign in}");
        fake.Target = fake.Target with { Hostname = "test-mac.local" };
        var runtimeHost = "test-mac";
        fake.WithFile(Fleet, FleetFile.Serialize(new FleetState(runtimeHost).Tick("manual.login", new DateOnly(2026, 1, 1))));
        var list = await ProfileChecklist.OpenAsync(fake, Source, null, _ => Task.FromResult(runtimeHost), CancellationToken.None);
        list.Completed.Should().Be(1);
        list = await list.SetAsync("manual.login", false);
        fake.Files[Fleet].Should().NotContain("manual.login");
        runtimeHost = "other-host";
        await Assert.ThrowsAsync<InvalidOperationException>(() => list.SetAsync("manual.login", true));
        fake.Files.Keys.Should().BeEquivalentTo(Spec, Fleet);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Direct_profile_tasks_and_authored_overrides_have_distinct_origins()
    {
        const string yaml = """
            profiles:
              office:
                manual: {login: Sign in}
                overrides: {wishes: {login: Automate sign-in}}
              home: {manual: {login: Sign in}}
            """;
        var fake = new FakeTransport().WithFile(Spec, yaml);
        (await ProfileChecklist.OpenAsync(fake, Source)).CanEdit.Should().BeFalse();
        await AssignAsync(fake);
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        list.Groups.Single(g => g.Name == "Profile tasks").Items.Single().Entry.Key.Should().Be("manual.login");
        list.Items.Single(i => i.Entry.Key == "manual.login").Origin.Should().BeEmpty();
        list.Groups.Single(g => g.Name == "Profile overrides").Items.Single().Origin.Should().Contain("Override");
        (await ProfileChecklist.OpenAsync(fake, Source, "home")).CanEdit.Should().BeFalse();
        (await list.SetAsync("manual.login", true)).Completed.Should().Be(1);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_real_default_profile_and_a_flat_file_cannot_share_pending_ticks()
    {
        const string named = "profiles: {default: {manual: {login: Sign in}}}";
        const string flat = "manual: {login: Sign in}";
        var fake = await AssignAsync(new FakeTransport().WithFile(Spec, named), "default");
        var original = await ProfileChecklist.OpenAsync(fake, Source);
        original.CanEdit.Should().BeTrue();
        original.IsFlat.Should().BeFalse();
        fake.WithFile(Spec, flat);
        await Assert.ThrowsAsync<InvalidOperationException>(() => original.SetAsync("manual.login", true));
        var pending = await ProfileChecklist.OpenAsync(fake, Source);
        pending.IsFlat.Should().BeTrue();
        pending.CanEdit.Should().BeTrue();
        fake.WithFile(Spec, named);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending.SetAsync("manual.login", true));
        fake.Files.Should().NotContainKey(Fleet);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Shared_tasks_have_one_tick_all_contributors_and_separate_wishes()
    {
        var fake = await AssignAsync();
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        list.Items.Select(i => i.Entry.Key).Should().BeEquivalentTo("manual.login", "manual.vpn", "wishes.login", "manual.extra");
        list.Groups.Select(g => g.Name).Should().Equal("first", "work", "empty", "Profile overrides");
        list.Groups.Select(g => g.Items.Count).Should().Equal(2, 2, 0, 1);
        var shared = list.Items.Single(i => i.Entry.Key == "manual.login");
        shared.Entry.Value.Should().Be("Use work account");
        shared.Origin.Should().Contain("first, work").And.Contain("Override");
        fake.Files.Should().NotContainKey(Fleet);

        list = await list.SetAsync("manual.login", true);
        list.Completed.Should().Be(1);
        list.Groups.Select(g => g.Completed).Should().Equal(1, 1, 0, 0);
        list = await list.SetAsync("wishes.login", true);
        list = await list.SetAsync("manual.login", false);
        list.Completed.Should().Be(1);
        var fleet = (await FleetFile.LoadAsync(fake, Source)).State!;
        fleet.Manual.Keys.Should().Equal("wishes.login");
        fleet.Manual["wishes.login"].On.Should().NotBeNull();
        fake.Files[Fleet].Should().NotContain("Automate");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Completion_follows_the_key_on_one_host_across_wording_and_profile_changes()
    {
        var fake = await AssignAsync();
        var office = await ProfileChecklist.OpenAsync(fake, Source);
        await office.SetAsync("manual.login", true);
        fake.WithFile(Spec, Yaml.Replace("Use work account", "Use company identity"));
        (await ProfileChecklist.OpenAsync(fake, Source)).Completed.Should().Be(1);
        var first = fake.Target;
        fake.Target = first with { Hostname = "LAPTOP" };
        var laptop = await ProfileChecklist.OpenAsync(fake, Source);
        laptop.Completed.Should().Be(0);
        await laptop.SetAsync("manual.vpn", true);
        fake.Files["/repo/fleet/laptop.yaml"].Should().Contain("manual.vpn").And.NotContain("manual.login");
        fake.Files[Fleet].Should().Contain("manual.login").And.NotContain("manual.vpn");
        fake.Target = first;
        await AssignAsync(fake, "home");
        var home = await ProfileChecklist.OpenAsync(fake, Source);
        home.Items.Single(i => i.Done).Entry.Value.Should().Be("Sign in");
        await office.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<InvalidOperationException>();
        await AssignAsync(fake);
        (await ProfileChecklist.OpenAsync(fake, Source)).Completed.Should().Be(1);
    }

    [TestMethod]
    public async Task Unassigned_inactive_conflicting_and_unrelated_sources_are_read_only()
    {
        var fake = new FakeTransport().WithFile(Spec, Yaml).WithFile("/other/hermitcrab.yaml", Yaml);
        var before = fake.Files;
        var unassigned = await ProfileChecklist.OpenAsync(fake, Source, "office");
        unassigned.CanEdit.Should().BeFalse();
        fake.Files.Should().BeEquivalentTo(before);
        await AssignAsync(fake);
        var inactive = await ProfileChecklist.OpenAsync(fake, Source, "home");
        var other = await ProfileChecklist.OpenAsync(fake, "/other");
        fake.WithFile(Spec, Yaml.Replace("login: Use work account, ", "")
            .Replace("Sign in, vpn", "Different, vpn"));
        var conflict = await ProfileChecklist.OpenAsync(fake, Source);
        conflict.HasErrors.Should().BeTrue();
        conflict.Preview.Diagnostics.Should().Contain(d => d.Message.Contains("Conflicting choices"));
        before = fake.Files;
        foreach (var list in new[] { unassigned, inactive, other, conflict })
        {
            list.CanEdit.Should().BeFalse();
            await list.Invoking(l => l.SetAsync("manual.login", true)).Should().ThrowAsync<InvalidOperationException>();
        }

        fake.Files.Should().BeEquivalentTo(before);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Exclusions_and_machine_overrides_are_rechecked_before_writing()
    {
        var fake = await AssignAsync();
        var old = await ProfileChecklist.OpenAsync(fake, Source);
        await AssignAsync(fake, exclude: ["manual.vpn"], overrides: "{ manual: { login: Local sign-in } }");
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        list.Items.Single(i => i.Entry.Key == "manual.login").Entry.Value.Should().Be("Local sign-in");
        foreach (var key in new[] { "manual.updates", "manual.vpn", "login", "apps.login" })
        {
            await list.Invoking(l => l.SetAsync(key, true)).Should().ThrowAsync<InvalidOperationException>();
        }

        await old.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<InvalidOperationException>();
        await old.Invoking(l => l.SetAsync("manual.login", true)).Should().ThrowAsync<InvalidOperationException>();
        fake.Files.Should().NotContainKey(Fleet);
    }

    [TestMethod]
    public async Task Stale_checklists_merge_unrelated_edits_and_keep_legacy_state()
    {
        var fake = await AssignAsync();
        var a = await ProfileChecklist.OpenAsync(fake, Source);
        var b = await ProfileChecklist.OpenAsync(fake, Source);
        fake.WithFile(Fleet, """
            host: test-mac
            checked: 2026-10-22T13:30:15Z
            manual: { legacy: done, manual.vpn: 2025-01-01 }
            results: { git: missing }
            left-out: { cask: [zoom] }
            """);
        await Task.WhenAll(a.SetAsync("manual.login", true), b.SetAsync("wishes.login", true));
        fake.FailWrite = _ => true;
        await a.SetAsync("manual.vpn", true);
        var state = (await FleetFile.LoadAsync(fake, Source)).State!;
        state.Manual.Keys.Should().BeEquivalentTo("legacy", "manual.login", "wishes.login", "manual.vpn");
        state.Manual["manual.vpn"].On.Should().Be(new DateOnly(2025, 1, 1));
        state.Results["git"].State.Should().Be(ItemState.Missing);
        state.CheckedAt.Should().Be(new DateTimeOffset(2026, 10, 22, 13, 30, 15, TimeSpan.Zero));
        state.LeftOut.Should().Contain("cask:zoom");
    }

    [TestMethod]
    public async Task A_concurrent_edit_after_the_refresh_is_detected_before_the_write()
    {
        var fake = await AssignAsync();
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        const string changed = "manual: { legacy: done }";
        var reads = 0;
        fake.FailRead = path =>
        {
            if (path == Fleet && ++reads == 2)
            {
                fake.WithFile(path, changed);
            }

            return false;
        };
        await list.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<IOException>().WithMessage("*Concurrent*");
        fake.Files[Fleet].Should().Be(changed);
    }

    [TestMethod]
    public async Task A_corrupt_assignment_and_a_changed_host_block_an_open_checklist()
    {
        var fake = await AssignAsync();
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        var original = fake.Target;
        fake.Target = original with { Hostname = "other-host" };
        await list.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<InvalidOperationException>();
        fake.Target = original;
        fake.WithFile("/Users/tester/.config/chezmoi/chezmoi.toml", "[data]\nprofile = [");
        (await ProfileChecklist.OpenAsync(fake, Source)).Problem.Should().NotBeNull();
        await list.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<InvalidOperationException>();
        fake.Files.Keys.Should().NotContain(k => k.Contains("/fleet/"));
    }

    [TestMethod]
    [DataRow("manual: [")]
    [DataRow("left-out: { cask: [zoom, { nested: value }] }")]
    [DataRow("manual: { legacy: someday }")]
    [DataRow("results: { git: unexpected }")]
    [DataRow("host: other-machine")]
    [DataRow("manual: { a: done }\n---\nmanual: { b: done }")]
    [DataRow("future: { keep: me }")]
    public async Task Never_overwrite_an_unreadable_or_lossy_fleet_file(string text)
    {
        var fake = await AssignAsync();
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        fake.WithFile(Fleet, text);
        await list.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<InvalidDataException>();
        fake.Files[Fleet].Should().Be(text);
    }

    [TestMethod]
    public async Task A_save_refuses_to_truncate_a_hand_edited_check_time()
    {
        const string precise = "checked: 2026-10-22T13:30:15.456Z";
        var fake = await AssignAsync();
        fake.WithFile(Fleet, precise);
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        await list.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<InvalidDataException>();
        fake.Files[Fleet].Should().Be(precise);
    }

    [TestMethod]
    [DataRow(Source)]
    [DataRow(Spec)]
    [DataRow("/repo/fleet")]
    [DataRow(Fleet)]
    public async Task Links_are_rejected_even_when_added_after_open(string path)
    {
        var fake = await AssignAsync();
        var list = await ProfileChecklist.OpenAsync(fake, Source);
        fake.WithLink(path);
        await list.Invoking(l => l.SetAsync("manual.vpn", true)).Should().ThrowAsync<IOException>();
        fake.Files.Should().NotContainKey(Fleet);
    }

    [TestMethod]
    public async Task Windows_target_uses_its_own_separator_and_never_uses_a_device_name()
    {
        var fake = new FakeTransport().WithFile(@"C:\repo\hermitcrab.yaml", Yaml);
        fake.Target = fake.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\test", Hostname = "Office-PC" };
        var plan = await MachineAssignment.PlanAsync(fake, @"C:\repo", "office");
        await MachineAssignment.SaveAsync(fake, plan, plan.Review);
        var list = await ProfileChecklist.OpenAsync(fake, @"C:\repo");
        await list.SetAsync("manual.login", true);
        fake.Files.Should().ContainKey(@"C:\repo\fleet\office-pc.yaml");
        fake.Target = fake.Target with { Hostname = "CON" };
        await fake.Invoking(t => ProfileChecklist.OpenAsync(t, @"C:\repo")).Should().ThrowAsync<IOException>();
    }
}
