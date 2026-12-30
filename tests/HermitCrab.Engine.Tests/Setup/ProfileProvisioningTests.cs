using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class ProfileProvisioningTests
{
    private readonly string _source = Directory.CreateTempSubdirectory("hc-profile-").FullName;
    private readonly FakeTransport _machine = new();
    private const string Settings = """
        groups:
          tools:
            settings:
              macos:
                dock: { check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh }
            manual: { login: Sign in }
            wishes: { login: Automate it }
        profiles: { office: { includes: [tools] } }
        """;

    private sealed class Host(bool answer) : ISetupHost
    {
        public List<string> Lines { get; } = [];
        public void Say(string text) => Lines.Add(text);
        public bool Confirm(string question) => answer;
        public string? Choose(string question, IReadOnlyList<string> choices) => null;
        public bool HasTerminal => false;
        public string? Path { get; set; }
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_source, true);

    private void Put(string path, string content)
    {
        var file = Path.Combine(_source, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        _machine.WithFile(BackendResults.Combine(_source, path, _machine.Target), content);
    }

    private async Task<Workspace> Assign(string yaml, string overrides = "{}")
    {
        Put(SpecLoader.FileName, yaml);
        ProfileGeneration.Write(ProfileGeneration.Plan(_source, yaml, "office", _machine.Target.Os));
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "office", overrides: overrides);
        var review = await ProfileProvisioning.ReviewAsync(_machine, plan);
        await review.SaveAsync(review.Review);
        var loaded = await Workspace.LoadAsync(_machine, _source);
        loaded.Workspace.Should().NotBeNull(string.Join("\n", loaded.Diagnostics));
        return loaded.Workspace!;
    }

    [TestMethod]
    public async Task Loading_an_assigned_profile_does_not_execute_checks()
    {
        Put(".hermitcrab/settings/check.sh", "echo check");
        Put(".hermitcrab/settings/change.sh", "echo reviewed");
        await Assign(Settings);
        var before = _machine.Files;
        var implicitLoad = await Workspace.LoadAsync(_machine, _source);
        implicitLoad.Workspace!.Profile.Should().Be("office");
        _machine.Files.Should().BeEquivalentTo(before);
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Implicit_source_load_uses_only_the_assigned_profile_and_fails_closed_on_corrupt_fleet()
    {
        const string yaml = """
            groups:
              base: { cli: [{id: git, note: Version control.}] }
              other: { cli: [jq] }
            profiles:
              office: {includes: [base]}
              home: {includes: [other]}
            """;
        await Assign(yaml);
        _machine.Expect(c => c.Arguments.Contains("source-path"), Results.Ok(_source + "\n"));
        _machine.WithFile(_source + "/Brewfile", "brew \"unselected\"");
        var loaded = await Workspace.LoadAsync(_machine);
        loaded.Workspace!.RepoProfiles.Should().Equal("office", "home");
        loaded.Workspace!.Items.Single().Item.Note.Should().Be("Version control.");
        _machine.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("source-path");

        _machine.WithFile(FleetFile.PathFor(_source, _machine.Target), "manual: [\n");
        var before = _machine.Files;
        (await Workspace.LoadAsync(_machine, _source)).Workspace.Should().BeNull();
        _machine.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task Local_versions_bind_separately_and_do_not_change_shared_native_files()
    {
        var workspace = await Assign("""
            groups:
              tools:
                cli: [{id: git, stage: 10, setup-check: git-check}]
                toolchains:
                  python: {via: mise, versions: ["3.11"]}
            profiles: { office: { includes: [tools] } }
            """, """{toolchains: {python: {via: mise, versions: ["3.13", "3.14"], default: "3.14"}}}""");
        _machine.Calls.Should().BeEmpty();
        var versions = workspace.Items.Where(i => i.Kind == ItemKind.Toolchain).ToList();
        versions.Should().HaveCount(2);
        foreach (var item in versions)
        {
            item.Native!.Requested.Should().Equal(item.Item.Version!);
        }
        var git = workspace.Items.Single(i => i.Id == "git");
        git.Item.Stage.Should().Be(10);
        git.Native!.File.Should().Be(".hermitcrab/generated/office/macos/Brewfile");
        workspace.Composition!.Details.Should().Contain(line => line.Contains("git-check"));
        await workspace.InSourceAsync(w =>
        {
            var root = w.Context.SourceDirectory;
            _machine.Files[root + "/" + git.Native.File].Should().Contain("brew \"git\"");
            _machine.Files[root + "/.hermitcrab/generated/office/macos/config.toml"].Should().Contain("[\"3.14\", \"3.13\"]");
            _machine.Files[root + "/" + RepoSetup.PackageScriptName + ".sh.tmpl"].Should().Contain("brew bundle");
            return Task.FromResult(0);
        });
        File.ReadAllText(Path.Combine(_source, ".hermitcrab/generated/office/macos/config.toml")).Should().Contain("3.11");
    }

    [TestMethod]
    public async Task Unassigned_and_stale_sources_cannot_trigger_setup_or_fall_back_to_native_discovery()
    {
        const string yaml = "groups: {x: {cli: [git]}}\nprofiles: {office: {includes: [x]}}";
        Put(SpecLoader.FileName, yaml);
        var host = new Host(true);
        var run = new SetupRun(_machine, host);
        var options = new SetupOptions(Source: _source, Yes: true);
        (await run.RunAsync(options)).Should().Be(SetupRun.NoRepo);
        var workspace = await Assign(yaml);
        Put(".hermitcrab/generated/office/macos/Brewfile", "edited");
        (await run.RunAsync(options)).Should().Be(SetupRun.NoRepo);
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.Composition!.RequireCurrentAsync());
        _machine.Calls.Should().BeEmpty();
        File.ReadAllText(Path.Combine(_source, ".hermitcrab/generated/office/macos/Brewfile")).Should().Be("edited");
    }

    [TestMethod]
    public async Task Cancel_is_read_only_then_failed_setup_rechecks_and_resumes_from_the_selected_source()
    {
        Put(".hermitcrab/settings/check.sh", "echo check");
        Put(".hermitcrab/settings/change.sh", "echo reviewed");
        Put(".chezmoiscripts/run_unrelated.sh", "unrelated");
        var workspace = await Assign(Settings);
        var options = new SetupOptions(Source: _source);
        var before = _machine.Files;
        (await new SetupRun(_machine, new Host(false)).RunAsync(options)).Should().Be(SetupRun.Left);
        _machine.Calls.Should().BeEmpty();
        _machine.Files.Should().BeEquivalentTo(before);
        var setting = workspace.Items.Single(i => i.Kind == ItemKind.Setting);
        var script = setting.Item.Apply!;
        var attempts = 0;
        var checks = 0;
        _machine.Expect(c => c.Arguments.Any(a => a.Contains("check.sh")), c =>
        {
            checks++;
            _machine.Files[c.WorkingDirectory + "/.hermitcrab/settings/check.sh"].Should().Be("echo check");
            return attempts >= 2 ? Results.Ok() : Results.Fail("drift");
        }).Expect(c => c.Arguments.Contains("status"), Results.Ok())
          .Expect(c => c.Arguments.Contains("managed"), Results.Ok(script + "\n"))
          .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState":{},"scriptState":{}}"""))
          .Expect(c => c.Arguments.Contains("delete"), Results.Ok())
          .Expect(c => c.Arguments.Contains("apply"), c =>
          {
              var root = c.Arguments.SkipWhile(a => a != "--source").Skip(1).First();
              root.Should().NotBe(_source);
              _machine.Files[root + "/" + script].Should().Contain("echo reviewed");
              _machine.Files.Should().NotContainKey(root + "/.chezmoiscripts/run_unrelated.sh");
              return ++attempts == 1 ? Results.Fail("interrupted") : Results.Ok();
          });

        var host = new Host(true);
        var run = new SetupRun(_machine, host);
        (await run.RunAsync(options)).Should().Be(SetupRun.Left);
        (await run.RunAsync(options)).Should().Be(SetupRun.Done);
        checks.Should().BeGreaterThanOrEqualTo(4);
        attempts.Should().Be(2);
        host.Lines.Should().Contain(s => s.Contains("echo reviewed")).And.Contain(s => s.Contains("Profile office"));
        var fleet = await FleetFile.LoadAsync(_machine, _source);
        fleet.State!.Results.Keys.Should().Contain(["manual.login", "wishes.login"]);
        fleet.State.Results[setting.Id].State.Should().Be(ItemState.Ok);
    }

    [TestMethod]
    public async Task Bulk_consent_never_runs_an_administrator_or_manual_action()
    {
        const string yaml = """
            groups:
              base:
                settings: { windows: { long-paths: true } }
                manual: { vpn: Sign in }
                dotfiles: [.gitconfig]
            profiles: { office: { includes: [base] } }
            """;
        _machine.Target = _machine.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        Put(SpecLoader.FileName, yaml);
        Put("dot_gitconfig", "fixture");
        var local = new LocalTransport();
        var pins = await ProfileSettings.PlanAsync(local, _source);
        await ProfileSettings.AcceptAsync(local, _source, pins.ReviewHash!);
        var workspace = await Assign(yaml);
        var admin = workspace.Items.Single(i => i.Kind == ItemKind.Setting);
        MachineSetting.Matches(admin.Item, TargetOs.Windows).Should().BeTrue();
        var applied = false;
        _machine.Expect(c => c.Arguments.Contains("status"), c => Results.Ok(!applied && c.Arguments.Contains("--exclude=scripts") ? " A .gitconfig\n" : ""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState":{},"scriptState":{}}"""))
            .Expect(c => c.Arguments.Contains("apply"), c =>
            {
                var path = c.Arguments.SkipWhile(a => a != "--source").Skip(1).First();
                _machine.Files.Keys.Should().NotContain(p => p.StartsWith(path) && p.Contains("run_"));
                applied = true;
                return Results.Ok();
            })
            .Expect(c => true, Results.Fail("administrator needed"));
        var host = new Host(true);
        var run = new SetupRun(_machine, host);
        await run.MachineAsync(workspace, new SetupOptions(Yes: true));
        applied.Should().BeTrue();
        _machine.Calls.Should().NotContain(c => c.Executable.Contains("reg.exe") || c.Arguments.Contains("Sign in"));
        host.Lines.Should().Contain(s => s.Contains("administrator"));
    }

    [TestMethod]
    public async Task Concurrent_fleet_timestamp_is_preserved()
    {
        var w = await Assign("groups: {a: {manual: {login: Continue}}}\nprofiles: {office: {includes: [a]}}");
        var changed = w.Context.Fleet with { CheckedAt = DateTimeOffset.UnixEpoch };
        await FleetFile.SaveAsync(_machine, _source, changed);
        var result = new ItemResult(w.Items.Single(), ItemState.Manual, "Continue");
        await Assert.ThrowsAsync<IOException>(() => w.RecordAsync([result], DateTimeOffset.UtcNow));
        (await FleetFile.LoadAsync(_machine, _source)).State!.CheckedAt.Should().Be(DateTimeOffset.UnixEpoch);
    }

    [TestMethod]
    public async Task A_switch_during_a_check_rejects_results_and_even_a_no_op_record()
    {
        Put(".hermitcrab/settings/check.sh", "echo check");
        Put(".hermitcrab/settings/change.sh", "echo reviewed");
        var workspace = await Assign(Settings + "\n");
        var changed = await MachineAssignment.PlanAsync(_machine, _source, "office", ["manual.login"]);
        _machine.Hold(c => c.Arguments.Any(a => a.Contains("check.sh")), async _ =>
        {
            await MachineAssignment.SaveAsync(_machine, changed, changed.Review);
            return Results.Ok();
        });
        var shown = new List<string>();
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var row in workspace.CheckAsync())
            {
                shown.Add(row.Id);
            }
        });
        shown.Should().BeEmpty();
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.RecordAsync([], DateTimeOffset.UtcNow));
        _machine.Files.Should().NotContainKey(FleetFile.PathFor(_source, _machine.Target));
    }

    [TestMethod]
    public async Task Unattended_yes_does_not_approve_a_folder_move()
    {
        _machine.Target = _machine.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        var workspace = await Assign("""
            groups: {work: {folders: {documents: 'C:\New\Documents'}}}
            profiles: {office: {includes: [work]}}
            """);
        _machine.Expect(c => c.Executable == "pwsh", Results.Ok("documents=C:\\Old\\Documents\n"))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok())
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState":{},"scriptState":{}}"""))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(HermitCrab.Engine.Folders.WindowsFolders.SourcePath + "\n"));
        var host = new Host(true);
        var result = await new SetupRun(_machine, host).MachineAsync(workspace, new SetupOptions(Yes: true));
        result.Should().Be(SetupRun.Left);
        host.Lines.Should().Contain(line => line.Contains(@"C:\Old\Documents") && line.Contains(@"C:\New\Documents"));
        _machine.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains("delete"));
    }
}
