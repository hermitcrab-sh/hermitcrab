using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>
/// Uninstalling is only ever a person's choice for one item in the TUI. None of the automatic paths (fix, the whole
/// apply, setting up) runs an uninstall, for an item that's installed but no longer in the spec or one that's drifted:
/// every command they start is recorded and none of them says <c>uninstall</c>.
/// </summary>
[TestClass]
public sealed class NeverUninstallsTests
{
    private const string PackagesScript = ".chezmoiscripts/run_onchange_before_install-packages.sh";

    // Installed, and only the Brewfile still lists it: taken out of hermitcrab.yaml.
    private static readonly CatalogItem Ripgrep = new(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("ripgrep") { Subtype = "brew" });

    private static readonly CatalogItem Ghostty = Item(new SpecItem("ghostty", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("ghostty") { Subtype = "cask" });

    private static readonly CatalogItem Node = Item(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "22" });

    /// <summary>ripgrep is installed but out of the spec, ghostty is drifted, and node is drifted by Homebrew's copy.</summary>
    private static IReadOnlyList<ItemResult> Checked() =>
    [
        new ItemResult(Ripgrep, ItemState.Ok, "Installed.") { Version = new PackageVersion("14.1.1", null, false) },
        new ItemResult(Ghostty, ItemState.Drifted, "Not as the Brewfile says."),
        new ItemResult(Node, ItemState.Drifted, "Also installed by Homebrew.")
        {
            Toolchain = new ToolchainFindings(ItemState.Ok, [new OtherInstall("Homebrew", "node 26.1.0", "brew uninstall node")]),
        },
    ];

    /// <summary>A machine that says yes to everything, records every command, and remembers a tool that has since left the
    /// spec altogether.</summary>
    private static FakeTransport Machine() => new FakeTransport()
        .Expect(c => c.Arguments.Contains("managed"), Results.Ok(PackagesScript + "\n"))
        .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
        .Expect("/bin/sh", ["-c"], Results.Ok("/bin/zsh"))
        .Expect(_ => true, Results.Ok())
        .WithFile("/repo/" + PackagesScript, "brew bundle\n");

    private static FleetState Remembered(FakeTransport transport) =>
        new FleetState(transport.Target.Hostname).WithResults(
            [new ItemResult(new CatalogItem(new SpecItem("fd", ItemKind.Package) { Backend = PackageBackend.Brew }, null), ItemState.Ok, "")],
            DateTimeOffset.UtcNow);

    private static void NothingUninstalled(FakeTransport transport)
    {
        // Each path must get as far as chezmoi apply, where an uninstall would have run if it ever did: a path that
        // stopped at planning would pass for the wrong reason.
        transport.Calls.Should().Contain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"), "the path under test got as far as applying");
        transport.Calls.Should().NotContain(c => Mentions(c, "uninstall"), "only a person uninstalls, one item at a time");
    }

    private static bool Mentions(CommandRequest c, string word) =>
        c.Executable.Contains(word, StringComparison.OrdinalIgnoreCase) || c.Arguments.Any(a => a.Contains(word, StringComparison.OrdinalIgnoreCase));

    private sealed class Answering(IReadOnlyList<ItemResult> results) : IBackend
    {
        public string Name => "scripted";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => results.First(r => r.Id == i.Id))]);
    }

    private static Workspace Workspace(FakeTransport transport) =>
        new(Context(transport, Remembered(transport)), [Ripgrep, Ghostty, Node], [], checker: new Checker([new Answering(Checked())]));

    [TestMethod]
    public async Task A_fix_plans_and_applies_no_uninstall()
    {
        var transport = Machine();
        var context = Context(transport, Remembered(transport));

        var plan = await new Fixer().PlanAsync(Checked(), context);
        await new Fixer().ApplyAsync(plan, context);

        plan.Actions.SelectMany(a => a.Items).Should().NotContain(Ripgrep, "an installed item is left as it is");
        plan.Refused.Should().Contain(r => r.Id == "node", "another install is a person's to remove");
        NothingUninstalled(transport);
    }

    [TestMethod]
    public async Task Applying_everything_runs_no_uninstall()
    {
        var transport = Machine();
        var context = Context(transport, Remembered(transport));

        var plan = await new Fixer { WithTerminal = true }.PlanAsync(Checked(), context);
        await new Fixer { WithTerminal = true }.ApplyAllAsync(plan, context, terminal: true, overwrite: true);

        NothingUninstalled(transport);
    }

    [TestMethod]
    public async Task Setting_up_the_machine_runs_no_uninstall()
    {
        var transport = Machine();
        var workspace = Workspace(transport);

        var plan = await MachineSetup.PlanAsync(workspace);
        await MachineSetup.ApplyAsync(workspace, plan, terminal: true, overwrite: true);

        NothingUninstalled(transport);
    }

    [TestMethod]
    public async Task Hermitcrab_setup_with_yes_runs_no_uninstall()
    {
        var transport = Machine();

        await new SetupRun(transport, new YesHost()).MachineAsync(Workspace(transport), new SetupOptions(Yes: true, OverwriteLocalChanges: true));

        transport.Calls.Should().Contain(c => c.Interactive && c.Arguments.Contains("apply"), "setup got as far as applying");
        NothingUninstalled(transport);
    }

    private sealed class YesHost : ISetupHost
    {
        public void Say(string text)
        {
        }

        public bool Confirm(string question) => true;

        public string? Choose(string question, IReadOnlyList<string> choices) => choices.FirstOrDefault();

        public string? Path { get; set; } = "/usr/bin:/bin";

        public bool HasTerminal => true;
    }
}
