using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsPackageTests
{
    [TestMethod]
    public void A_profile_package_counts_as_listed_for_that_profile_and_the_shared_file()
    {
        var transport = new FakeTransport();
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));
        var item = new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["office"] };
        var native = new NativeEntry("ripgrep") { Subtype = "brew", File = "Brewfile.office", Profile = "office" };
        var actions = new RepoActions(new Workspace(context, [new CatalogItem(item, native)], []));
        var hit = new PackageHit(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep");

        actions.AlreadyListed(hit, new PackageDestination("Brewfile.office", "office")).Should().Be("ripgrep is already in Brewfile.office.");
        actions.AlreadyListed(hit, new PackageDestination("Brewfile", null)).Should().Be("ripgrep is already in Brewfile.office.");
        actions.AlreadyListed(hit, new PackageDestination("Brewfile.home", "home")).Should().BeNull();
    }

    /// <summary>One failing unit stops the whole winget configure, on every machine (see Toolchains in how-it-works).</summary>
    [TestMethod]
    [DataRow("jdx.mise", "winget", "its dependencies fail to install. Add a tool from mise's own results instead")]
    [DataRow("9NQ7512CXL7T", "msstore", "is the Python install manager, an MSIX package")]
    [DataRow("Python.PythonInstallManager", "winget", "is the Python install manager, an MSIX package")]
    [DataRow("9NZVDKPMR9RD", "msstore", "comes from the Microsoft Store")]
    [DataRow("Contoso.Tool", "contoso", "comes from the contoso source, but the WinGet configuration installs from winget's")]
    public void Packages_that_fail_inside_winget_configure_are_refused(string id, string source, string says)
    {
        RepoActions.WingetRefusal(new PackageRef(PackageSourceKind.Winget, id) { Channel = source }).Should().Contain(says);
    }

    [TestMethod]
    public void The_preview_names_the_source_the_configuration_is_written_with() =>
        RepoActions.PackageEntry(new PackageRef(PackageSourceKind.Winget, "Git.Git") { Channel = "contoso" }).Should().Be("Git.Git (from winget)");

    [TestMethod]
    public void Only_winget_results_are_checked_for_what_fails_inside_winget_configure()
    {
        RepoActions.WingetRefusal(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox") { Channel = "winget" }).Should().BeNull();
        RepoActions.WingetRefusal(new PackageRef(PackageSourceKind.Mise, "jdx.mise")).Should().BeNull();
        RepoActions.WingetRefusal(new PackageRef(PackageSourceKind.BrewFormula, "mise")).Should().BeNull();
    }

    [TestMethod]
    [DataRow(PackageSourceKind.Winget, TargetOs.MacOS, "Windows")]
    [DataRow(PackageSourceKind.Winget, TargetOs.Linux, "Windows")]
    [DataRow(PackageSourceKind.Winget, TargetOs.Windows, null)]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.Windows, "macOS")]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.Linux, "macOS")]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.MacOS, null)]
    [DataRow(PackageSourceKind.BrewFormula, TargetOs.Windows, "macOS and Linux")]
    [DataRow(PackageSourceKind.BrewFormula, TargetOs.Linux, null)]
    [DataRow(PackageSourceKind.Mise, TargetOs.Windows, null)]
    [DataRow(PackageSourceKind.MasApp, TargetOs.Linux, "macOS")]
    [DataRow(PackageSourceKind.MasApp, TargetOs.MacOS, null)]
    public void Other_os_names_where_a_package_installs_when_it_isnt_here(PackageSourceKind kind, TargetOs os, string? other)
    {
        var transport = new FakeTransport();
        var context = new CheckContext(transport, transport.Target with { Os = os }, "/repo", new FleetState("t"));
        var actions = new RepoActions(new Workspace(context, [], []));

        actions.OtherOs(new PackageRef(kind, "x")).Should().Be(other);
    }
}
