using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

/// <summary>The Add screen's recipe row (<see cref="AddItemViewModel.ShowsRecipe"/>): offered, on, for a package the
/// library has a recipe for, with what it runs behind <c>i</c>; written with the package only while it's on; on the pair
/// too when it's for that one; and on an edit, off until turned on, never taking the item's own setup lines.</summary>
[TestClass]
public sealed class AddItemRecipeTests
{
    private sealed class Source(string name, Dictionary<string, PackageHit[]> hits) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(name, SearchOutcome.Answered, hits.GetValueOrDefault(query.ToLowerInvariant()) ?? []));
    }

    private sealed class Pairs(Dictionary<string, PackagePair> table) : IPackagePairs
    {
        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<PackagePair?> SuggestAsync(PackageRef package, CancellationToken ct = default) => Task.FromResult(table.GetValueOrDefault(package.Id));
    }

    private static readonly Dictionary<string, PackageHit[]> Brew = new()
    {
        ["tailscale"] = [new(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"), "Tailscale"), new(new PackageRef(PackageSourceKind.BrewFormula, "tailscale"), "tailscale")],
        ["jq"] = [new(new PackageRef(PackageSourceKind.BrewFormula, "jq"), "jq")],
    };

    private static readonly Dictionary<string, PackagePair> Table = new()
    {
        ["tailscale-app"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale"), "Tailscale") { Why = "The same name, and both come from tailscale.com." },
    };

    private sealed class Rig
    {
        public Rig()
        {
            Transport = new FakeTransport();
            Transport.Target = Transport.Target with { Os = TargetOs.MacOS, HomeDirectory = "/Users/t" };
            Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n")
                .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));
            var workspace = new Workspace(new CheckContext(Transport, Transport.Target, "/repo", new FleetState("t")), [], []);
            Form = new AddItemViewModel(new RepoActions(workspace), Finished.Add, () => new PackageSearch([new Source("Homebrew", Brew)], workspace.Items), _ => new Pairs(Table))
            {
                SearchDelay = TimeSpan.Zero,
            };
            Form.Kind = Form.Kinds.Single(k => k.Kind == ItemKind.Package);
        }

        public FakeTransport Transport { get; }

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public string? File(string name) => Transport.Files.GetValueOrDefault("/repo/" + name);

        public IReadOnlyList<SpecItem> Items => SpecLoader.Parse(File("hermitcrab.yaml")!).Spec!.Items;

        public async Task PickAsync(string query, string id)
        {
            Form.SearchPackages();
            await Form.SearchAsync(query);
            Form.SelectedResult = Form.PackageResults.Single(h => h.Id == id);
            await Form.UseResultAsync();
            await Form.Pairing;
        }
    }

    [TestMethod]
    public async Task A_package_with_a_recipe_offers_it_on_with_its_title_and_description_and_writes_it()
    {
        var rig = new Rig();
        await rig.PickAsync("tailscale", "tailscale-app");
        var form = rig.Form;

        form.ShowsRecipe.Should().BeTrue();
        form.RecipeOn.Should().BeTrue("it's on by default");
        form.RecipeHeading.Should().Be("Use the Tailscale recipe (tailscale@1) to check its setup");
        form.RecipeDescription.Should().Be("Signed in to a tailnet counts as set up, even while Tailscale is turned off.");
        form.RecipeReason.Should().Be("i shows what it runs, on macOS and Windows");
        form.PackageWrites.Should().Be("Writes cask \"tailscale-app\" to Brewfile, and its recipe to hermitcrab.yaml.");

        form.Focus = AddItemField.Package;
        form.Move(1);
        form.Move(1);
        form.Focus.Should().Be(AddItemField.Recipe, "after the package and its pair");
        form.IsTyping.Should().BeFalse();
        form.Hint.Should().Be("space or ←→ don't use it · i what it runs · tab move · ↵ add · esc cancel");

        await form.AddAsync();

        form.Problem.Should().BeNull();
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"tailscale-app\"\n");
        rig.Items.Single().Recipe.Should().Be(new LibraryRef("tailscale", 1));
    }

    [TestMethod]
    public async Task Turned_off_the_package_is_added_as_without_a_recipe_and_nothing_goes_in_the_spec()
    {
        var rig = new Rig();
        await rig.PickAsync("tailscale", "tailscale-app");
        rig.Form.Focus = AddItemField.Recipe;
        rig.Form.MoveChoice(1);

        rig.Form.RecipeOn.Should().BeFalse();
        rig.Form.Hint.Should().StartWith("space or ←→ use it");
        rig.Form.PackageWrites.Should().Be("Writes cask \"tailscale-app\" to Brewfile.");
        await rig.Form.AddAsync();

        rig.Finished.Single().Should().Be("Added cask \"tailscale-app\" to Brewfile. It shows as missing until f installs it.");
        rig.File("hermitcrab.yaml").Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_package_without_a_recipe_has_no_row_and_looks_as_before()
    {
        var rig = new Rig();
        await rig.PickAsync("jq", "jq");

        rig.Form.ShowsRecipe.Should().BeFalse();
        rig.Form.RecipeHeading.Should().BeNull();
        rig.Form.PackageWrites.Should().Be("Writes brew \"jq\" to Brewfile.");
        rig.Form.Focus = AddItemField.Package;
        rig.Form.Move(1);
        rig.Form.Focus.Should().NotBe(AddItemField.Recipe);
    }

    [TestMethod]
    public async Task Picking_another_package_without_a_recipe_takes_the_row_away()
    {
        var rig = new Rig();
        await rig.PickAsync("tailscale", "tailscale-app");
        rig.Form.Focus = AddItemField.Recipe;

        await rig.PickAsync("tailscale", "tailscale");

        (rig.Form.ShowsRecipe, rig.Form.RecipeOn).Should().Be((false, false), "a formula installs on Linux too, where the recipe has nothing");
        rig.Form.Focus.Should().NotBe(AddItemField.Recipe);
    }

    [TestMethod]
    public async Task I_shows_what_the_recipe_runs_for_each_os_in_place_of_the_form()
    {
        var rig = new Rig();
        await rig.PickAsync("tailscale", "tailscale-app");

        rig.Form.ShowRecipe();

        (rig.Form.IsShowingRecipe, rig.Form.ShowsForm).Should().Be((true, false));
        rig.Form.Title.Should().Be("Tailscale recipe, version 1 (tailscale@1)");
        rig.Form.RecipeLines.Select(l => l.Key).Should().Contain(["macOS", "Windows", "check", "open", "to finish"]);
        rig.Form.RecipeLines.Should().Contain(new LibraryLine("open", "open -a Tailscale"));
        rig.Form.CloseRecipe();
        rig.Form.ShowsForm.Should().BeTrue();
    }

    [TestMethod]
    public async Task With_the_pair_on_both_packages_get_the_recipe_it_has_each_of()
    {
        var rig = new Rig();
        await rig.PickAsync("tailscale", "tailscale-app");
        rig.Form.Focus = AddItemField.Pair;
        rig.Form.MoveChoice(1);

        rig.Form.RecipeReason.Should().Be("For both packages, on macOS and Windows · i shows what it runs");
        rig.Form.PackageWrites.Should().StartWith("Writes cask \"tailscale-app\" to Brewfile and Tailscale.Tailscale (from winget) to configuration.dsc.yaml, each with the recipe in hermitcrab.yaml.");
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Items.Select(i => (i.Id, i.Recipe)).Should().Equal(("tailscale-app", new LibraryRef("tailscale", 1)), ("Tailscale.Tailscale", new LibraryRef("tailscale", 1)));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Profile_pair_preview_matches_saved_pins_and_edit_preserves_a_missing_version(bool coversPair)
    {
        const string path = "/repo/hermitcrab.yaml";
        var fake = new FakeTransport().WithFile(path, "groups: {base: {apps: []}}\nprofiles: {work: {includes: [base]}}\n");
        async Task<Workspace> Load() => (await Workspace.LoadForEditingAsync(fake, "/repo", fake.Files[path], "work")).Workspace!;
        var recipe = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;
        if (!coversPair)
        {
            recipe = recipe with { Packages = [.. recipe.Packages.Where(p => p.Os == "macos")] };
        }
        var actions = new RepoActions(await Load()) { EditGroup = "base", Library = LibraryLoader.BuiltIn with { Recipes = [recipe] } };
        var form = new AddItemViewModel(actions, _ => { }, () => new PackageSearch([], []), _ => new Pairs(Table));
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Package);
        form.SearchPackages();
        form.SelectedResult = Brew["tailscale"][0];
        await form.UseResultAsync();
        await form.Pairing;
        form.Focus = AddItemField.Pair;
        form.MoveChoice(1);
        form.PackageWrites.Should().EndWith(coversPair ? "Both use tailscale@1." : "tailscale-app uses tailscale@1.");
        await form.AddAsync();
        form.Problem.Should().BeNull();
        var loaded = await Load();
        loaded.Items.Select(i => i.Item.Recipe).Should().Equal(recipe.Ref, coversPair ? recipe.Ref : null);

        fake.WithFile(path, fake.Files[path].Replace("tailscale@1", "tailscale@999", StringComparison.Ordinal));
        loaded = await Load();
        actions = new RepoActions(loaded) { EditGroup = "base" };
        var editor = await actions.BeginEditAsync(loaded.Items.First());
        var edit = AddItemViewModel.ForEdit(actions, editor, _ => { });
        edit.ShowsRecipe.Should().BeFalse();
        edit.Note = "Keep the pin";
        await edit.Planning;
        await edit.AddAsync();
        edit.Problem.Should().BeNull();
        fake.Files[path].Should().Contain("Keep the pin").And.Contain("tailscale@999").And.NotContain("tailscale@1");
        fake.Calls.Should().BeEmpty();
    }

    // ---- Editing a package already in the repo ----

    [TestMethod]
    public async Task Editing_a_package_offers_its_recipe_off_and_turning_it_on_saves_it()
    {
        var edit = await AddItemEditTests.Open("tailscale-app", "items: []\n", [("Brewfile", "cask \"tailscale-app\"\n")]);
        var form = edit.Form;

        (form.ShowsRecipe, form.RecipeOn).Should().Be((true, false), "an edit doesn't add anything the person didn't ask for");
        form.Focus = AddItemField.Recipe;
        form.Hint.Should().Be("space or ←→ use it · i what it runs · tab move · ↵ save · esc cancel");
        form.MoveChoice(1);
        await form.Planning;
        await form.AddAsync();

        form.Problem.Should().BeNull();
        edit.File("hermitcrab.yaml").Should().Be("items:\n  - id: \"tailscale-app\"\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n");
    }

    [TestMethod]
    public async Task Editing_a_package_with_its_own_setup_check_says_it_still_wins_and_keeps_it()
    {
        var spec = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    setup-check: \"mine\"\n";
        var edit = await AddItemEditTests.Open("tailscale-app", spec, [("Brewfile", "cask \"tailscale-app\"\n")]);
        var form = edit.Form;

        form.RecipeReason.Should().Be("Its own setup-check or setup-launch still wins over the recipe's · i shows what it runs");
        form.Focus = AddItemField.Recipe;
        form.MoveChoice(1);
        await form.Planning;
        await form.AddAsync();

        form.Problem.Should().BeNull();
        var item = SpecLoader.Parse(edit.File("hermitcrab.yaml")).Spec!.Items.Single();
        (item.Recipe, item.SetupCheck).Should().Be((new LibraryRef("tailscale", 1), "mine"));
    }

    [TestMethod]
    public async Task Editing_a_package_that_names_its_recipe_shows_it_on_and_turning_it_off_takes_it_out()
    {
        var spec = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n    note: \"VPN\"\n";
        var edit = await AddItemEditTests.Open("tailscale-app", spec, [("Brewfile", "cask \"tailscale-app\"\n")]);
        var form = edit.Form;

        form.RecipeOn.Should().BeTrue();
        form.Focus = AddItemField.Recipe;
        form.MoveChoice(1);
        await form.Planning;
        await form.AddAsync();

        form.Problem.Should().BeNull();
        edit.File("hermitcrab.yaml").Should().Be("items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    note: \"VPN\"\n");
    }
}
