using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class RepoActionsCounterpartTests
{
    private static CatalogItem Brew(string id, string subtype = "brew") =>
        new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = subtype });

    private static CatalogItem Winget(string id) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry(id) { Subtype = "WinGetPackage" });

    [TestMethod]
    public void Another_oses_packages_are_homebrews_on_windows_and_wingets_elsewhere_and_a_cask_on_linux_is_not_one()
    {
        Counterparts.Of(Brew("tmux"), TargetOs.Windows)!.Package.Should().Be(new PackageRef(PackageSourceKind.BrewFormula, "tmux"));
        Counterparts.Of(Brew("firefox", "cask"), TargetOs.Windows)!.Package.Kind.Should().Be(PackageSourceKind.BrewCask);
        Counterparts.Of(Winget("Mozilla.Firefox"), TargetOs.MacOS)!.Package.Kind.Should().Be(PackageSourceKind.Winget);
        Counterparts.Of(Winget("Mozilla.Firefox"), TargetOs.Linux).Should().NotBeNull();

        Counterparts.Of(Brew("tmux"), TargetOs.MacOS).Should().BeNull("Homebrew installs it here");
        Counterparts.Of(Brew("firefox", "cask"), TargetOs.Linux).Should().BeNull("Homebrew checks a cask on Linux, and pairing has no Linux package for it");
        Counterparts.Of(Brew("Xcode", "mas"), TargetOs.Windows).Should().BeNull("a Mac App Store line isn't a package to pair");
        Counterparts.Of(Winget("Mozilla.Firefox"), TargetOs.Windows).Should().BeNull();
    }

    [TestMethod]
    public void The_plain_name_a_search_starts_from_drops_a_taps_path_and_a_winget_publisher()
    {
        Counterparts.PlainName(new PackageRef(PackageSourceKind.BrewFormula, "tursodatabase/tap/turso")).Should().Be("turso");
        Counterparts.PlainName(new PackageRef(PackageSourceKind.BrewCask, "firefox")).Should().Be("firefox");
        Counterparts.PlainName(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox")).Should().Be("Firefox");
        Counterparts.PlainName(new PackageRef(PackageSourceKind.Winget, "JetBrains.Toolbox.Beta")).Should().Be("Toolbox Beta");
    }

    /// <summary>A mark only takes out OSes the package manager doesn't run on, so on its own OS the package is checked
    /// and installed as before: it applies there, Homebrew on Linux still wants it, and the merged item is marked only
    /// where its OS can't install it.</summary>
    [TestMethod]
    public void On_its_own_os_a_marked_package_is_checked_and_installed_exactly_as_before()
    {
        var target = new FakeTransport().Target with { Os = TargetOs.Windows };
        var item = Brew("tmux").Item with { Os = [TargetOs.MacOS, TargetOs.Linux] };
        var spec = new MachineSpec([item]);
        var brewfile = new NativeSource(NativeSourceKind.Brewfile, "Brewfile", [new NativeEntry("tmux") { Subtype = "brew" }]);
        var merged = ItemCatalog.Build(spec, [brewfile]).Items.Single();

        merged.Native.Should().NotBeNull("the entry merges with its Brewfile line");
        Counterparts.IsMarked(merged, TargetOs.Windows).Should().BeTrue();
        foreach (var os in new[] { TargetOs.MacOS, TargetOs.Linux })
        {
            Applicability.WhyNot(merged.Item, target with { Os = os }).Should().BeNull($"on {os} it's checked as before");
            Counterparts.IsMarked(merged, os).Should().BeFalse();
        }

        Prerequisites.WantsLinuxHomebrew([merged], null).Should().BeTrue();
        Applicability.WhyNot(merged.Item, target).Should().Be("Only for macOS and Linux; this machine runs Windows.");
    }
}
