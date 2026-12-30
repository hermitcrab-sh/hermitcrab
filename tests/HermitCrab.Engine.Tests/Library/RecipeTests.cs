using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Library;

[TestClass]
public sealed class RecipeTests
{
    private static readonly SpecItem MacTailscale = new("tailscale-app", ItemKind.Package)
        { Backend = PackageBackend.Brew, Recipe = new LibraryRef("tailscale", 1) };
    private static readonly SpecItem WindowsTailscale = new("Tailscale.Tailscale", ItemKind.Package)
        { Backend = PackageBackend.Winget, Recipe = new LibraryRef("tailscale", 1) };

    private static readonly Recipe Tailscale = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;

    // Every package is installed: what's left to check is its setup.
    private sealed class Installed : IBackend
    {
        public string Name => "packages";
        public bool Handles(CatalogItem item) => item.Kind == ItemKind.Package;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, ItemState.Ok, "Installed."))]);
    }

    private static CatalogItem Catalog(SpecItem package, TargetOs os, LibraryFile? library = null) =>
        ItemCatalog.Build(new([package]), [], null, os, library).Items.Single();

    private static async Task<ItemResult> CheckAsync(CatalogItem item, FakeTransport transport) =>
        (await new Checker([new Installed()]).CheckAllAsync([item], Context(transport))).Single();

    [TestMethod]
    public void The_catalog_keeps_the_stage_and_wait_when_resolving_a_pinned_recipe()
    {
        var item = Catalog(MacTailscale with { Stage = 10, SetupWait = true }, TargetOs.MacOS);

        item.Recipe!.Recipe.Should().Be(new LibraryRef("tailscale", 1));
        (item.Item.SetupCheck, item.Item.SetupLaunch, item.Item.Stage, item.Item.SetupWait).Should().Be((null, null, 10, true));
    }

    [TestMethod]
    public void The_recipe_supplies_the_setup_check_launch_and_instructions_for_this_os()
    {
        var mac = Tailscale.Packages.Single(p => p.Os == "macos");
        var windows = Tailscale.Packages.Single(p => p.Os == "windows");

        var onMac = Catalog(MacTailscale, TargetOs.MacOS);
        var onWindows = Catalog(WindowsTailscale, TargetOs.Windows);

        (onMac.SetupCheck, onMac.SetupLaunch, onMac.RecipeProblem).Should().Be((mac.CheckCommand, "open -a Tailscale", null));
        onMac.Recipe!.Instructions.Should().Contain("sign in");
        onWindows.SetupCheck.Should().Be(windows.CheckCommand).And.Contain("tailscale.exe");
        onWindows.SetupLaunch.Should().StartWith("Start-Process -FilePath (Join-Path $env:ProgramFiles 'Tailscale\\tailscale-ipn.exe')");
        onMac.Item.SetupCheck.Should().BeNull("nothing is written into the spec item itself");
    }

    [TestMethod]
    public void A_group_can_specify_the_same_check_and_launch_commands_explicitly()
    {
        foreach (var package in Tailscale.Packages)
        {
            var os = package.Os == "macos" ? TargetOs.MacOS : TargetOs.Windows;
            var manager = os == TargetOs.MacOS ? "cask" : "winget";
            var yaml = $$"""
                groups:
                  network:
                    apps:
                      - id: "{{manager}}:{{package.Id}}"
                        setup-check: |-
                          {{package.CheckCommand.Replace("\n", "\n          ")}}
                        setup-launch: {{package.LaunchCommand}}
                profiles:
                  work: {includes: [network]}
                """;
            var preview = ProfileComposer.Preview(yaml, "work", os);
            preview.Diagnostics.Should().BeEmpty();
            var choice = (ProfileComposer.PackageChoice)preview.Items.Single().Choice!;
            (choice.SetupCheck, choice.SetupLaunch).Should().Be((package.CheckCommand, package.LaunchCommand));
        }
    }

    [TestMethod]
    public void An_explicit_setup_check_or_launch_wins_over_the_recipes()
    {
        var check = Catalog(MacTailscale with { SetupCheck = "my-check" }, TargetOs.MacOS);
        var launch = Catalog(MacTailscale with { SetupLaunch = "my-launch" }, TargetOs.MacOS);

        (check.SetupCheck, check.SetupLaunch).Should().Be(("my-check", "open -a Tailscale"));
        (launch.SetupCheck, launch.SetupLaunch).Should().Be((Tailscale.Packages[0].CheckCommand, "my-launch"));
    }

    [TestMethod]
    [DataRow("tailscale")]
    [DataRow("Tailscale@1")]
    [DataRow("tailscale@latest")]
    [DataRow("tailscale@0")]
    public void Malformed_recipe_references_are_rejected(string value) =>
        LibraryRef.Parse(value).Should().BeNull();

    [TestMethod]
    public void A_recipe_only_resolves_for_packages()
    {
        var setting = new SpecItem("x", ItemKind.Setting) { Recipe = Tailscale.Ref };
        RecipeCatalog.Resolve(setting, TargetOs.MacOS).Setup.Should().BeNull();
    }

    [TestMethod]
    [DataRow("setup-check: ''")]
    [DataRow("setup-launch: open")]
    [DataRow("setup-wait: true")]
    public void Package_setup_requires_a_nonempty_check(string fields)
    {
        var yaml = $$"""
            groups:
              network:
                apps: [{id: 'cask:tailscale-app', {{fields}} }]
            profiles:
              work: {includes: [network]}
            """;
        ProfileComposer.Preview(yaml, "work", TargetOs.MacOS).Diagnostics.Should()
            .Contain(d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("setup-check"));
    }

    [TestMethod]
    [DataRow("nosuch@1", "tailscale-app", PackageBackend.Brew, TargetOs.MacOS, "This HermitCrab's library has no recipe called nosuch, so it can't check this app's setup.")]
    [DataRow("tailscale@7", "tailscale-app", PackageBackend.Brew, TargetOs.MacOS, "This HermitCrab's library has the tailscale recipe up to version 1, not 7, so it can't check this app's setup.")]
    [DataRow("tailscale@1", "tailscale", PackageBackend.Brew, TargetOs.MacOS, "On macOS the tailscale@1 recipe is for tailscale-app (Homebrew), not this package, so its setup can't be checked.")]
    [DataRow("tailscale@1", "Tailscale.Tailscale", PackageBackend.Brew, TargetOs.MacOS, "On macOS the tailscale@1 recipe is for tailscale-app (Homebrew), not this package")]
    [DataRow("tailscale@1", "tailscale-app", PackageBackend.Brew, TargetOs.Linux, "The tailscale@1 recipe has nothing for Linux, so this app's setup can't be checked here.")]
    public async Task A_recipe_this_library_cant_give_the_package_loads_and_reports_why_it_cant_be_checked(
        string recipe, string id, PackageBackend backend, TargetOs os, string why)
    {
        var package = new SpecItem(id, ItemKind.Package) { Backend = backend, Recipe = LibraryRef.Parse(recipe), SetupWait = true };
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = os };

        var item = Catalog(package, os);
        var result = await CheckAsync(item, transport);

        item.SetupCheck.Should().BeNull();
        result.State.Should().Be(ItemState.CheckFailed, "an item whose setup can't be checked never counts as set up");
        result.Summary.Should().StartWith(why);
        MachineSetup.NeedsSetup(result).Should().BeTrue();
        transport.Calls.Should().BeEmpty("nothing runs for it");
    }

    [TestMethod]
    public async Task A_check_that_prints_nothing_shows_the_recipes_instructions()
    {
        var library = LibraryFileTests.Parse(LibraryFileTests.File(1, recipes: """
            {"id": "app", "version": 1, "title": "App", "description": "Signed in.",
             "packages": [{"os": "macos", "backend": "brew", "id": "app", "check": ["exit 1"], "instructions": "Sign in to App."}]}
            """));
        var transport = new FakeTransport().Expect(c => c.Executable == "/bin/sh" && c.Arguments[^1] == "exit 1", Results.Fail("", exitCode: 1));

        var package = new SpecItem("app", ItemKind.Package) { Backend = PackageBackend.Brew, Recipe = new LibraryRef("app", 1) };
        var item = Catalog(package, TargetOs.MacOS, library);
        var result = await CheckAsync(item, transport);

        (result.State, result.Summary).Should().Be((ItemState.Manual, "Installed. Sign in to App."));
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, "Running", ItemState.Ok, "")]
    [DataRow(TargetOs.MacOS, "Stopped", ItemState.Ok, "")]
    [DataRow(TargetOs.MacOS, "NeedsMachineAuth", ItemState.Manual, "Installed. Signed in. Ask your tailnet's admin to approve this Mac.")]
    [DataRow(TargetOs.MacOS, "NeedsLogin", ItemState.Manual, "Installed. In Tailscale, allow its network extension and VPN configuration when macOS asks, then sign in.")]
    [DataRow(TargetOs.MacOS, null, ItemState.Manual, "then sign in.")]
    [DataRow(TargetOs.Windows, "Running", ItemState.Ok, "")]
    [DataRow(TargetOs.Windows, "NeedsMachineAuth", ItemState.Manual, "Installed. Signed in. Ask your tailnet's admin to approve this PC.")]
    [DataRow(TargetOs.Windows, "NeedsLogin", ItemState.Manual, "Installed. Choose Log in from the Tailscale icon in the taskbar notification area.")]
    public async Task Tailscale_through_its_recipe_is_set_up_once_signed_in_and_otherwise_says_what_to_do(TargetOs os, string? state, ItemState expected, string says)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var local = new LocalTransport();
        if (os == TargetOs.Windows && (await local.RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-Command", "exit 0"))).Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows recipe needs PowerShell.");
        }

        var item = Catalog(os == TargetOs.MacOS ? MacTailscale : WindowsTailscale, os);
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

            // The checker runs the recipe's check as on that OS; here it runs on this machine with the stand-in first.
            var transport = new FakeTransport().Expect(c => c.Executable is "/bin/sh" or "pwsh", c => local.RunAsync(c with
            {
                WorkingDirectory = null,
                Environment = new Dictionary<string, string> { ["PATH"] = $"{bin}:{Environment.GetEnvironmentVariable("PATH")}" },
            }).GetAwaiter().GetResult());
            transport.Target = transport.Target with { Os = os };

            var result = await CheckAsync(item, transport);

            result.State.Should().Be(expected, result.Summary);
            if (says.Length > 0)
            {
                result.Summary.Should().EndWith(says);
            }

            transport.Calls.Should().ContainSingle().Which.Arguments[^1].Should().Be(item.SetupCheck);
            return true;
        });
    }

    [TestMethod]
    public async Task The_windows_recipe_commands_parse_without_running_any_launcher()
    {
        var windows = Tailscale.Packages.Single(p => p.Os == "windows");
        var script = string.Join('\n', new[] { windows.CheckCommand, windows.LaunchCommand! }
            .Select(s => $"[void][scriptblock]::Create('{s.Replace("'", "''", StringComparison.Ordinal)}')"));

        var run = await new LocalTransport().RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference = 'Stop'\n" + script));
        if (run.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows recipe needs PowerShell.");
        }

        run.Ok.Should().BeTrue("the scripts must parse: {0}", run.Stderr);
    }
}
