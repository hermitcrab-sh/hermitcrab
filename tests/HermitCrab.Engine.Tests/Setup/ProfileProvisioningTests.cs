using System.Text.Json.Nodes;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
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

    private sealed class Host(bool answer, bool terminal = false) : ISetupHost
    {
        public List<string> Lines { get; } = [];
        public void Say(string text) => Lines.Add(text);
        public bool Confirm(string question) => answer;
        public string? Choose(string question, IReadOnlyList<string> choices) => null;
        public bool HasTerminal => terminal;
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
        var loaded = await Workspace.LoadAsync(_machine, _source, allowComposition: true);
        loaded.Workspace.Should().NotBeNull(string.Join("\n", loaded.Diagnostics));
        return loaded.Workspace!;
    }

    [TestMethod]
    [DataRow("", null, null)]
    [DataRow(", setup-check: mine, setup-launch: start", "mine", "start")]
    public async Task Profile_recipe_resolves_only_for_reviewed_checks_and_respects_overrides(string extra, string? check, string? launch)
    {
        var runtime = await Assign("profiles: {office: {apps: [{id: cask:tailscale-app, recipe: tailscale@1" + extra + "}]}}");
        var item = runtime.Items.Single(i => i.Id == "tailscale-app");
        item.Item.Recipe.Should().Be(new LibraryRef("tailscale", 1));
        item.Recipe.Should().NotBeNull();
        item.SetupCheck.Should().Be(check ?? item.Recipe!.Check);
        item.SetupLaunch.Should().Be(launch ?? "open -a Tailscale");
        runtime.Composition!.CanCheckOnLaunch(item).Should().BeFalse();
        runtime.Composition.Details.Should().Contain($"  Setup check: {item.SetupCheck}").And.Contain($"  Launch: {item.SetupLaunch}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.CheckBuiltInsAsync([item], CancellationToken.None));
    }

    [TestMethod]
    public async Task Profile_recipe_requires_a_version_and_never_substitutes_a_missing_pin()
    {
        const string yaml = "profiles: {office: {apps: [{id: cask:tailscale-app, recipe: tailscale}]}}";
        ProfileComposer.Preview(yaml, "office", TargetOs.MacOS).Diagnostics.Should().Contain(d => d.Severity == DiagnosticSeverity.Error);
        var runtime = await Assign(yaml.Replace("recipe: tailscale", "recipe: tailscale@999", StringComparison.Ordinal));
        var item = runtime.Items.Single(i => i.Id == "tailscale-app");
        item.RecipeProblem.Should().Contain("999");
        item.SetupCheck.Should().BeNull();
        item.SetupLaunch.Should().BeNull();
    }

    [TestMethod]
    public async Task Built_in_checks_use_the_workspace_checker_and_refuse_commands_even_in_a_mixed_selection()
    {
        var runtime = await Assign("profiles: {office: {cli: [git, {id: ripgrep, setup-check: verify-ripgrep}]}}");
        var workspace = new Workspace(runtime.Context, runtime.Items, runtime.Diagnostics, checker: new Checker([]))
        {
            Composition = runtime.Composition,
        };
        var git = runtime.Items.Single(i => i.Id == "git");
        var results = await workspace.CheckBuiltInsAsync([git], CancellationToken.None);
        results.Single().Summary.Should().Be("HermitCrab can't check package items yet.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.CheckBuiltInsAsync(runtime.Items, CancellationToken.None));
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Machine_override_keeps_command_review_even_when_its_pin_matches()
    {
        const string yaml = "profiles: {office: {settings: {macos: {dock-autohide: true}}}}";
        Put(SpecLoader.FileName, yaml);
        var pins = await ProfileSettings.PlanAsync(_machine, _source, library: LibraryLoader.BuiltIn);
        Put(ProfileSettings.FileName, pins.LockJson!);
        var runtime = await Assign(yaml, "settings: {macos: {dock-autohide: true}}");
        var review = await runtime.Composition!.ReviewSettingFixAsync(runtime.Items.Single());
        review.Automatic.Should().BeFalse();
        review.Direct.Should().BeFalse();
        review.BuiltIn.Should().BeNull();
        review.Change.Should().Contain("defaults write");
        _machine.WithFile(SettingUndo.Folder(_machine.Target) + "/com.apple.dock.autohide", "absent\n");
        (await runtime.Composition.ReviewSettingUndoAsync(runtime.Items.Single())).Eligible.Should().BeFalse();
    }

    [TestMethod]
    [DataRow("check")]
    [DataRow("set")]
    [DataRow("version")]
    [DataRow("description")]
    public async Task Only_an_exact_embedded_definition_can_supply_an_automatic_read(string field)
    {
        Put(SpecLoader.FileName, "settings: {macos: {dock-autohide: true, show-hidden-files: true}}");
        var plan = await ProfileSettings.PlanAsync(_machine, _source, library: LibraryLoader.BuiltIn);
        var json = JsonNode.Parse(plan.LockJson!)!;
        var dock = json["pins"]![0]!["definition"]!;
        dock["id"]!.GetValue<string>().Should().Be("dock-autohide");
        dock[field] = field == "version" ? JsonValue.Create(999) : JsonValue.Create(dock[field] + "; echo untrusted");
        Put(ProfileSettings.FileName, json.ToJsonString());
        var assignment = await MachineAssignment.PlanAsync(_machine, _source);
        var review = await ProfileProvisioning.ReviewForChecksAsync(_machine, assignment, CancellationToken.None);
        var runtime = await review.LoadAsync(CancellationToken.None);
        var finder = runtime.Items.Single(i => i.Id == "show-hidden-files");
        review.CanCheckOnLaunch(finder).Should().BeTrue();
        review.CanCheckWithoutReview(finder).Should().BeFalse();
        review.CanCheckOnLaunch(finder with { Item = finder.Item with { Check = "echo replacement" } }).Should().BeFalse();
        var changed = runtime.Items.Single(i => i.Id == "dock-autohide");
        review.CanCheckOnLaunch(changed).Should().BeFalse();
        var fix = await review.ReviewSettingFixAsync(changed);
        fix.BuiltIn.Should().BeNull();
        fix.Direct.Should().BeFalse();
        if (field is "check" or "set")
        {
            (field == "check" ? fix.Check : fix.Change).Should().Contain("echo untrusted");
        }
        var known = await review.ReviewSettingFixAsync(finder);
        known.BuiltIn!.Title.Should().Contain("Show hidden files");
        known.Direct.Should().BeTrue();
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.CheckBuiltInsAsync(runtime.Items, CancellationToken.None));
        _machine.Calls.Should().BeEmpty();
        _machine.Expect("/usr/bin/defaults", ["read", "com.apple.finder", "AppleShowAllFiles"], Results.Ok("1\n"));
        (await runtime.CheckBuiltInsAsync([finder], CancellationToken.None)).Single().State.Should().Be(ItemState.Ok);
        _machine.Calls.Should().ContainSingle();
    }

    [TestMethod]
    public async Task Unpinned_reads_require_the_typed_choice_and_a_local_session()
    {
        _machine.Target = _machine.Target with { Session = SessionKind.Ssh };
        Put(SpecLoader.FileName, """
            settings:
              macos: {dock-autohide: 'true', keyboard-repeat-delay-standard: false, show-hidden-files: true}
              windows: {show-file-extensions: true}
            """);
        var assignment = await MachineAssignment.PlanAsync(_machine, _source);
        var checks = await ProfileProvisioning.ReviewForChecksAsync(_machine, assignment, CancellationToken.None);
        var runtime = await checks.LoadAsync(CancellationToken.None);
        runtime.Items.Should().ContainSingle().Which.Id.Should().Be("show-hidden-files");
        (await runtime.CheckBuiltInsAsync(runtime.Items, CancellationToken.None)).Single().State.Should().Be(ItemState.CantCheckHere);
        _machine.Calls.Should().BeEmpty();
        _machine.Files.Should().ContainSingle();
    }

    [TestMethod]
    public async Task A_changed_pin_during_a_read_invalidates_the_result_even_when_the_command_is_unchanged()
    {
        Put(SpecLoader.FileName, "settings: {macos: {dock-autohide: true}}");
        var pins = await ProfileSettings.PlanAsync(_machine, _source, library: LibraryLoader.BuiltIn);
        Put(ProfileSettings.FileName, pins.LockJson!);
        var assignment = await MachineAssignment.PlanAsync(_machine, _source);
        var checks = await ProfileProvisioning.ReviewForChecksAsync(_machine, assignment, CancellationToken.None);
        var runtime = await checks.LoadAsync(CancellationToken.None);
        _machine.Expect("/usr/bin/defaults", ["read", "com.apple.dock", "autohide"], _ =>
        {
            var json = JsonNode.Parse(pins.LockJson!)!;
            json["pins"]![0]!["definition"]!["description"] = "Edited";
            Put(ProfileSettings.FileName, json.ToJsonString());
            return Results.Ok("1");
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.CheckBuiltInsAsync(runtime.Items, CancellationToken.None));
        _machine.Calls.Should().ContainSingle();
    }

    [TestMethod]
    public async Task Direct_reads_compare_the_entire_value_and_report_a_timeout_as_a_failed_check()
    {
        Put(SpecLoader.FileName, "settings: {macos: {dock-autohide: true, show-hidden-files: true}}");
        var assignment = await MachineAssignment.PlanAsync(_machine, _source);
        var checks = await ProfileProvisioning.ReviewForChecksAsync(_machine, assignment, CancellationToken.None);
        var runtime = await checks.LoadAsync(CancellationToken.None);
        _machine.Expect("/usr/bin/defaults", ["read", "com.apple.dock", "autohide"], Results.Ok("10\n"));
        _machine.Expect("/usr/bin/defaults", ["read", "com.apple.finder", "AppleShowAllFiles"],
            CliResult.Failed(CliFailure.TimedOut, "1", ""));
        var results = await runtime.CheckBuiltInsAsync(runtime.Items, CancellationToken.None);
        results.Single(r => r.Id == "dock-autohide").State.Should().Be(ItemState.Drifted);
        results.Single(r => r.Id == "show-hidden-files").State.Should().Be(ItemState.CheckFailed);
        _machine.Files.Should().ContainSingle();
        _machine.Calls.Should().OnlyContain(c => c.Executable == "/usr/bin/defaults" && c.WorkingDirectory == "/");
    }

    [TestMethod]
    public async Task Missing_pins_allow_only_built_in_checks_and_cannot_authorize_a_full_run_or_snapshot()
    {
        Put(SpecLoader.FileName, """
            apps: [cask:dropbox, {id: cask:firefox, setup-check: verify-browser}]
            settings: {macos: {keyboard-repeat-delay-standard: true}}
            """);
        var assignment = await MachineAssignment.PlanAsync(_machine, _source);
        await Assert.ThrowsAsync<InvalidDataException>(() => ProfileProvisioning.ReviewAsync(_machine, assignment));
        var checks = await ProfileProvisioning.ReviewForChecksAsync(_machine, assignment, CancellationToken.None);
        checks.MissingPins.Should().Equal("settings.macos.keyboard-repeat-delay-standard");
        checks.SimpleCaskName(["dropbox"]).Should().BeNull();
        await Assert.ThrowsAsync<InvalidOperationException>(() => checks.SaveAsync(checks.Review));
        var workspace = await checks.LoadAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.CheckBuiltInsAsync(workspace.Items, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.InSourceAsync(_ => Task.FromResult(true)));
        await Assert.ThrowsAsync<InvalidDataException>(() => ProfileProvisioning.OpenReviewedAsync(_machine, _source, checks.Review));
        var result = new ItemResult(workspace.Items.First(), ItemState.Ok, "partial");
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.RecordAsync([result], DateTimeOffset.UtcNow));
        _machine.Calls.Should().BeEmpty();
        _machine.Files.Should().ContainSingle();
    }

    [TestMethod]
    public async Task Flat_source_stages_without_shared_outputs_or_assignment_and_maps_runtime_ids()
    {
        const string yaml = """
            apps: [vscode]
            cli: [git]
            toolchains: {python: {via: mise, versions: ["3.13", "3.14"], default: "3.14"}}
            """;
        Put(SpecLoader.FileName, yaml);
        Put(".chezmoiscripts/run_unrelated.sh", "not selected");
        _machine.WithFile("/Users/tester/.config/chezmoi/chezmoi.toml", "unrelated");
        var before = _machine.Files;
        var editor = (await Workspace.LoadForEditingAsync(_machine, _source, yaml)).Workspace!;
        (await Workspace.LoadAsync(_machine, _source)).Workspace.Should().BeNull();
        var load = await Workspace.LoadAsync(_machine, _source, allowComposition: true);
        load.Workspace.Should().NotBeNull(string.Join("\n", load.Diagnostics));
        var runtime = load.Workspace!;
        runtime.HasProfiles.Should().BeFalse();
        runtime.CompositionYaml.Should().Be(yaml);
        var review = runtime.Composition!;
        review.IsFlat.Should().BeTrue();
        await Assert.ThrowsAsync<InvalidDataException>(() => review.SaveAsync(review.Review));
        var app = runtime.Items.Single(i => i.Id == "visual-studio-code");
        editor.EditingKeyFor(app).Should().Be("apps.vscode");
        editor.EditingKeyFor(runtime.Items.Single(i => i.Id == "mise")).Should().BeNull();
        var versions = runtime.Items.Where(i => i.Kind == ItemKind.Toolchain).ToList();
        versions.Select(i => i.Id).Should().BeEquivalentTo("toolchains.python.3.13", "toolchains.python.3.14");
        versions.Select(editor.EditingKeyFor).Should().Equal("toolchains.python", "toolchains.python");
        var row = versions.First();
        editor.EditingKeyFor(row with { Item = row.Item with { Version = "3" } }).Should().BeNull();
        editor.EditingKeyFor(row with { Item = row.Item with { Os = [TargetOs.Windows] } }).Should().BeNull();
        var ambiguous = await Workspace.LoadForEditingAsync(_machine, _source, "apps: [vscode, 'cask:visual-studio-code']");
        ambiguous.Workspace!.EditingKeyFor(app).Should().BeNull();
        await runtime.InSourceAsync(w =>
        {
            var root = w.Context.SourceDirectory;
            _machine.Files[root + "/" + app.Native!.File].Should().Contain("cask \"visual-studio-code\"");
            var selector = _machine.Files[root + "/dot_config/mise/config.toml.tmpl"];
            selector.Should().NotContain(".profile").And.Contain("config.toml");
            _machine.Files[root + "/.hermitcrab/generated/default/macos/config.toml"].Should().Contain("[\"3.14\", \"3.13\"]");
            _machine.Files.Should().NotContainKey(root + "/.chezmoiscripts/run_unrelated.sh");
            return Task.FromResult(0);
        });
        _machine.Files.Should().BeEquivalentTo(before);
        Directory.Exists(Path.Combine(_source, ".hermitcrab/generated")).Should().BeFalse();
        Put("dot_config/mise/config.toml", "[tools]");
        await Assert.ThrowsAsync<InvalidDataException>(() => review.RequireCurrentAsync());
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Only_a_single_plain_flat_cask_gets_the_install_offer()
    {
        Put(SpecLoader.FileName, """
            apps:
              - cask:firefox
              - cask:dropbox
              - {id: cask:slack, stage: 2}
              - {id: cask:browser, setup-check: verify-browser, setup-launch: start-browser}
              - cask:owner/tap/editor
              - cask:visual-studio-code
            cli: [git]
            """);
        var profile = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        profile.SimpleCaskName(["firefox"]).Should().Be("Firefox");
        profile.SimpleCaskName(["dropbox"]).Should().Be("Dropbox");
        profile.SimpleCaskName(["visual-studio-code"]).Should().Be("Visual Studio Code");
        profile.SimpleCaskName(["firefox", "dropbox"]).Should().BeNull();
        foreach (var id in new[] { "slack", "browser", "owner/tap/editor", "git", "unknown" })
        {
            profile.SimpleCaskName([id]).Should().BeNull();
        }
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Fix_handoff_accepts_exactly_one_complete_declaration_from_the_reviewed_source()
    {
        const string yaml = """
            apps: [vscode]
            cli: [git]
            toolchains: {python: {via: mise, versions: ["3.13", "3.14"], default: "3.14"}}
            """;
        Put(SpecLoader.FileName, yaml);
        var runtime = (await Workspace.LoadAsync(_machine, _source, allowComposition: true)).Workspace!;
        var review = runtime.Composition!.Review;
        Task<Workspace> Open(params string[] ids) => ProfileProvisioning.OpenReviewedAsync(_machine, _source, review, ids);
        const string older = "toolchains.python.3.13", newer = "toolchains.python.3.14";
        await Open("git");
        await Open("visual-studio-code");
        await Open(newer, older);
        await Assert.ThrowsAsync<InvalidDataException>(() => Open());
        await Assert.ThrowsAsync<InvalidDataException>(() => Open("git", "visual-studio-code"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Open("git", "unknown"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Open("mise"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(newer));
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(newer, older, older));
        await Assert.ThrowsAsync<InvalidDataException>(() => Open(newer, older, "git"));

        var editor = (await Workspace.LoadForEditingAsync(_machine, _source, yaml)).Workspace!;
        var row = runtime.Items.Single(i => i.Id == older);
        editor.CoversFix([.. runtime.Items, row], [newer, older]).Should().BeFalse();
        editor.CoversFix([.. runtime.Items, row with { Item = row.Item with { Id = "extra" } }], [newer, older]).Should().BeFalse();
        editor.EditingKeyFor(row with { Native = row.Native! with { Requested = ["3.14"] } }).Should().BeNull();
        editor.EditingKeyFor(row with { Native = row.Native! with { Id = "node" } }).Should().BeNull();
        Put(SpecLoader.FileName, "apps: [vscode, 'cask:visual-studio-code']");
        var other = (await Workspace.LoadAsync(_machine, _source, allowComposition: true)).Workspace!;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProfileProvisioning.OpenReviewedAsync(_machine, _source, other.Composition!.Review, ["visual-studio-code"]));
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Setup_and_fix_handoffs_reject_missing_swapped_or_stale_reviews_before_commands()
    {
        const string yaml = "cli: [git]";
        Put(SpecLoader.FileName, yaml);
        Put("other/" + SpecLoader.FileName, yaml);
        var other = Path.Combine(_source, "other");
        var review = (await Workspace.LoadAsync(_machine, _source, allowComposition: true)).Workspace!.Composition!.Review;
        var swapped = (await Workspace.LoadAsync(_machine, other, allowComposition: true)).Workspace!.Composition!.Review;
        var setup = new SetupRun(_machine, new Host(false, terminal: true));
        (await setup.MachineFromHandoffAsync(_source, null)).Should().Be(SetupRun.NoRepo);
        (await setup.MachineFromHandoffAsync(_source, review)).Should().Be(SetupRun.Left);
        async Task Refuse(string token)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => setup.MachineFromHandoffAsync(_source, token));
            await Assert.ThrowsAsync<InvalidDataException>(() => ProfileProvisioning.OpenReviewedAsync(_machine, _source, token, ["git"]));
        }
        await Refuse("");
        await Refuse(swapped);
        Put(SpecLoader.FileName, "cli: [git]\n# edited");
        await Refuse(review);
        Put(SpecLoader.FileName, "items: []");
        await Refuse(review);

        var assigned = await Assign("groups: {tools: {cli: [git]}}\nprofiles: {office: {includes: [tools]}}");
        var changed = await MachineAssignment.PlanAsync(_machine, _source, "office", ["cli.git"]);
        await MachineAssignment.SaveAsync(_machine, changed, changed.Review);
        await Refuse(assigned.Composition!.Review);
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Selected_fix_keeps_the_review_but_excludes_unrelated_templates_and_detects_stage_changes()
    {
        Put(".hermitcrab/settings/check.sh", "echo check");
        Put(".hermitcrab/settings/change.sh", "echo reviewed");
        Put("dot_zshrc.tmpl", "unrelated template");
        var workspace = await Assign(Settings.Replace("    manual:", "    dotfiles: [~/.zshrc]\n    manual:"));
        var profile = workspace.Composition!;
        var item = workspace.Items.Single(i => i.Kind == ItemKind.Setting);
        var fix = await profile.ReviewSettingFixAsync(item);
        fix.Check.Should().Contain("echo check");
        fix.Change.Should().Contain("echo reviewed");
        await Assert.ThrowsAsync<InvalidDataException>(() => profile.InSettingSourceAsync(workspace, item, async staged =>
        {
            staged.Composition!.Review.Should().Be(profile.Review);
            var root = staged.Context.SourceDirectory;
            _machine.Files.Should().NotContainKey(root + "/dot_zshrc.tmpl");
            fix.Change.Should().EndWith(_machine.Files[root + "/" + item.Item.Apply]);
            await staged.Composition.RequireCurrentAsync();
            _machine.WithFile(root + "/.chezmoiscripts/run_extra.sh", "extra");
            await staged.Composition.RequireCurrentAsync();
            return true;
        }));
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("changed")]
    [DataRow("asset")]
    [DataRow("missing")]
    [DataRow("extra")]
    [DataRow("link")]
    [DataRow("directory-link")]
    public async Task A_custom_check_cannot_change_the_reviewed_stage_before_apply(string mutation)
    {
        Put(".hermitcrab/settings/check.sh", "echo check");
        Put(".hermitcrab/settings/change.sh", "echo reviewed");
        var workspace = await Assign(Settings);
        _machine.Expect(c => c.Arguments.Any(a => a.Contains("check.sh")), c =>
        {
            var root = c.WorkingDirectory!;
            var file = root + "/.chezmoiignore";
            switch (mutation)
            {
                case "changed": _machine.WithFile(file, "changed"); break;
                case "asset": _machine.WithFile(root + "/.hermitcrab/settings/check.sh", "changed"); break;
                case "missing": _machine.RemoveTree(file); break;
                case "extra": _machine.WithFile(root + "/.chezmoiscripts/run_extra.sh", "extra"); break;
                case "link": _machine.WithLink(file); break;
                case "directory-link": _machine.WithLink(root + "/.hermitcrab"); break;
            }
            return Results.Fail("drift");
        }).Expect(c => c.Arguments.Contains("status"), Results.Ok());
        var host = new Host(true, terminal: true);
        var setup = new SetupRun(_machine, host);
        (await setup.MachineFromHandoffAsync(_source, workspace.Composition!.Review)).Should().Be(SetupRun.Left);
        host.Lines.Should().Contain(s => s.Contains("staged source changed"));
        _machine.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains("delete"));
    }

    [TestMethod]
    public async Task Stale_damaged_or_linked_flat_source_never_enters_staging()
    {
        const string yaml = "- vscode\n";
        Put(SpecLoader.FileName, yaml);
        var load = await Workspace.LoadAsync(_machine, _source, allowComposition: true);
        var runtime = load.Workspace!;
        var path = Path.Combine(_source, SpecLoader.FileName);
        Task Run() => runtime.InSourceAsync<bool>(_ => throw new InvalidOperationException("Staged a changed source."));
        File.WriteAllText(path, "apps: [git]\n");
        await Assert.ThrowsAsync<InvalidDataException>(Run);
        File.WriteAllBytes(path, [0xff, 0xfe, 0xff]);
        await Assert.ThrowsAsync<InvalidDataException>(Run);
        Put(SpecLoader.FileName, "apps: [");
        await Assert.ThrowsAsync<InvalidDataException>(Run);
        Put(SpecLoader.FileName, yaml);
        _machine.WithLink(_source + "/" + SpecLoader.FileName);
        await Assert.ThrowsAsync<InvalidDataException>(Run);
        if (!OperatingSystem.IsWindows())
        {
            File.Move(path, path + ".safe");
            File.CreateSymbolicLink(path, path + ".safe");
            ProfileGeneration.PlanLocal(_source, yaml, ProfileComposer.Preview(yaml, null, TargetOs.MacOS), TargetOs.MacOS)
                .Diagnostics.Should().Contain(d => d.Message.Contains("link"));
        }
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Flat_settings_need_pins_and_only_the_isolated_stage_drops_the_assignment_guard()
    {
        const string yaml = "settings: {macos: {show-hidden-files: true}}";
        Put(SpecLoader.FileName, yaml);
        var missing = await Workspace.LoadAsync(_machine, _source, allowComposition: true);
        missing.Workspace.Should().BeNull();
        missing.Diagnostics.Should().Contain(d => d.Message.Contains("pin"));
        var local = new LocalTransport();
        var pins = await ProfileSettings.PlanAsync(local, _source);
        await ProfileSettings.AcceptAsync(local, _source, pins.ReviewHash!);
        var preview = ProfileComposer.Preview(yaml, null, TargetOs.MacOS);
        var shared = await ProfileSettings.ResolveAsync(local, _source, yaml, preview, TargetOs.MacOS);
        shared.Files.Single().Value.Should().Contain("profile");
        var runtime = (await Workspace.LoadAsync(_machine, _source, allowComposition: true)).Workspace!;
        var item = runtime.Items.Single();
        item.Item.Profiles.Should().BeEmpty();
        await runtime.InSourceAsync(w =>
        {
            _machine.Files[w.Context.SourceDirectory + "/" + item.Item.Apply].Should()
                .Contain("darwin").And.Contain("AppleShowAllFiles").And.NotContain("index . \"profile\"");
            return Task.FromResult(0);
        });

        var host = new Host(false, terminal: true);
        var setup = new SetupRun(_machine, host);
        (await setup.MachineAsync(runtime, new SetupOptions(Yes: true))).Should().Be(SetupRun.Left);
        (await setup.MachineAsync(runtime, new SetupOptions())).Should().Be(SetupRun.Left);
        host.Lines.Should().Contain(line => line.Contains("Check:"));
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_direct_profile_requires_assignment_and_pins_only_its_selected_settings()
    {
        const string yaml = """
            profiles:
              office:
                settings: {macos: {show-hidden-files: true}}
                toolchains: {node: {via: fnm, versions: ["24"]}}
              personal: {apps: [vscode]}
            """;
        Put(SpecLoader.FileName, yaml);
        var local = new LocalTransport();
        var pins = await ProfileSettings.PlanAsync(local, _source);
        pins.Changes.Single().Profiles.Should().Equal("office");
        await ProfileSettings.AcceptAsync(local, _source, pins.ReviewHash!);
        (await Workspace.LoadAsync(_machine, _source, allowComposition: true)).Workspace.Should().BeNull();
        var workspace = await Assign(yaml);
        workspace.Items.Should().Contain(i => i.Item.Runtime == "node");
        workspace.Items.Should().NotContain(i => i.Id == "visual-studio-code");
        var script = workspace.Items.Single(i => i.Kind == ItemKind.Setting).Item.Apply!;
        await workspace.InSourceAsync(w =>
        {
            _machine.Files[w.Context.SourceDirectory + "/" + script].Should().Contain("profile").And.Contain("office");
            return Task.FromResult(0);
        });
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Explicit_cleanup_on_an_implicit_composed_source_never_auto_applies()
    {
        _machine.Target = _machine.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        Put(SpecLoader.FileName, "apps: [vscode]");
        Put("windows-cleanup.txt", "mode=automatic\nMicrosoft.BingWeather_8wekyb3d8bbwe\n");
        _machine.Expect(c => c.Arguments.Contains("source-path"), Results.Ok(_source))
            .Expect(c => c.Executable == "powershell.exe", Results.Ok("Microsoft.BingWeather_8wekyb3d8bbwe\n"));
        var workspace = (await Workspace.LoadAsync(_machine, allowComposition: true)).Workspace!;
        var before = _machine.Files;
        (await new SetupRun(_machine, new Host(true)).ReviewWindowsAppsAsync(workspace)).Should().Be(SetupRun.Left);
        _machine.Calls.Should().ContainSingle();
        var review = new Host(false, terminal: true);
        (await new SetupRun(_machine, review).ReviewWindowsAppsAsync(workspace)).Should().Be(SetupRun.Done);
        review.Lines.Should().Contain(s => s.Contains("cleanup canceled"));
        _machine.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage") || c.Arguments.Contains("apply"));
        _machine.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task Legacy_automatic_workspace_load_never_checks_an_assigned_composition()
    {
        Put(".hermitcrab/settings/check.sh", "echo check");
        Put(".hermitcrab/settings/change.sh", "echo reviewed");
        await Assign(Settings);
        var before = _machine.Files;
        var implicitLoad = await Workspace.LoadAsync(_machine, _source);
        implicitLoad.Workspace.Should().BeNull();
        implicitLoad.Diagnostics.Should().Contain(d => d.Message.Contains("--source"));
        _machine.Files.Should().BeEquivalentTo(before);
        _machine.Calls.Should().BeEmpty();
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
        run.CheckedItems.Single(r => r.Id == setting.Id).State.Should().Be(ItemState.Ok, "report the recheck after applying");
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
