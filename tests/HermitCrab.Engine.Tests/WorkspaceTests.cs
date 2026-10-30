using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class WorkspaceTests
{
    private static bool Chezmoi(CommandRequest c, string verb) => c.Arguments.Contains(verb);

    private static FakeTransport Repo(string? spec = null) =>
        Register(new FakeTransport()
            .Expect(c => Chezmoi(c, "source-path"), Results.Ok("/repo\n"))
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".zshrc\n"))
            .WithFile("/repo/Brewfile", "brew \"git\"\n")
            .WithFile("/repo/configuration.dsc.yaml", Fixture.Read("winget/configuration.dsc.yaml")), spec);

    private static FakeTransport Register(FakeTransport transport, string? spec) =>
        spec is null ? transport : transport.WithFile("/repo/hermitcrab.yaml", spec);

    [TestMethod]
    public async Task Loads_the_spec_and_every_native_file_from_the_repo_chezmoi_names()
    {
        var load = await Workspace.LoadAsync(Repo("items:\n  - id: git\n    kind: package\n    backend: brew\n    note: Version control.\n"));

        load.Diagnostics.Should().BeEmpty();
        var workspace = load.Workspace!;
        workspace.Context.SourceDirectory.Should().Be("/repo");
        workspace.Items.Select(i => i.Id).Should().Equal("git", ".zshrc", "Git.Git", "Microsoft.PowerShell", "jqlang.jq");
        workspace.Items[0].Item.Note.Should().Be("Version control.");
    }

    [TestMethod]
    public async Task A_repo_without_a_spec_still_lists_its_native_files_with_a_warning()
    {
        var load = await Workspace.LoadAsync(Repo());

        load.Workspace!.Items.Should().HaveCount(5);
        load.Diagnostics.Should().ContainSingle().Which.Message.Should().Be("No hermitcrab.yaml in /repo; showing only what the native files list.");
    }

    [TestMethod]
    public async Task An_invalid_spec_or_fleet_file_stops_the_load()
    {
        var badSpec = await Workspace.LoadAsync(Repo("items:\n  - id: a\n    kind: gadget\n"));
        badSpec.Workspace.Should().BeNull();
        badSpec.Source.Should().Be("/repo/hermitcrab.yaml");

        var badFleet = Repo().WithFile("/repo/fleet/test-mac.yaml", "manual: [\n");
        (await Workspace.LoadAsync(badFleet)).Workspace.Should().BeNull("saving over an unreadable fleet file would erase its ticks");
    }

    [TestMethod]
    public async Task Without_chezmoi_the_repo_must_be_named()
    {
        var load = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.NotStarted()));

        load.Workspace.Should().BeNull();
        load.Diagnostics.Single().Message.Should().Be("Couldn't find the spec repo: chezmoi isn't installed. Pass --source to name it.");

        var named = await Workspace.LoadAsync(new FakeTransport().Expect(_ => true, Results.NotStarted()), "/elsewhere");
        named.Workspace!.Context.SourceDirectory.Should().Be("/elsewhere");
        named.Diagnostics.Select(d => d.Message).Should().Contain("Dotfiles aren't listed: chezmoi isn't installed here (couldn't start it).");
    }

    [TestMethod]
    public async Task HermitCrabs_own_files_are_not_dotfiles_and_a_missing_chezmoiignore_is_flagged()
    {
        var transport = new FakeTransport()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".zshrc\nBrewfile\nhermitcrab.yaml\nfleet/test-mac.yaml\n"))
            .WithFile("/repo/Brewfile", "brew \"git\"\n");

        var load = await Workspace.LoadAsync(transport, "/repo");

        load.Workspace!.Items.Select(i => i.Id).Should().Equal(".zshrc", "git");
        load.Diagnostics.Select(d => d.Message).Should().Contain(
            "chezmoi manages HermitCrab's own files as dotfiles (Brewfile, hermitcrab.yaml, fleet/test-mac.yaml). " +
            "Add hermitcrab.yaml, Brewfile, configuration.dsc.yaml and fleet/** to .chezmoiignore.");
    }

    [TestMethod]
    public async Task Ticking_saves_the_fleet_file_and_the_workspace_sees_it_at_once()
    {
        var transport = Repo("items:\n  - id: signin\n    kind: manual\n  - id: folder\n    kind: wish\n");
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
var on = new DateOnly(2026, 10, 29);

        (await workspace.TickAsync("signin", on)).Should().BeTrue();
        (await workspace.TickAsync("folder", on)).Should().BeTrue();
        (await workspace.TickAsync("signin", on)).Should().BeFalse("already ticked that day: nothing to write");

        workspace.Context.Fleet.IsTicked("signin").Should().BeTrue();
        transport.Files["/repo/fleet/test-mac.yaml"].Should().Contain("  signin: 2026-10-29\n").And.Contain("  folder: 2026-10-29\n");

        (await workspace.UntickAsync("folder")).Should().BeTrue();
        workspace.Context.Fleet.IsTicked("folder").Should().BeFalse();
        (await Workspace.LoadAsync(transport)).Workspace!.Context.Fleet.IsTicked("signin").Should().BeTrue("it was saved, not just held");
    }

    [TestMethod]
    public async Task Only_manual_steps_and_wishes_can_be_ticked()
    {
        var workspace = (await Workspace.LoadAsync(Repo())).Workspace!;

        await FluentActions.Awaiting(() => workspace.TickAsync("git", new DateOnly(2026, 10, 29)))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("`git` isn't a manual step or wish, so it can't be ticked.");
        await FluentActions.Awaiting(() => workspace.TickAsync("no-such-item", new DateOnly(2026, 10, 29)))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [TestMethod]
    public async Task A_tick_and_a_check_written_at_once_both_survive()
    {
        var transport = Repo("items:\n  - id: signin\n    kind: manual\n");
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
        var results = workspace.Items.Select(i => new ItemResult(i, ItemState.Ok, "")).ToList();
        transport.WriteDelay = TimeSpan.FromMilliseconds(200);   // so the two writes truly overlap

        await Task.WhenAll(
            Task.Run(() => workspace.TickAsync("signin", new DateOnly(2026, 10, 29))),
            Task.Run(() => workspace.RecordAsync(results, DateTimeOffset.UnixEpoch)));

        var saved = (await Workspace.LoadAsync(transport)).Workspace!.Context.Fleet;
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
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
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
        (await Workspace.LoadAsync(onBranch)).Workspace!.Revision!.ToString().Should().Be("main@4f2a1c");
        onBranch.Calls.First(c => c.Executable == "git").Arguments.Should().StartWith(["-C", "/repo"]);

        var detached = Repo().Expect(c => c.Executable == "git" && c.Arguments.Contains("rev-parse"), Results.Ok("4f2a1c\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("branch"), Results.Ok(""));
        (await Workspace.LoadAsync(detached)).Workspace!.Revision!.ToString().Should().Be("4f2a1c");

        var notGit = Repo().Expect(c => c.Executable == "git", Results.Fail("fatal: not a git repository"));
        (await Workspace.LoadAsync(notGit)).Workspace!.Revision.Should().BeNull();
    }

    [TestMethod]
    public async Task A_recheck_sees_a_tick_made_moments_before()
    {
        var workspace = (await Workspace.LoadAsync(Repo("items:\n  - id: signin\n    kind: manual\n"))).Workspace!;
        var signin = workspace.Items.Single(i => i.Id == "signin");

        (await workspace.CheckAsync([signin]).ToListAsync()).Single().State.Should().Be(ItemState.Manual);
        await workspace.TickAsync("signin", new DateOnly(2026, 10, 29));
        (await workspace.CheckAsync([signin]).ToListAsync()).Single().State.Should().Be(ItemState.Ok);
    }

    [TestMethod]
    public async Task Recording_skips_the_write_when_only_the_timestamp_would_change()
    {
        var transport = Repo();
        var workspace = (await Workspace.LoadAsync(transport)).Workspace!;
        var results = workspace.Items.Select(i => new ItemResult(i, ItemState.Ok, "")).ToList();

        (await workspace.RecordAsync(results, DateTimeOffset.UnixEpoch)).Should().BeTrue();
        transport.Files.Should().ContainKey("/repo/fleet/test-mac.yaml");

        var reloaded = (await Workspace.LoadAsync(transport)).Workspace!;
        (await reloaded.RecordAsync(results, DateTimeOffset.UtcNow)).Should().BeFalse("nothing changed but the time");
        (await reloaded.RecordAsync([results[0] with { State = ItemState.Drifted }, .. results.Skip(1)], DateTimeOffset.UtcNow)).Should().BeTrue();
    }
}
