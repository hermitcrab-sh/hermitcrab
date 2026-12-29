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

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public async Task Fnm_then_node_then_numbered_packages_only_if_node_checks_out(bool succeeds, bool present)
    {
        const string yaml = """
            items:
              - {id: editor, kind: package, backend: brew, stage: 10}
              - {id: node, kind: toolchain, runtime: node, via: fnm, version: "24"}
              - {id: python, kind: toolchain, runtime: python, via: official, version: "3.14", profiles: elsewhere}
            """;
        const string brew = "brew \"fnm\"\ncask \"editor\"\n";
        var transport = Machine(".chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl\n")
            .WithFile(Repo + "/Brewfile", brew);
        var installed = new HashSet<string>();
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
        var workspace = new Workspace(Context(transport), BuildCatalog(yaml, BrewfileParser.Parse(brew)), [],
            checker: new Checker([new Installed(installed)]));
        var outcome = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);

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
    public async Task Official_go_prepares_only_its_declared_brew_prerequisites_before_the_first_stage()
    {
        const string yaml = """
            items:
              - {id: editor, kind: package, backend: brew, stage: 1}
              - {id: go, kind: toolchain, runtime: go, via: official, version: "1.27"}
            """;
        var brew = BrewfileParser.Parse("brew \"jq\"\nbrew \"git\"\ncask \"editor\"\n");
        var workspace = new Workspace(Context(Machine()), BuildCatalog(yaml, brew), [],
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
        var yaml = """
            items:
              - {id: editor, kind: package, backend: winget, stage: 1}
              - {id: dotnet, kind: toolchain, runtime: dotnet, via: official, version: "10"}
            """;
        if (missingEntries)
        {
            yaml += "\n  - {id: older-sdk, kind: toolchain, runtime: dotnet, via: official, version: \"9\"}"
                + "\n  - {id: python, kind: toolchain, runtime: python, via: mise, version: \"3.14\"}";
        }

        var spec = SpecLoader.Parse(yaml).Spec!;
        var config = RepoSetup.WingetConfiguration([("editor", "winget"), (sdk, "winget")]);
        var source = WingetConfigurationParser.Parse(config).ToNativeSource();
        var transport = Machine().WithFile(Repo + @"\configuration.dsc.yaml", config);
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var calls = new List<string>();
        var installed = new HashSet<string>();
        transport.Expect(c => c.Executable == "powershell", Results.Ok(@"C:\dotnet"))
            .Expect(c => c.Arguments.Contains("apply"), c =>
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

        calls.Should().Equal(sdk, @"C:\dotnet", "editor", "all");
    }

    [TestMethod]
    public async Task Mise_config_precedes_only_the_runtime_and_other_tools_wait_for_the_full_apply()
    {
        const string yaml = """
            items:
              - {id: editor, kind: package, backend: brew, stage: 1}
              - {id: python, kind: toolchain, runtime: python, via: mise, version: "3.14"}
            """;
        const string brew = "brew \"mise\"\ncask \"editor\"\n";
        var mise = MiseConfigParser.Parse("[tools]\npython = \"3.14\"\nripgrep = \"latest\"\n");
        var transport = Machine().WithFile(Repo + "/Brewfile", brew);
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
                    calls.Add(input.Trim());
                    installed.Add("python");
                }
                else
                {
                    var id = BrewfileParser.Parse(input).Entries.Single().Id;
                    calls.Add(id);
                    installed.Add(id);
                }
            }
            else if (c.Arguments.Contains("/Users/tester/.config/mise/config.toml"))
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
        var workspace = new Workspace(Context(transport), BuildCatalog(yaml, BrewfileParser.Parse(brew), mise), [],
            checker: new Checker([new Installed(installed)]));
        var outcome = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), terminal: false);

        outcome.Ok.Should().BeTrue();
        calls.Should().Equal("mise", "config", "python@3.14", "editor", "all");
    }
}
