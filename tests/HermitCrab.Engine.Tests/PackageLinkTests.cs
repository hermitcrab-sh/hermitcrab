using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>Links between native Homebrew and WinGet packages and how the catalog presents them.</summary>
[TestClass]
public sealed class PackageLinkTests
{
    private const string AwsCli = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n";

    private static PackageRef Formula(string id) => new(PackageSourceKind.BrewFormula, id);

    private static PackageRef Cask(string id) => new(PackageSourceKind.BrewCask, id);

    private static IReadOnlyList<CatalogItem> Catalog(TargetOs? os, string brewfile, string? winget = AwsCli, SpecItem? spec = null)
    {
        List<NativeSource> sources = [BrewfileParser.Parse(brewfile)];
        if (winget is not null)
        {
            sources.Add(WingetConfigurationParser.Parse(winget).ToNativeSource(Workspace.WingetConfigurationName));
        }

        return ItemCatalog.Build(new MachineSpec(spec is null ? [] : [spec]), sources, null, os).Items;
    }

    [TestMethod]
    public void The_link_preview_names_both_packages_in_either_order()
    {
        var brew = Formula("awscli");
        var winget = new PackageRef(PackageSourceKind.Winget, "Amazon.AWSCLI");
        const string expected = "brew \"awscli\" # winget: Amazon.AWSCLI";
        RepoActions.LinkEntry(brew, winget).Should().Be(expected);
        RepoActions.LinkEntry(winget, brew).Should().Be(expected);
        RepoActions.LinkEntry(brew, Cask("firefox")).Should().BeNull();
    }

    // ---- the comment ----

    [TestMethod]
    public void A_link_is_a_plain_winget_id_in_the_lines_comment_and_nothing_else_counts()
    {
        string? Link(string line) => BrewfileParser.Parse(line).Entries.Single().Link;

        Link("brew \"awscli\" # winget: Amazon.AWSCLI").Should().Be("Amazon.AWSCLI");
        Link("brew \"awscli\"   #winget:Amazon.AWSCLI").Should().Be("Amazon.AWSCLI");
        Link("cask \"firefox\" # the browser; winget: Mozilla.Firefox.").Should().Be("Mozilla.Firefox", "a sentence's full stop isn't part of it");
        Link("brew \"awscli\", args: [\"with-#hash\"] # WinGet: Amazon.AWSCLI").Should().Be("Amazon.AWSCLI", "a # in a string isn't the comment");
        Link("cask \"firefox\" # winget: Mozilla.Firefox\r").Should().Be("Mozilla.Firefox", "a CRLF file");

        Link("brew \"awscli\"").Should().BeNull();
        Link("brew \"awscli\" # see winget.run").Should().BeNull();
        Link("brew \"awscli\" # notwinget: Amazon.AWSCLI").Should().BeNull("only the word on its own");
        Link("brew \"awscli\" # winget: Amazon/AWSCLI").Should().BeNull("not written like a WinGet id");
        Link("brew \"awscli\" # winget: $(rm -rf ~)").Should().BeNull("the file is untrusted");
        Link("brew \"awscli\" # winget: " + new string('a', 200)).Should().BeNull("longer than any id");
        Link("brew \"winget: Amazon.AWSCLI\"").Should().BeNull("the name isn't a comment");
        BrewfileParser.Parse("mas \"Xcode\", id: 497799835 # winget: Foo.Bar").Entries.Single().Link.Should().BeNull("only a formula or cask has one");
    }

