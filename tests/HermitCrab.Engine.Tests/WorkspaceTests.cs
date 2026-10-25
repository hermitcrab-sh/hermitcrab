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
