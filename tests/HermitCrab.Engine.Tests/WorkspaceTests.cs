using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class WorkspaceTests
{
    private static FakeTransport Repo() => new FakeTransport()
        .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo\n"))
        .WithFile("/repo/Brewfile", "brew \"git\"\n")
        .WithFile("/repo/.chezmoiscripts/run_once_old.sh", "echo unexpected");

    [TestMethod]
    [DataRow(true, "items: []")]
    [DataRow(false, "items:\n  - {id: danger, kind: setting, check: run-it}")]
    [DataRow(true, "groups: {}\nprofiles: {work: {includes: []}}\nitems: []")]
    [DataRow(false, "items: []")]
    public async Task Obsolete_sources_stop_before_any_commands_other_than_source_discovery(bool implicitSource, string yaml)
    {
        var transport = Repo().WithFile("/repo/hermitcrab.yaml", yaml)
            .WithFile("/Users/tester/.config/chezmoi/chezmoi.toml", "[data]\nprofile = 'work'\n");
        var before = transport.Files;
        transport.FailRead = path => path != "/repo/hermitcrab.yaml";
        var load = await Workspace.LoadAsync(transport, implicitSource ? null : "/repo");
        load.Workspace.Should().BeNull();
        load.Source.Should().Be("/repo/hermitcrab.yaml");
        load.Diagnostics.Single().Message.Should().Contain("items:").And.Contain("groups:").And.Contain("profiles:");
        transport.Calls.Should().HaveCount(implicitSource ? 1 : 0);
        transport.Calls.Any(c => c.Arguments.Contains("source-path")).Should().Be(implicitSource);
        transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task Native_files_alone_cannot_be_a_workspace()
    {
        var transport = Repo();
        var before = transport.Files;
        var load = await Workspace.LoadAsync(transport);
        load.Workspace.Should().BeNull();
        load.Diagnostics.Single().Message.Should().Contain("hermitcrab.yaml").And.Contain("groups and profiles");
        transport.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("source-path");
        transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task Prompt_data_does_not_grant_consent_to_check_a_profile()
    {
        var transport = Repo().WithFile("/repo/hermitcrab.yaml", ProfileEditor.Blank)
            .WithFile("/Users/tester/.config/chezmoi/chezmoi.toml", "[data]\nprofile = 'personal'\n");
        var load = await Workspace.LoadAsync(transport, "/repo");
        load.Workspace.Should().BeNull();
        load.Diagnostics.Single().Message.Should().Contain("assign");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Without_chezmoi_the_repo_must_be_named()
    {
        var load = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.NotStarted()));

        load.Workspace.Should().BeNull();
        load.Diagnostics.Single().Message.Should().Be("Couldn't find the spec repo: chezmoi isn't installed. Pass --source to name it.");
        load.ChezmoiNotFound.Should().BeTrue("on Windows, status and fix then read the PATH again");

        var answered = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.Fail("chezmoi: no source directory")));
        answered.Workspace.Should().BeNull();
        answered.ChezmoiNotFound.Should().BeFalse("chezmoi ran; the PATH wouldn't change its answer");

        var named = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.NotStarted()), "/elsewhere");
        named.Workspace.Should().BeNull();
        named.Diagnostics.Single().Message.Should().Contain("/elsewhere");
    }

    private static async Task<Workspace> Resolved(FakeTransport transport)
    {
        var state = (await FleetFile.LoadAsync(transport, "/repo")).State!;
        var items = BuildCatalog([
            new("signin", ItemKind.Manual),
            new("folder", ItemKind.Wish),
            new("git", ItemKind.Package) { Backend = PackageBackend.Brew },
            new(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" },
        ]);
        return new Workspace(Context(transport, state), items, []);
    }

    [TestMethod]
    public async Task Ticking_saves_the_fleet_file_and_the_workspace_sees_it_at_once()
    {
        var transport = Repo();
        var workspace = await Resolved(transport);
        var on = new DateOnly(2026, 10, 29);

        (await workspace.TickAsync("signin", on)).Should().BeTrue();
        (await workspace.TickAsync("folder", on)).Should().BeTrue();
        (await workspace.TickAsync("signin", on)).Should().BeFalse("already ticked that day: nothing to write");

        workspace.Context.Fleet.IsTicked("signin").Should().BeTrue();
        transport.Files["/repo/fleet/test-mac.yaml"].Should().Contain("  signin: 2026-10-29\n").And.Contain("  folder: 2026-10-29\n");

        (await workspace.UntickAsync("folder")).Should().BeTrue();
        workspace.Context.Fleet.IsTicked("folder").Should().BeFalse();
        (await Resolved(transport)).Context.Fleet.IsTicked("signin").Should().BeTrue("it was saved, not just held");
    }

    [TestMethod]
    public async Task Only_manual_steps_and_wishes_can_be_ticked()
    {
        var workspace = await Resolved(Repo());

        await FluentActions.Awaiting(() => workspace.TickAsync("git", new DateOnly(2026, 10, 29)))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("`git` isn't a manual step or wish, so it can't be ticked.");
        await FluentActions.Awaiting(() => workspace.TickAsync("no-such-item", new DateOnly(2026, 10, 29)))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [TestMethod]
    public async Task A_tick_and_a_check_written_at_once_both_survive()
    {
        var transport = Repo();
        var workspace = await Resolved(transport);
        var results = workspace.Items.Select(i => new ItemResult(i, ItemState.Ok, "")).ToList();
        transport.WriteDelay = TimeSpan.FromMilliseconds(200);   // so the two writes truly overlap

        await Task.WhenAll(
            Task.Run(() => workspace.TickAsync("signin", new DateOnly(2026, 10, 29))),
            Task.Run(() => workspace.RecordAsync(results, DateTimeOffset.UnixEpoch)));

        var saved = (await Resolved(transport)).Context.Fleet;
        saved.IsTicked("signin").Should().BeTrue();
        saved.LastResult("git").Should().NotBeNull();
    }

    [TestMethod]
    public async Task Fixes_run_one_at_a_time_and_stream_their_output()
    {
        var running = 0;
        var mostAtOnce = 0;
        var transport = Repo().Expect(c => c.Arguments.Contains("apply"), _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref mostAtOnce, now);
            Thread.Sleep(200);   // a chezmoi apply that takes a while
            Interlocked.Decrement(ref running);
            return Results.Ok("(e2e) caps mapped\nwrote ~/.zshrc\n");
        });
        var workspace = await Resolved(transport);
        var zshrc = workspace.Items.Single(i => i.Id == ".zshrc");
        var plan = new HermitCrab.Engine.Fix.FixPlan(
            [new HermitCrab.Engine.Fix.FixAction("Overwrite ~/.zshrc", "/Users/tester/.zshrc", [], [zshrc])], []);
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();

        var outcomes = await Task.WhenAll(
            Task.Run(() => workspace.ApplyFixAsync(plan, lines.Enqueue)),
            Task.Run(() => workspace.ApplyFixAsync(plan, lines.Enqueue)));

        outcomes.Should().OnlyContain(o => o.Ok);
        mostAtOnce.Should().Be(1, "two chezmoi apply runs must never overlap");
        lines.Should().Equal("(e2e) caps mapped", "wrote ~/.zshrc", "(e2e) caps mapped", "wrote ~/.zshrc");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    [TestMethod]
    public async Task The_spec_repos_branch_and_commit_are_read_from_git()
    {
        var onBranch = Repo().Expect(c => c.Executable == "git" && c.Arguments.Contains("rev-parse"), Results.Ok("4f2a1c\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("branch"), Results.Ok("main\n"));
        (await SourceRevision.ReadAsync(onBranch, "/repo"))!.ToString().Should().Be("main@4f2a1c");
        onBranch.Calls.First(c => c.Executable == "git").Arguments.Should().StartWith(["-C", "/repo"]);

        var detached = Repo().Expect(c => c.Executable == "git" && c.Arguments.Contains("rev-parse"), Results.Ok("4f2a1c\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("branch"), Results.Ok(""));
        (await SourceRevision.ReadAsync(detached, "/repo"))!.ToString().Should().Be("4f2a1c");

        var notGit = Repo().Expect(c => c.Executable == "git", Results.Fail("fatal: not a git repository"));
        (await SourceRevision.ReadAsync(notGit, "/repo")).Should().BeNull();
    }

    [TestMethod]
    public async Task A_recheck_sees_a_tick_made_moments_before()
    {
        var workspace = await Resolved(Repo());
        var signin = workspace.Items.Single(i => i.Id == "signin");

        (await workspace.CheckAsync([signin]).ToListAsync()).Single().State.Should().Be(ItemState.Manual);
        await workspace.TickAsync("signin", new DateOnly(2026, 10, 29));
        (await workspace.CheckAsync([signin]).ToListAsync()).Single().State.Should().Be(ItemState.Ok);
    }

    [TestMethod]
    public async Task Recording_skips_the_write_when_only_the_timestamp_would_change()
    {
        var transport = Repo();
        var workspace = await Resolved(transport);
        var results = workspace.Items.Select(i => new ItemResult(i, ItemState.Ok, "")).ToList();

        (await workspace.RecordAsync(results, DateTimeOffset.UnixEpoch)).Should().BeTrue();
        transport.Files.Should().ContainKey("/repo/fleet/test-mac.yaml");

        var reloaded = await Resolved(transport);
        (await reloaded.RecordAsync(results, DateTimeOffset.UtcNow)).Should().BeFalse("nothing changed but the time");
        (await reloaded.RecordAsync([results[0] with { State = ItemState.Drifted }, .. results.Skip(1)], DateTimeOffset.UtcNow)).Should().BeTrue();
    }
}
