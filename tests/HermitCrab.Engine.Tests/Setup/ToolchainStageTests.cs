using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class ToolchainStageTests
{
    private sealed class Installed(HashSet<string> ids) : IBackend
    {
        public string Name => "installed";
        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, State(i), i.Id))]);

        private ItemState State(CatalogItem item) =>
            ids.Contains(item.Native?.Id ?? item.Id) ? ItemState.Ok
            : item.Item.Via == ToolchainInstaller.Fnm && !ids.Contains("fnm") ? ItemState.CheckFailed
            : item.Item.Via == ToolchainInstaller.Mise && !ids.Contains("mise") ? ItemState.CheckFailed
            : ItemState.Missing;
    }

    private static FakeTransport Machine(string scripts = "") => new FakeTransport()
        .Expect(c => c.Arguments.Contains("status"), Results.Ok())
        .Expect(c => c.Arguments.Contains("managed"), Results.Ok(scripts))
        .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));

    private const string Tools = "brew \"fnm\"\nif OS.mac?\n  brew \"git\",\n    restart_service: true\nend\n";

    private static (Workspace Workspace, FakeTransport Transport, HashSet<string> Installed, List<string> Calls)
        FnmMachine(bool succeeds = true, bool present = true)
    {
        List<SpecItem> items =
        [
            new("editor", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 10 },
            new("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" },
            new("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Official, Version = "3.14", Profiles = ["elsewhere"] },
        ];
        const string brew = "cask \"editor\"\n";
        var transport = Machine(".chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl\n")
            .WithFile(Repo + "/Brewfile.work", Tools)
            .WithFile(Repo + "/Brewfile", brew);
        var installed = new HashSet<string> { "git" };
        var calls = new List<string>();
        transport.Expect(c => c.Arguments.Contains("apply"), c =>
        {
            if (c.Environment is { } env)
            {
                var package = BrewfileParser.Parse(transport.Files[env["HERMITCRAB_STAGE_FILE"]]).Entries.Single().Id;
                calls.Add(package);
                installed.Add(package);
            }
            else if (c.Arguments.Contains("/Users/tester/.chezmoiscripts/install-node-fnm.sh"))
            {
                calls.Add("node");
                if (!succeeds)
                {
                    return Results.Fail("fnm failed");
                }

                if (present)
                {
                    installed.Add("node");
                }
            }
            else
            {
                calls.Add("all");
            }

            return Results.Ok();
        });
        transport.Expect(c => c.Arguments.Contains("--file=/repo/Brewfile.work"), _ =>
                installed.Contains("fnm") ? Results.Ok() : Results.Fail("→ Formula fnm needs to be installed."))
            .Expect(c => c.Arguments.Contains("--file=/repo/Brewfile"), _ =>
                installed.Contains("editor") ? Results.Ok() : Results.Fail("→ Cask editor needs to be installed."))
            .Expect(c => c.Arguments is ["list"] && installed.Contains("fnm"), _ =>
                Results.Ok(installed.Contains("node") ? "* v24.1.0 default" : ""))
            .Expect(_ => true, Results.NotStarted());
        var profile = BrewfileParser.Parse(Tools, "Brewfile.work").ForProfile("work");
        var workspace = new Workspace(Context(transport) with { Profile = "work" }, BuildCatalog(items, BrewfileParser.Parse(brew), profile), [],
            checker: new Checker([new ToolchainBackend(), new BrewBackend()]));
        return (workspace, transport, installed, calls);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public async Task Fnm_then_node_then_numbered_packages_only_if_node_checks_out(bool succeeds, bool present)
    {
        var (workspace, transport, installed, calls) = FnmMachine(succeeds, present);
        var plan = await MachineSetup.PlanAsync(workspace);
        plan.Before.Single(r => r.Id == "node").ManagerMissing.Should().BeTrue();
        plan.Before.Single(r => r.Id == "fnm").State.Should().Be(ItemState.Missing);

        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);
        transport.Files[Repo + "/Brewfile.work"].Should().Be(Tools);

        if (!present)
        {
            outcome.Ok.Should().BeFalse();
            outcome.Apply.Ok.Should().BeFalse();
            calls.Should().Equal("fnm", "node");
            return;
        }

        outcome.Ok.Should().BeTrue();
        calls.Should().Equal("fnm", "node", "editor", "all");
        installed.Remove("editor");
        var resumed = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);
        resumed.Ok.Should().BeTrue();
        calls.Should().Equal("fnm", "node", "editor", "all", "editor", "all");
    }

    [TestMethod]
    public async Task A_second_node_copy_is_reported_without_blocking_stages_when_fnm_finds_the_requested_version()
    {
        var (workspace, transport, installed, calls) = FnmMachine();
        installed.Add("node");
        transport.Hold(c => c.Arguments is ["list", "--formula", "--versions"],
            _ => Task.FromResult(Results.Ok("node 26.1.0\n")));
        var plan = await MachineSetup.PlanAsync(workspace);
        plan.Before.Single(r => r.Id == "node").ManagerMissing.Should().BeTrue();

        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);

        outcome.Apply.Ok.Should().BeTrue();
        calls.Should().Equal("fnm", "editor", "all");
        var node = outcome.Left.Single(r => r.Id == "node");
        node.State.Should().Be(ItemState.Drifted);
        node.Toolchain!.Installer.Should().Be(ItemState.Ok);
        node.Toolchain.Others.Should().ContainSingle();
    }

    [TestMethod]
    public async Task Failed_check_of_the_managers_profile_Brewfile_stops_before_the_shared_Brewfile_stage()
    {
        var (workspace, transport, _, calls) = FnmMachine();
        transport.Hold(c => c.Arguments.Contains("--file=/repo/Brewfile.work"), _ => Task.FromResult(Results.TimedOut()));
        var plan = await MachineSetup.PlanAsync(workspace);
        plan.Before.Single(r => r.Id == "fnm").State.Should().Be(ItemState.CheckFailed);
        plan.Before.Single(r => r.Id == "editor").State.Should().Be(ItemState.Missing);

        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);

        outcome.Apply.Ok.Should().BeFalse();
        outcome.Apply.Summary.Should().Contain("fnm").And.Contain("brew");
        calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("managed")]
    [DataRow("dump")]
    public async Task An_unreadable_script_list_or_state_stops_setup_before_numbered_stages(string query)
    {
        var (workspace, transport, _, calls) = FnmMachine();
        var plan = await MachineSetup.PlanAsync(workspace);
        transport.Hold(c => c.Arguments.Contains(query), _ => Task.FromResult(Results.TimedOut()));

        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);

        outcome.Apply.Ok.Should().BeFalse();
        outcome.Apply.Summary.Should().Contain("node").And.Contain("Couldn't read chezmoi's scripts or state");
        calls.Should().Equal("fnm");
    }

    [TestMethod]
    public async Task Official_go_prepares_only_its_declared_brew_prerequisites_before_the_first_stage()
    {
        List<SpecItem> items =
        [
            new("editor", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 1 },
            new("go", ItemKind.Toolchain) { Runtime = "go", Via = ToolchainInstaller.Official, Version = "1.27" },
        ];
        var brew = BrewfileParser.Parse("brew \"jq\"\nbrew \"git\"\ncask \"editor\"\n");
        var workspace = new Workspace(Context(Machine()), BuildCatalog(items, brew), [],
            checker: new Checker([new Installed([])]));

        var plan = await MachineSetup.PlanAsync(workspace);

        plan.Toolchains!.Packages.Select(r => r.Id).Should().Equal("jq");
    }

    [TestMethod]
    [DataRow(ItemState.Ok, false)]
    [DataRow(ItemState.Drifted, true)]
    public void Only_drift_in_the_chosen_installer_needs_preparation(ItemState installer, bool pending)
    {
        var node = Item(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" });
        var result = new ItemResult(node, ItemState.Drifted, "Also installed by Homebrew.")
        {
            Toolchain = new ToolchainFindings(installer, [new OtherInstall("Homebrew", "node", "brew uninstall node")]),
        };

        ToolchainStage.Pending(result).Should().Be(pending);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WinGet_sdk_is_isolated_from_the_first_stage_and_path_is_refreshed_before_it(bool missingEntries)
    {
        const string sdk = "Microsoft.DotNet.SDK.10";
        List<SpecItem> items =
        [
            new("editor", ItemKind.Package) { Backend = PackageBackend.Winget, Stage = 1 },
            new("dotnet", ItemKind.Toolchain) { Runtime = "dotnet", Via = ToolchainInstaller.Official, Version = "10" },
        ];
        if (missingEntries)
        {
            items.Add(new("older-sdk", ItemKind.Toolchain) { Runtime = "dotnet", Via = ToolchainInstaller.Official, Version = "9" });
            items.Add(new("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Mise, Version = "3.14" });
        }

        var spec = new MachineSpec(items);
        const string config = """
            properties:
              configurationVersion: 0.2.0
              resources:
                - {resource: Microsoft.WinGet.DSC/WinGetPackage, id: editor, settings: {id: editor}}
                - {resource: Microsoft.WinGet.DSC/WinGetPackage, id: sdk, dependsOn: [build], settings: {id: Microsoft.DotNet.SDK.10}}
                - {resource: Microsoft.WinGet.DSC/WinGetPackage, id: build, dependsOn: [base], settings: {id: Build.Tools}}
                - {resource: Microsoft.WinGet.DSC/WinGetPackage, id: base, settings: {id: Base.Runtime}}
            """;
        var source = WingetConfigurationParser.Parse(config).ToNativeSource();
        var transport = Machine().WithFile(Repo + @"\configuration.dsc.yaml", config);
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var calls = new List<string>();
        var installed = new HashSet<string> { "Base.Runtime" };
        transport.Expect(c => c.Executable == "powershell", Results.Ok(@"C:\dotnet"))
            .Expect(c => c.Arguments.Contains("apply"), c =>
            {
                if (c.Environment is { } env)
                {
                    var file = transport.Files[env["HERMITCRAB_STAGE_FILE"]];
                    var ids = WingetConfigurationParser.Parse(file).Packages.Select(p => p.PackageId).ToList();
                    calls.Add(string.Join(", ", ids));
                    installed.UnionWith(ids);
                }
                else
                {
                    calls.Add("all");
                }

                return Results.Ok();
            });
        var workspace = new Workspace(Context(transport), ItemCatalog.Build(spec, [source], os: TargetOs.Windows).Items, [],
            checker: new Checker([new Installed(installed)]));
        var outcome = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace),
            terminal: false, usePath: calls.Add);

        outcome.Ok.Should().Be(!missingEntries);
        if (missingEntries)
        {
            outcome.Left.Select(r => r.Id).Should().BeEquivalentTo("older-sdk", "python");
        }

        calls.Should().Equal(sdk + ", Build.Tools, Base.Runtime", @"C:\dotnet", "editor", "all");
    }

    [TestMethod]
    public async Task Waiting_for_an_administrator_to_install_pymanager_does_not_block_stage_one()
    {
        List<SpecItem> items =
        [
            new("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Official, Version = "3.14", Os = [TargetOs.Windows] },
            new("editor", ItemKind.Package) { Backend = PackageBackend.Winget, Stage = 1 },
        ];
        var config = RepoSetup.WingetConfiguration([("editor", "winget")]);
        var transport = Machine(".chezmoiscripts/run_onchange_after_install-python-manager.ps1.tmpl\n")
            .WithFile(Repo + @"\configuration.dsc.yaml", config);
        transport.Target = transport.Target with { Os = TargetOs.Windows, IsElevated = false };
        var installed = new HashSet<string>();
        var calls = new List<string>();
        transport.Expect(c => c.Arguments.Contains("apply"), c =>
        {
            if (c.Environment is { } env)
            {
                var file = transport.Files[env["HERMITCRAB_STAGE_FILE"]];
                var id = WingetConfigurationParser.Parse(file).Packages.Single().PackageId;
                calls.Add(id);
                installed.Add(id);
            }
            else
            {
                calls.Add("all");
            }

            return Results.Ok();
        }).Expect(_ => true, Results.NotStarted());
        var workspace = new Workspace(Context(transport), BuildCatalog(items, WingetConfigurationParser.Parse(config).ToNativeSource()), [],
            checker: new Checker([new ToolchainBackend(), new Installed(installed)]));

        var plan = await MachineSetup.PlanAsync(workspace);
        plan.Toolchains.Should().BeNull();
        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);

        calls.Should().Equal("editor", "all");
        outcome.Ok.Should().BeTrue();
        outcome.WaitingOnAPerson.Single().Id.Should().Be("python");
    }

    [TestMethod]
    public async Task A_missing_script_is_reported_after_the_other_runtime_the_stage_and_the_full_apply()
    {
        List<SpecItem> items =
        [
            new("rust", ItemKind.Toolchain) { Runtime = "rust", Via = ToolchainInstaller.Official, Version = "stable" },
            new("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" },
            new("editor", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 1 },
        ];
        const string brew = "brew \"fnm\"\ncask \"editor\"\n";
        var installed = new HashSet<string> { "fnm" };
        var calls = new List<string>();
        var transport = Machine(".chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl\n")
            .WithFile(Repo + "/Brewfile", brew);
        transport.Expect(c => c.Arguments.Contains("apply"), c =>
        {
            var id = c.Environment is { } env
                ? BrewfileParser.Parse(transport.Files[env["HERMITCRAB_STAGE_FILE"]]).Entries.Single().Id
                : c.Arguments.Contains("/Users/tester/.chezmoiscripts/install-node-fnm.sh") ? "node" : "all";
            calls.Add(id);
            installed.Add(id);
            return Results.Ok();
        });
        var workspace = new Workspace(Context(transport), BuildCatalog(items, BrewfileParser.Parse(brew)), [],
            checker: new Checker([new Installed(installed)]));

        var outcome = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);

        calls.Should().Equal("node", "editor", "all");
        outcome.Apply.Ok.Should().BeTrue();
        outcome.Left.Single().Id.Should().Be("rust");
        outcome.Left.Single().Summary.Should().Contain("install-rust-official");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("elsewhere")]
    [DataRow("linux")]
    public async Task Absent_managers_without_applicable_packages_wait_for_the_repos_before_scripts(string restriction)
    {
        List<SpecItem> items =
        [
            new("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" },
            new("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Mise, Version = "3.14" },
            new("editor", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = 1 },
        ];
        var brew = "cask \"editor\"\n";
        if (restriction.Length > 0)
        {
            var manager = new SpecItem("fnm", ItemKind.Package) { Backend = PackageBackend.Brew };
            items.Add(restriction == "linux" ? manager with { Os = [TargetOs.Linux] } : manager with { Profiles = ["elsewhere"] });
            brew += "brew \"fnm\"\n";
        }

        var mise = MiseConfigParser.Parse("[tools]\npython = \"3.14\"\n");
        var transport = Machine(".chezmoiscripts/run_once_before_managers.sh\n").WithFile(Repo + "/Brewfile", brew);
        var installed = new HashSet<string>();
        var calls = new List<string>();
        transport.Expect(c => c.Arguments.Contains("apply"), c =>
        {
            var id = c.Environment is { } env
                ? BrewfileParser.Parse(transport.Files[env["HERMITCRAB_STAGE_FILE"]]).Entries.Single().Id
                : c.Arguments[^1];
            calls.Add(id);
            installed.Add(id);
            return Results.Ok();
        })
        .Expect(c => installed.Contains("apply") && c.Arguments is ["list"], Results.Ok("* v24.1.0 default"))
        .Expect(c => installed.Contains("apply") && c.Arguments.Contains("--global"),
            Results.Ok("""{"python":[{"version":"3.14.0","requested_version":"3.14","installed":true}]}"""))
        .Expect(_ => true, Results.NotStarted());
        var workspace = new Workspace(Context(transport) with { Profile = "work" }, BuildCatalog(items, BrewfileParser.Parse(brew), mise), [],
            checker: new Checker([new ToolchainBackend(), new Installed(installed)]));

        var plan = await MachineSetup.PlanAsync(workspace);
        if (restriction.Length > 0)
        {
            var fnm = plan.Before.Single(r => r.Id == "fnm");
            fnm.Item.Native.Should().NotBeNull();
            fnm.State.Should().Be(ItemState.CantCheckHere);
        }

        plan.Before.Count(r => r.ManagerMissing).Should().Be(2);
        plan.Toolchains.Should().BeNull();
        var outcome = await MachineSetup.ApplyAsync(workspace, plan, terminal: false);

        calls.Should().Equal("editor", "apply");
        outcome.Ok.Should().BeTrue();
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS)]
    [DataRow(TargetOs.Windows)]
    public async Task Mise_config_precedes_only_the_runtime_and_other_tools_wait_for_the_full_apply(TargetOs os)
    {
        var windows = os == TargetOs.Windows;
        var backend = windows ? PackageBackend.Winget : PackageBackend.Brew;
        List<SpecItem> items =
        [
            new("editor", ItemKind.Package) { Backend = backend, Stage = 1 },
            new("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Mise, Version = "3.14" },
        ];
        var packages = windows ? RepoSetup.WingetConfiguration([("editor", "winget")]) : "brew \"mise\"\ncask \"editor\"\n";
        var source = windows ? WingetConfigurationParser.Parse(packages).ToNativeSource() : BrewfileParser.Parse(packages);
        var mise = MiseConfigParser.Parse("[tools]\npython = \"3.14\"\nripgrep = \"latest\"\n");
        var transport = Machine().WithFile(Repo + (windows ? @"\configuration.dsc.yaml" : "/Brewfile"), packages);
        transport.Target = transport.Target with { Os = os };
        var config = BackendResults.Combine(transport.Target.HomeDirectory, MiseConfigParser.TargetPath, transport.Target);
        var installed = new HashSet<string>();
        var calls = new List<string>();
        transport.Expect(c => c.Arguments.Contains("apply"), c =>
        {
            if (c.Environment is { } env)
            {
                var path = env["HERMITCRAB_STAGE_FILE"];
                var input = transport.Files[path];
                if (path.EndsWith("tools.txt", StringComparison.Ordinal))
                {
                    if (windows)
                    {
                        var script = transport.Files[c.Arguments[1] + @"\run_install.ps1"];
                        script.Should().Contain("winget install --id jdx.mise")
                            .And.Contain("-LiteralPath $env:HERMITCRAB_STAGE_FILE").And.Contain("mise install @tools");
                    }

                    calls.Add(input.Trim());
                    installed.Add("python");
                }
                else
                {
                    var id = windows ? WingetConfigurationParser.Parse(input).Packages.Single().PackageId
                        : BrewfileParser.Parse(input).Entries.Single().Id;
                    calls.Add(id);
                    installed.Add(id);
                }
            }
            else if (c.Arguments.Contains(config))
            {
                c.Arguments.Should().Contain("--no-tty").And.NotContain("--force");
                calls.Add("config");
            }
            else
            {
                calls.Add("all");
                installed.Add("ripgrep");
            }

            return Results.Ok();
        });
        var workspace = new Workspace(Context(transport), BuildCatalog(items, source, mise), [],
            checker: new Checker([new Installed(installed)]));
        var outcome = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);

        outcome.Ok.Should().BeTrue();
        if (!windows)
        {
            calls.First().Should().Be("mise");
        }

        calls.Skip(windows ? 0 : 1).Should().Equal("config", "python@3.14", "editor", "all");
    }
}
