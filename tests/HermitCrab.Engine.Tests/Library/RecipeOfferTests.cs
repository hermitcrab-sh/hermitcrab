using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

/// <summary>Recipe matching, version pins and presentation of library changes.</summary>
[TestClass]
public sealed class RecipeOfferTests
{
    private static readonly Recipe V1 = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;

    // Version 2 changes the Mac's check and keeps the Windows package as it was.
    private static readonly Recipe V2 = V1 with
    {
        Version = 2,
        Packages = [.. V1.Packages.Select(p => p.Os == "macos" ? p with { Check = [.. p.Check.Take(2), "exit 0"] } : p)],
    };

    // Version 3 has only the Mac's package.
    private static readonly Recipe MacOnly = V1 with { Version = 3, Packages = [.. V1.Packages.Where(p => p.Os == "macos")] };

    private static LibraryFile With(params Recipe[] recipes) => LibraryLoader.BuiltIn with { Recipes = [.. LibraryLoader.BuiltIn.Recipes, .. recipes] };

    private static IReadOnlyList<CatalogItem> Pinned(LibraryFile library, int version = 1)
    {
        var recipe = new LibraryRef("tailscale", version);
        var spec = new MachineSpec([
            new SpecItem("tailscale-app", ItemKind.Package) { Backend = PackageBackend.Brew, Recipe = recipe },
            new SpecItem("Tailscale.Tailscale", ItemKind.Package) { Backend = PackageBackend.Winget, Recipe = recipe },
        ]);
        var brew = BrewfileParser.Parse("cask \"tailscale-app\"\n");
        var winget = WingetConfigurationParser.Parse(RepoSetup.WingetConfiguration([("Tailscale.Tailscale", "winget")]))
            .ToNativeSource(Workspace.WingetConfigurationName);
        return ItemCatalog.Build(spec, [brew, winget], os: TargetOs.MacOS, library: library).Items;
    }

    // ---- Which package a recipe is for ----

