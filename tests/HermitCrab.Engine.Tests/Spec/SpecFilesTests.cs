using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

/// <summary>The Spec view's engine side that needs no repo: git's changed lines, and an item's lines in a WinGet
/// configuration and mise's config. The file list and the save step's changes are tested over a fixture repo in
/// <c>SpecViewModelTests</c>.</summary>
[TestClass]
public sealed class SpecFilesTests
{
    [TestMethod]
    public void A_diffs_hunks_give_the_changed_lines_and_where_lines_went()
    {
        var changed = SpecFiles.ParseChangedLines("""
            diff --git a/Brewfile b/Brewfile
            --- a/Brewfile
            +++ b/Brewfile
            @@ -2 +2 @@
            -brew "git"
            +brew "git-lfs"
            @@ -5,0 +6,2 @@
            +brew "fd"
            +brew "bat"
            @@ -9,2 +10,0 @@
            -brew "wget"
            -brew "curl"
            """);

        changed.Changed.Should().BeEquivalentTo([2, 6, 7]);
        changed.RemovedBefore.Should().BeEquivalentTo(new Dictionary<int, int> { [11] = 2 });
    }

    [TestMethod]
    public void A_winget_package_is_its_whole_resource()
    {
        const string text = """
            properties:
              resources:
                - resource: Microsoft.WinGet.DSC/WinGetPackage
                  id: git
                  directives:
                    description: Git
                  settings:
                    id: Git.Git
                    source: winget

                - resource: Microsoft.WinGet.DSC/WinGetPackage
                  id: powertoys
                  settings:
                    id: Microsoft.PowerToys
                    source: winget
              configurationVersion: 0.2.0
            """;
        var file = new SpecFile(SpecFileGroup.Packages, Workspace.WingetConfigurationName, true, "Windows");
        var git = new CatalogItem(new SpecItem("Git.Git", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("Git.Git"));

        SpecFiles.ItemLines(file, text, git).Should().Equal(3, 4, 5, 6, 7, 8, 9);
        var powertoys = new CatalogItem(new SpecItem("Microsoft.PowerToys", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("Microsoft.PowerToys"));
        SpecFiles.ItemLines(file, text, powertoys).Should().Equal([11, 12, 13, 14, 15], "the last resource stops where the list does");
        SpecFiles.ItemLines(file with { Path = "configuration.work.dsc.yaml" }, text, git).Should().BeEmpty("it's the shared file's");
    }

    [TestMethod]
    public void A_profiles_brewfile_is_matched_by_its_exact_name_as_linux_tells_work_from_Work()
    {
        var awscli = new CatalogItem(new SpecItem("awscli", ItemKind.Package) { Backend = PackageBackend.Brew },
            new NativeEntry("awscli") { File = "Brewfile.work", Profile = "work" });
        var lower = new SpecFile(SpecFileGroup.Packages, "Brewfile.work", true, "work profile");

        SpecFiles.ItemLines(lower, "brew \"awscli\"\n", awscli).Should().Equal(1);
        SpecFiles.ItemLines(lower with { Path = "Brewfile.Work" }, "brew \"awscli\"\n", awscli).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, true)]
    [DataRow(TargetOs.Linux, false)]
    public async Task A_toolchain_script_applies_on_the_oses_the_catalog_runs_it_on(TargetOs os, bool applies)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = os };
        transport.WithFile("/repo/.chezmoiscripts/run_onchange_after_install-node-official.sh.tmpl", "x\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_after_install-rust-official.sh.tmpl", "x\n");
        var workspace = new Workspace(new CheckContext(transport, transport.Target, "/repo", new HermitCrab.Engine.Fleet.FleetState("test")), [], []);

        var files = await SpecFiles.ListAsync(workspace);

        files.Single(f => f.Name == "install-node-official.sh").Should().Match<SpecFile>(f => f.Applies == applies && f.For == "macOS");
        files.Single(f => f.Name == "install-rust-official.sh").Applies.Should().BeTrue("rustup's script runs on macOS and Linux");
    }

    [TestMethod]
    public void A_mise_tool_is_its_lines_in_the_tools_table()
    {
        const string text = "[settings]\nexperimental = true\n\n[tools]\nnode = \"22\"\nusage = \"latest\"\n";
        var file = new SpecFile(SpecFileGroup.Mise, "dot_config/mise/config.toml", true, "every machine");
        var usage = new CatalogItem(new SpecItem("usage", ItemKind.Package) { Backend = PackageBackend.Mise }, new NativeEntry("usage"));

        SpecFiles.ItemLines(file, text, usage).Should().Equal(6);
    }
}