    [TestMethod]
    public void Linking_adds_the_comment_keeps_one_already_there_and_replaces_an_older_link()
    {
        string Linked(string line) => PackageLinks.WithLink(line, Formula("awscli"), "Amazon.AWSCLI", "Brewfile").Text!;

        Linked("brew \"awscli\"\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" # pinned for work\n").Should().Be("brew \"awscli\" # pinned for work; winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" # winget: Old.Id\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" # winget: Amazon.AWSCLI\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" #\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
    }

    [TestMethod]
    public void Linking_changes_only_that_line_keeping_every_other_line_comment_and_crlf()
    {
        const string brewfile = "# my tools\r\ntap \"homebrew/bundle\"\r\nbrew \"git\" # always\r\nbrew \"awscli\"\r\nif OS.mac?\r\n  cask \"firefox\"\r\nend\r\n";

        var (text, problem) = PackageLinks.WithLink(brewfile, Formula("awscli"), "Amazon.AWSCLI", "Brewfile");

        problem.Should().BeNull();
        text.Should().Be("# my tools\r\ntap \"homebrew/bundle\"\r\nbrew \"git\" # always\r\nbrew \"awscli\" # winget: Amazon.AWSCLI\r\nif OS.mac?\r\n  cask \"firefox\"\r\nend\r\n");
        PackageLinks.WithoutLink(text!, Formula("awscli"), "Brewfile").Text.Should().Be(brewfile, "taking the link off leaves the file as it was");
    }

    [TestMethod]
    public void Taking_a_link_off_leaves_the_rest_of_the_comment()
    {
        string Unlinked(string line) => PackageLinks.WithoutLink(line, Cask("firefox"), "Brewfile").Text!;

        Unlinked("cask \"firefox\" # pinned; winget: Mozilla.Firefox\n").Should().Be("cask \"firefox\" # pinned\n");
        Unlinked("cask \"firefox\" # winget: Mozilla.Firefox; pinned\n").Should().Be("cask \"firefox\" # pinned\n");
        Unlinked("cask \"firefox\" # a; winget: Mozilla.Firefox; b\n").Should().Be("cask \"firefox\" # a; b\n");
        Unlinked("cask \"firefox\" # winget: Mozilla.Firefox\n").Should().Be("cask \"firefox\"\n");
        Unlinked("cask \"firefox\" # pinned\n").Should().Be("cask \"firefox\" # pinned\n", "nothing to take off");
    }

    [TestMethod]
    public void A_line_found_by_another_name_a_missing_line_and_a_bad_id_are_handled()
    {
        PackageLinks.WithLink("cask \"homebrew/cask/firefox\"\n", Cask("firefox"), "Mozilla.Firefox", "Brewfile").Text
            .Should().Be("cask \"homebrew/cask/firefox\" # winget: Mozilla.Firefox\n", "a tap's name by its short one");
        PackageLinks.WithLink("brew \"aws\"\n", Formula("awscli"), "Amazon.AWSCLI", "Brewfile", ["aws"]).Text
            .Should().Be("brew \"aws\" # winget: Amazon.AWSCLI\n", "an alias the search knows it by");

        PackageLinks.WithLink("brew \"git\"\n", Formula("awscli"), "Amazon.AWSCLI", "Brewfile")
            .Should().Be(((string?)null, "Brewfile has no line for awscli, so it isn't linked."));
        PackageLinks.WithLink("brew \"awscli\"\n", Formula("awscli"), "Amazon AWSCLI", "Brewfile").Problem
            .Should().Be("Amazon AWSCLI isn't written like a WinGet id, so it isn't linked.");
    }

    // ---- the catalog ----

    [TestMethod]
    public void On_windows_the_winget_item_stands_for_both_and_homebrews_has_no_row()
    {
        var items = Catalog(TargetOs.Windows, "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n");

        items.Select(i => i.Id).Should().Equal("git", "Amazon.AWSCLI");
        var aws = items.Single(i => i.Id == "Amazon.AWSCLI");
        aws.Item.Backend.Should().Be(PackageBackend.Winget, "this OS's package, with its own id");
        aws.Linked!.Id.Should().Be("awscli");
        aws.Linked.Item.Backend.Should().Be(PackageBackend.Brew);
        aws.Linked.Native!.Location!.Value.Line.Should().Be(2);
        Applicability.CantCheckHere(aws, new FakeTransport().Target with { Os = TargetOs.Windows }).Should().BeNull("it's checked here");
    }

    [TestMethod]
    public void On_a_mac_and_linux_the_homebrew_item_stands_for_both()
    {
        foreach (var os in new[] { TargetOs.MacOS, TargetOs.Linux })
        {
            var items = Catalog(os, "brew \"awscli\" # winget: Amazon.AWSCLI\n");

            items.Should().ContainSingle(os.ToString());
            items[0].Id.Should().Be("awscli");
            items[0].Linked!.Id.Should().Be("Amazon.AWSCLI");
        }
    }

    [TestMethod]
    public void A_link_whose_winget_package_isnt_in_the_repo_is_no_link_and_without_an_os_nothing_folds()
    {
        var stale = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Amazon.AWSCLI\n", winget: null);
        stale.Should().ContainSingle().Which.Linked.Should().BeNull("the WinGet package was taken out: the Homebrew one is a row of its own again");

        var other = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Other.Thing\n");
        other.Select(i => i.Id).Should().BeEquivalentTo(["awscli", "Amazon.AWSCLI"]);
        other.Should().OnlyContain(i => i.Linked == null);

        Catalog(null, "brew \"awscli\" # winget: Amazon.AWSCLI\n").Should().HaveCount(2);
    }

    [TestMethod]
    public void Two_lines_linking_one_winget_package_give_it_to_the_first_and_ids_match_without_case()
    {
        var items = Catalog(TargetOs.MacOS, "brew \"awscli\" # winget: amazon.awscli\nbrew \"aws-shell\" # winget: Amazon.AWSCLI\n");

        items.Single(i => i.Id == "awscli").Linked!.Id.Should().Be("Amazon.AWSCLI");
        items.Single(i => i.Id == "aws-shell").Linked.Should().BeNull();
        items.Should().HaveCount(2);
    }

    [TestMethod]
    public void A_spec_entry_on_either_side_keeps_its_id_and_note()
    {
        var spec = new SpecItem("awscli", ItemKind.Package) { Backend = PackageBackend.Brew, Note = "for the deploy scripts" };
        var items = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Amazon.AWSCLI\n", spec: spec);

        var aws = items.Should().ContainSingle().Which;
        aws.Id.Should().Be("Amazon.AWSCLI");
        aws.Linked!.Id.Should().Be("awscli");
        aws.Linked.InSpec.Should().BeTrue();
        aws.Linked.Item.Note.Should().Be("for the deploy scripts");
    }

    [TestMethod]
    public void The_workspace_lists_one_item_per_app_and_knows_every_package_for_what_is_already_listed()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var items = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Amazon.AWSCLI\n");
        var workspace = new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), items, []);

        workspace.Items.Should().ContainSingle();
        workspace.AllItems.Select(i => i.Id).Should().Equal("Amazon.AWSCLI", "awscli");
        new RepoActions(workspace).AlreadyListed(new PackageHit(Formula("awscli"), "awscli"), new PackageDestination("Brewfile", null))
            .Should().Be("awscli is already in Brewfile.", "the linked package is still in the repo");
        new RepoActions(workspace).ForeignPackages.Should().BeEmpty("a linked Homebrew package isn't one to find a Windows package for");
    }
}