    [TestMethod]
    public void A_recipe_is_offered_for_a_package_it_has_an_entry_for_on_every_os_it_installs_on()
    {
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"))!.Ref.Should().Be(V1.Ref, "a cask is macOS only, and the recipe has it there");
        RecipeMatch.For(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale"))!.Ref.Should().Be(V1.Ref);
    }

    [TestMethod]
    [DataRow(PackageSourceKind.BrewFormula, "tailscale-app", DisplayName = "a formula installs on Linux too, where the recipe has nothing")]
    [DataRow(PackageSourceKind.Mise, "tailscale-app", DisplayName = "another backend")]
    [DataRow(PackageSourceKind.Winget, "tailscale.tailscale", DisplayName = "another id: ids match exactly")]
    [DataRow(PackageSourceKind.BrewCask, "tailscale", DisplayName = "another package")]
    public void No_recipe_is_offered_unless_os_backend_and_id_all_match(PackageSourceKind kind, string id)
    {
        RecipeMatch.For(new PackageRef(kind, id)).Should().BeNull();
    }

    [TestMethod]
    public void An_app_store_app_is_for_macos_only_so_a_recipe_with_its_mac_entry_is_offered_for_it()
    {
        var app = new Recipe("app", 1, "App", "Set up.", [new RecipePackage("macos", "brew", "Xcode", ["exit 0"])]);
        var library = With(app);

        RecipeMatch.For(new PackageRef(PackageSourceKind.MasApp, "Xcode") { AppStoreId = 497799835 }, library: library)!.Ref.Should().Be(app.Ref);
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewFormula, "Xcode"), library: library).Should().BeNull("a formula installs on Linux too");
    }

    [TestMethod]
    public void A_formula_limited_to_the_os_the_recipe_has_it_for_is_offered_it()
    {
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewFormula, "tailscale-app"), TargetOs.MacOS)!.Ref.Should().Be(V1.Ref);
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewFormula, "tailscale-app"), TargetOs.Linux).Should().BeNull();
    }

    [TestMethod]
    public void Covering_needs_an_entry_with_the_same_os_backend_and_id_for_each_os()
    {
        var mac = V1.Packages.Single(p => p.Os == "macos");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, [TargetOs.MacOS]).Should().BeTrue();
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, [TargetOs.MacOS, TargetOs.Linux]).Should().BeFalse("nothing for Linux");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, [TargetOs.Windows]).Should().BeFalse("its brew entry is for macOS");
        RecipeMatch.Covers(V1, PackageBackend.Winget, mac.Id, [TargetOs.MacOS]).Should().BeFalse("another backend");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id + "x", [TargetOs.MacOS]).Should().BeFalse("another id");
        RecipeMatch.Covers(V1, PackageBackend.Brew, mac.Id, []).Should().BeFalse("an item for no OS is covered by nothing");
    }

    [TestMethod]
    public void The_newest_version_that_covers_the_package_is_offered()
    {
        RecipeMatch.For(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"), library: With(V2))!.Ref.Should().Be(V2.Ref);
        RecipeMatch.For(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale"), library: With(V2, MacOnly))!.Ref
            .Should().Be(V2.Ref, "version 3 has nothing for Windows");
    }

    [TestMethod]
    public void A_newer_version_is_offered_but_the_item_still_checks_with_the_version_it_pins()
    {
        var items = Pinned(With(V2));
        var mac = items.Single(i => i.Id == "tailscale-app");

        RepoActions.NewerFor(mac, With(V2)).Should().Be(V2.Ref);
        mac.SetupCheck.Should().Be(V1.Packages.Single(p => p.Os == "macos").CheckCommand, "nothing moves the pin by itself");
        mac.RecipeProblem.Should().BeNull();
    }

    [TestMethod]
    public void No_newer_version_is_offered_for_the_newest_or_one_that_doesnt_fit_or_one_the_library_hasnt_got()
    {
        var items = Pinned(With(V2));
        RepoActions.NewerFor(items.Single(i => i.Id == "tailscale-app"), LibraryLoader.BuiltIn).Should().BeNull("1 is the newest there is");
        RepoActions.NewerFor(items.Single(i => i.Id == "Tailscale.Tailscale"), With(MacOnly)).Should().BeNull("version 3 has nothing for Windows");

        var onTwo = Pinned(With(V2), 2);
        RepoActions.NewerFor(onTwo.Single(i => i.Id == "tailscale-app"), With(V2)).Should().BeNull("version 1 is older, and a pin never moves down");

        var onFour = Pinned(With(V2), 4);
        RepoActions.NewerFor(onFour.Single(i => i.Id == "tailscale-app"), With(V2)).Should().BeNull("this library hasn't got version 4");
    }

    // ---- Library text is plain text ----

    [TestMethod]
    public void Library_text_shows_as_plain_text_without_escapes_or_control_characters()
    {
        var hostile = V1 with
        {
            Title = "Tail\u001b]0;owned\u0007scale\u001b[2J",
            Description = "Signed in\r\u001b[31m counts",
            Packages = [V1.Packages[0] with { Instructions = "sign\u009b2J in", Check = ["echo \u001b[1mhi"] }],
        };

        var shown = string.Join("\n", [LibraryText.Heading(hostile), .. LibraryText.Lines(hostile).Select(l => l.Key + l.Value), .. LibraryText.Changes(V1, hostile)]);

        shown.Should().NotContainAny("\u001b", "\u0007", "\u009b", "\r");
        LibraryText.Heading(hostile).Should().StartWith("Tail").And.Contain("scale recipe, version 1 (tailscale@1)");
    }

    [TestMethod]
    public void The_line_diff_marks_what_was_taken_out_before_what_was_put_in()
    {
        LibraryText.Diff(["a", "b", "c"], ["a", "x", "c", "d"]).Should().Equal(
            (' ', "a"), ('-', "b"), ('+', "x"), (' ', "c"), ('+', "d"));
        LibraryText.Diff([], ["a"]).Should().Equal(('+', "a"));
        LibraryText.Diff(["a"], []).Should().Equal(('-', "a"));
    }

    [TestMethod]
    public void A_check_shows_its_changes_with_a_line_either_side_and_folds_the_rest_keeping_each_lines_indent()
    {
        var mac = V1.Packages.Single(p => p.Os == "macos");
        string[] before = ["if true; then", "  one", "  two", "  three", "  old", "  a", "  b", "  c", "fi", "exit 1"];
        string[] after = ["if false; then", "  one", "  two", "  three", "  new", "  a", "  b", "  c", "fi", "exit 0"];
        var from = V1 with { Packages = [mac with { Check = before }] };
        var to = V1 with { Version = 2, Packages = [mac with { Check = after }] };

        LibraryText.Changes(from, to).Skip(1).TakeWhile(l => !l.StartsWith("  open", StringComparison.Ordinal)).Should().Equal(
            "  check:",
            "    - if true; then",
            "    + if false; then",
            "        one",
            "      … 1 line as before",
            "        three",
            "    -   old",
            "    +   new",
            "        a",
            "      … 2 lines as before",
            "      fi",
            "    - exit 1",
            "    + exit 0");
    }
}
