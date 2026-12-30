using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class PackageStageTests
{
    private sealed class Installed(HashSet<string> ids) : IBackend
    {
        public string Name => "packages";
        public bool Handles(CatalogItem item) => item.Kind == ItemKind.Package;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, ids.Contains(i.Id) ? ItemState.Ok : ItemState.Missing, i.Id))]);
    }

    [TestMethod]
    [DataRow(TargetOs.Windows)]
    [DataRow(TargetOs.MacOS)]
    public async Task Shared_package_files_are_split_and_later_stages_wait_across_resume(TargetOs os)
    {
        var windows = os == TargetOs.Windows;
        var backend = windows ? PackageBackend.Winget : PackageBackend.Brew;
        SpecItem[] packages =
        [
            new("editor", ItemKind.Package) { Backend = backend, Stage = 30 },
            new("cloud", ItemKind.Package)
            {
                Backend = backend, Stage = 20, SetupWait = true, SetupCheck = "ready",
                SyncRoot = "~/Cloud", SyncFirst = ["settings.json"],
            },
            new("git", ItemKind.Package) { Backend = backend, Stage = 10 },
            new("other", ItemKind.Package) { Backend = backend, Stage = 5, Profiles = ["elsewhere"] },
        ];
        var config = windows ? RepoSetup.WingetConfiguration([("cloud", "winget"), ("editor", "winget"), ("git", "winget")])
            : "cask \"cloud\"\ncask \"editor\"\nbrew \"git\"\n";
        var path = windows ? Repo + @"\configuration.dsc.yaml" : Repo + "/Brewfile";
        var source = windows ? WingetConfigurationParser.Parse(config).ToNativeSource() : BrewfileParser.Parse(config);
        var installed = new HashSet<string>();
        var calls = new List<string>();
        var ready = false;
        var transport = new FakeTransport().WithFile(path, config);
        transport.Target = transport.Target with { Os = os };
        transport.Expect(c => c.Arguments.Contains("status") || c.Arguments.Contains("managed"), Results.Ok())
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"))
            .Expect(c => c.Arguments.Contains("ready"), _ => ready ? Results.Ok() : Results.Fail("Sign in"))
            .Expect(c => c.Environment?.ContainsKey("HERMITCRAB_SYNC_PATH") == true, c =>
            {
                calls.Add(c.Environment!["HERMITCRAB_SYNC_PATH"]);
                return Results.Ok();
            })
            .Expect(c => c.Arguments.Contains("apply"), c =>
            {
                if (c.Environment is null)
                {
                    calls.Add("all");
                }
                else
                {
                    var file = transport.Files[c.Environment["HERMITCRAB_STAGE_FILE"]];
                    var id = windows ? WingetConfigurationParser.Parse(file).Packages.Single().PackageId
                        : BrewfileParser.Parse(file).Entries.Single().Id;
                    calls.Add(id);
                    installed.Add(id);
                }

                return Results.Ok();
            });
        var catalog = ItemCatalog.Build(new(packages), [source]);
        var workspace = new Workspace(Context(transport), catalog.Items, [], checker: new Checker([new Installed(installed)]));

        var first = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);
        first.PausedFor!.Id.Should().Be("cloud");
        calls.Should().Equal("git", "cloud");
        transport.Files.Keys.Should().NotContain(p => p.StartsWith("temp-"));
        transport.Files[path].Should().Be(config);

        ready = true;
        var second = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);
        second.Ok.Should().BeTrue();
        calls.Should().Equal("git", "cloud", "settings.json", "editor", "all");
        transport.Files.Keys.Should().NotContain(p => p.StartsWith("temp-"));
    }

    [TestMethod]
    public async Task A_package_missing_after_full_apply_is_reported_in_the_final_counts()
    {
        var item = Item(new SpecItem("editor", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 10 });
        var workspace = new Workspace(Context(new FakeTransport()), [item], []);
        var missing = new ItemResult(item, ItemState.Missing, "Missing after apply.");
        var outcome = await MachineSetup.FinishAsync(workspace, new(true, "Applied.", ""), [missing],
            null, default, afterFullApply: true);

        outcome.PausedFor.Should().BeNull();
        outcome.Left.Should().Equal(missing);
        outcome.Ok.Should().BeFalse();
    }

    [TestMethod]
    public async Task Temporary_directory_cleanup_does_not_override_the_stage_result()
    {
        var result = await new LocalTransport().WithTempDirectoryAsync(path =>
        {
            Directory.Delete(path);
            return Task.FromResult("installed");
        });
        result.Should().Be("installed");
    }

    [TestMethod]
    public async Task Real_chezmoi_runs_the_stage_script_with_only_the_requested_entries()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var local = new LocalTransport();
        var target = await local.DescribeAsync();
        var probe = await ToolLocator.RunAsync(local, ToolLocator.Chezmoi(target), exe => CommandRequest.Of(exe, "--version"), default);
        if (probe.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The stage integration check needs chezmoi.");
        }

        var fake = new FakeTransport().WithFile(Repo + "/Brewfile", "brew \"git\"\ncask \"dropbox\"\n");
        IReadOnlyDictionary<string, string>? files = null;
        fake.Expect(c => c.Arguments.Contains("apply"), _ => { files = fake.Files; return Results.Ok(); });
        var item = Item(new SpecItem("dropbox", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 20 });
        var outcome = await PackageStage.InstallAsync(Context(fake), [new ItemResult(item, ItemState.Missing, "")], false, default);
        outcome.Ok.Should().BeTrue();
        var apply = fake.Calls.Single();
        var directory = apply.Arguments[apply.Arguments.ToList().IndexOf("--destination") + 1];

        // Replay the generated source with an inert recorder so no real package manager is invoked.
        await local.WithTempDirectoryAsync(async temp =>
        {
            foreach (var (path, contents) in files!.Where(f => f.Key.StartsWith(directory + "/", StringComparison.Ordinal)))
            {
                var text = contents;
                if (path.EndsWith("run_install.sh", StringComparison.Ordinal))
                {
                    text.Should().Contain("exec brew bundle");
                    text = text.Replace("exec brew bundle", "printf '%s' \"$HERMITCRAB_STAGE_FILE\" > \"$HERMITCRAB_STAGE_FILE.seen\"\nexit 0\n# brew bundle");
                }

                await local.WriteFileAsync(path.Replace(directory, temp), text);
            }

            var file = apply.Environment!["HERMITCRAB_STAGE_FILE"].Replace(directory, temp);
            var run = await ToolLocator.RunAsync(local, ToolLocator.Chezmoi(target), exe => apply with
            {
                Executable = exe,
                Arguments = [.. apply.Arguments.Select(a => a.Replace(directory, temp))],
                Environment = new Dictionary<string, string> { ["HERMITCRAB_STAGE_FILE"] = file },
                Interactive = false,
            }, default);
            run.Ok.Should().BeTrue("chezmoi should run the isolated script: {0}", run.Stderr);
            (await local.ReadFileAsync(file + ".seen")).Should().Be(file);
            (await local.ReadFileAsync(file)).Should().Be("cask \"dropbox\"\n");
            return true;
        });
    }

    [TestMethod]
    public async Task Windows_checks_and_launch_commands_parse_without_running_any_launcher()
    {
        var preview = ProfileComposer.Preview("""
            groups:
              cloud:
                apps:
                  - id: winget:Microsoft.OneDrive
                    stage: 30
                    setup-wait: true
                    setup-check: |
                      $expected = Join-Path $env:USERPROFILE 'OneDrive\Projects'
                      if (Test-Path -LiteralPath $expected -PathType Container) { exit 0 }
                      Write-Output "Sign in to OneDrive and confirm $expected."
                      exit 1
                    setup-launch: Start-Process -FilePath (Join-Path $env:LOCALAPPDATA 'Microsoft\OneDrive\OneDrive.exe')
            profiles:
              work: {includes: [cloud]}
            """, "work", TargetOs.Windows);
        preview.Diagnostics.Should().BeEmpty();
        var package = (ProfileComposer.PackageChoice)preview.Items.Single().Choice!;
        string[] scripts = [package.SetupCheck!, package.SetupLaunch!];
        var script = string.Join('\n', scripts.Select(s =>
            $"[void][scriptblock]::Create('{s.Replace("'", "''")}')"));
        var run = await new LocalTransport().RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference = 'Stop'\n" + script));
        if (run.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows examples need PowerShell.");
        }

        run.Ok.Should().BeTrue("the scripts must parse: {0}", run.Stderr);
    }

    [TestMethod]
    public void Stages_preserve_both_declarations_when_a_formula_and_cask_share_a_name()
    {
        const string docker = "brew \"docker\"\ncask \"docker\"\n";
        const string git = "brew \"git\"\n";
        var source = docker + git;

        BrewfileParser.Parse(source).Entries.Select(e => e.Id).Should().Equal("docker", "git");
        PackageStage.Brew(source, ["git"]).Should().Be(git);
        PackageStage.Brew(source, ["docker"]).Should().Be(docker);
    }

    [TestMethod]
    public void Stages_keep_native_package_options_and_reject_unsafe_splits()
    {
        var brew = PackageStage.Brew("tap \"a/b\"\ncask_args appdir: \"~/Applications\"\ncask \"box-drive\", args: { appdir: '/Applications' }\nbrew \"git\"", ["box-drive"]);
        brew.Should().Contain("cask_args appdir: \"~/Applications\"").And.Contain("args: { appdir:").And.Contain("tap").And.NotContain("git");
        Action conditional = () => PackageStage.Brew("if OS.mac?\ncask \"box-drive\"\nend", ["box-drive"]);
        conditional.Should().Throw<InvalidDataException>();

        var config = Fixture.Read("winget/configuration.dsc.yaml");
        var selected = PackageStage.Winget(config, ["Microsoft.PowerShell"]);
        WingetConfigurationParser.Parse(selected).Packages.Single().Version.Should().Be("7.4.0.0");
        var dependent = config.Replace("id: powershell", "id: powershell\n      dependsOn: [git]");
        Action split = () => PackageStage.Winget(dependent, ["Microsoft.PowerShell"]);
        split.Should().Throw<InvalidDataException>();
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("later")]
    [DataRow("'10'")]
    public void Invalid_stages_are_diagnosed(string stage)
    {
        var yaml = $$"""
            groups:
              tools:
                cli: [{id: git, stage: {{stage}}}]
            profiles:
              work: {includes: [tools]}
            """;
        ProfileComposer.Preview(yaml, "work", TargetOs.MacOS).Diagnostics.Should()
            .Contain(d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("positive integer"));
    }

    [TestMethod]
    [DataRow(TargetOs.Windows, "winget:Dropbox.Dropbox")]
    [DataRow(TargetOs.MacOS, "cask:dropbox")]
    public void A_cloud_checkpoint_can_run_between_essentials_and_editor(TargetOs os, string id)
    {
        var yaml = $$"""
            groups:
              tools:
                cli: [{id: git, stage: 10}]
                apps:
                  - {id: "{{id}}", stage: 30, setup-wait: true, setup-check: ready, setup-launch: launch}
                  - {id: vscode, stage: 40}
            profiles:
              work: {includes: [tools]}
            """;
        var preview = ProfileComposer.Preview(yaml, "work", os);
        preview.Diagnostics.Should().BeEmpty();
        var packages = preview.Items.Select(i => (ProfileComposer.PackageChoice)i.Choice!).OrderBy(p => p.Stage).ToList();
        packages.Select(p => p.Stage!.Value).Should().Equal(10, 30, 40);
        var cloud = packages.Single(p => p.SetupWait);
        (cloud.Id, cloud.Stage, cloud.SetupCheck, cloud.SetupLaunch).Should().Be((id, 30, "ready", "launch"));
    }

    [TestMethod]
    public async Task Built_in_services_can_pause_setup_without_a_package_or_installer()
    {
        var item = Item(new SpecItem("icloud-macos", ItemKind.Setting)
        {
            Stage = 30, SetupWait = true, Check = "icloud-ready", SetupCheck = "icloud-ready",
        });
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains(item.Item.Check!), Results.Fail("Enable iCloud Drive."));
        var workspace = new Workspace(Context(transport), [item], []);
        var plan = await MachineSetup.PlanAsync(workspace);
        plan.Fix.IsEmpty.Should().BeTrue();
        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);
        outcome.PausedFor!.Id.Should().Be(item.Id);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));

        var enabled = new FakeTransport().Expect(c => c.Arguments.Contains(item.Item.Check!), Results.Ok());
        var rechecked = await Checker.CheckSetupAsync(outcome.PausedFor!, Context(enabled), default);
        rechecked.State.Should().Be(ItemState.Ok);
        rechecked.Summary.Should().Be("Set up.");
    }

    private const string DropboxCheck = """
        storage="$HOME/Library/CloudStorage"
        for root in "$storage/Dropbox" "$storage/Dropbox ("*")"; do
          [ -d "$root/Projects" ] && exit 0
        done
        exit 1
        """;

    [TestMethod]
    [DataRow("CloudStorage/Dropbox (Personal)", DropboxCheck)]
    [DataRow("CloudStorage/Dropbox (Example Team)", DropboxCheck)]
    [DataRow("CloudStorage/Dropbox", DropboxCheck)]
    [DataRow("CloudStorage/OneDrive-Personal", "test -d \"$HOME/Library/CloudStorage/OneDrive-Personal/Projects\"")]
    [DataRow("CloudStorage/GoogleDrive-you@example.com/My Drive", "test -d \"$HOME/Library/CloudStorage/GoogleDrive-you@example.com/My Drive/Projects\"")]
    [DataRow("CloudStorage/Box-Box", "test -d \"$HOME/Library/CloudStorage/Box-Box/Projects\"")]
    [DataRow("Mobile Documents/com~apple~CloudDocs", "test -d \"$HOME/Library/Mobile Documents/com~apple~CloudDocs/Projects\"")]
    public async Task Mac_cloud_setup_waits_for_the_subfolder_in_the_correct_account(string root, string check)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var yaml = $$"""
            groups:
              cloud:
                apps:
                  - id: cask:sync-client
                    stage: 30
                    setup-wait: true
                    setup-check: |-
                      {{check.Replace("\n", "\n          ")}}
            profiles:
              work: {includes: [cloud]}
            """;
        var local = new LocalTransport();
        await local.WithTempDirectoryAsync(async home =>
        {
            var preview = ProfileComposer.Preview(yaml, "work", TargetOs.MacOS);
            var plan = ProfileGeneration.PlanLocal(home, yaml, preview, TargetOs.MacOS);
            plan.HasErrors.Should().BeFalse(string.Join("\n", plan.Diagnostics));
            var package = ItemCatalog.Build(plan.Spec, plan.Sources, "work", TargetOs.MacOS).Items.Single();
            package.Item.SetupWait.Should().BeTrue();
            package.SetupCheck.Should().Be(check);

            var transport = new FakeTransport().Expect(c => c.Executable == "/bin/sh", c => local.RunAsync(c with
            {
                WorkingDirectory = null,
                Environment = new Dictionary<string, string> { ["HOME"] = home },
            }).GetAwaiter().GetResult());
            transport.Target = transport.Target with { Os = TargetOs.MacOS };
            Directory.CreateDirectory(Path.Combine(home, "Library/CloudStorage/Dropbox Backup/Projects"));
            var account = Directory.CreateDirectory(Path.Combine(home, "Library", root));
            var installed = new ItemResult(package, ItemState.Ok, "Installed.");
            var pending = await Checker.CheckSetupAsync(installed, Context(transport), default);
            pending.State.Should().Be(ItemState.Manual);
            account.CreateSubdirectory("Projects");
            var ready = await Checker.CheckSetupAsync(pending, Context(transport), default);
            ready.State.Should().Be(ItemState.Ok);
            return true;
        });
    }

    [TestMethod]
    [DataRow("tailscale-app", "Running", 0, "")]
    [DataRow("tailscale-app", "Stopped", 0, "")]
    [DataRow("tailscale-app", "NeedsMachineAuth", 1, "approve this Mac")]
    [DataRow("tailscale-app", "NeedsLogin", 1, "then sign in")]
    [DataRow("tailscale-app", null, 1, "then sign in")]
    [DataRow("Tailscale.Tailscale", "Running", 0, "")]
    [DataRow("Tailscale.Tailscale", "Stopped", 0, "")]
    [DataRow("Tailscale.Tailscale", "NeedsMachineAuth", 1, "approve this PC")]
    [DataRow("Tailscale.Tailscale", "NeedsLogin", 1, "Log in")]
    [DataRow("Tailscale.Tailscale", null, 1, "Log in")]
    public async Task Tailscale_check_is_ready_once_signed_in_and_otherwise_says_what_to_do(string id, string? state, int exit, string says)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var check = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!.Packages.Single(p => p.Id == id).CheckCommand;
        var local = new LocalTransport();
        await local.WithTempDirectoryAsync(async bin =>
        {
            // A stand-in tailscale, first on PATH: the real one is never run. No state is one that can't reach its app.
            var cli = Path.Combine(bin, "tailscale");
            await local.WriteFileAsync(cli, state is null ? "#!/bin/sh\nexit 1\n"
                : $"#!/bin/sh\n[ \"$*\" = \"status --json\" ] && printf '{{\\n  \"BackendState\": \"{state}\",\\n  \"AuthURL\": \"\"\\n}}\\n'\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var request = id == "tailscale-app" ? CommandRequest.Of("/bin/sh", "-c", check)
                : CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command", check);
            var run = await local.RunAsync(request with
            {
                Environment = new Dictionary<string, string> { ["PATH"] = $"{bin}:{Environment.GetEnvironmentVariable("PATH")}" },
            });
            if (run.Failure == CliFailure.NotStarted)
            {
                Assert.Inconclusive("The Windows example needs PowerShell.");
            }

            run.ExitCode.Should().Be(exit, run.Stderr);
            if (says.Length == 0)
            {
                run.Stdout.Should().BeEmpty();
            }
            else
            {
                run.Stdout.Should().Contain(says);
            }
            return true;
        });
    }
}
