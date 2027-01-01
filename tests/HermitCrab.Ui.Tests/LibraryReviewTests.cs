using HermitCrab.Engine;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>A newer version of a recipe an item pins, on the Status screen: a line in its details, <c>v</c> in its Enter
/// menu, and a question showing every change, which only a yes accepts. The item's state and the counts stay as they
/// were. The newer version comes from a library built here.</summary>
[TestClass]
public sealed class LibraryReviewTests
{
    private const string Spec = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n";

    private static readonly Recipe V1 = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;
    private static readonly Recipe V2 = V1 with { Version = 2, Packages = [.. V1.Packages.Select(p => p with { Check = [.. p.Check, "exit 0"] })] };
    private static readonly LibraryFile Library = LibraryLoader.BuiltIn with { Recipes = [.. LibraryLoader.BuiltIn.Recipes, V2] };

    private sealed record Rig(ShellViewModel Shell, StatusRig.Rig Status, List<LibraryRef> Accepted);

    private static async Task<Rig> Build(LibraryFile library)
    {
        var items = ItemCatalog.Build(SpecLoader.Parse(Spec).Spec!, [BrewfileParser.Parse("cask \"tailscale-app\"\n", "Brewfile")], null, TargetOs.MacOS).Items;
        var status = StatusRig.Build(items: items);
        status.Transport.WithFile("/repo/hermitcrab.yaml", Spec).WithFile("/repo/Brewfile", "cask \"tailscale-app\"\n");
        await status.Status.CheckAsync();
        var actions = new RepoActions(status.Workspace) { Library = library };
        status.Status.Detail.NewerFor = actions.Newer;
        var accepted = new List<LibraryRef>();
        var shell = new ShellViewModel(status.Status, () => { })
        {
            ReviewNewer = item => actions.ReviewNewerAsync(item),
            AcceptNewer = (_, to) =>
            {
                accepted.Add(to);
                return Task.CompletedTask;
            },
        };
        status.Status.Select(status.Status.Find("tailscale-app")!);
        return new Rig(shell, status, accepted);
    }

    [TestMethod]
    public async Task The_details_name_the_recipe_and_the_newer_version_without_changing_its_state()
    {
        var plain = await Build(LibraryLoader.BuiltIn);
        var newer = await Build(Library);

        plain.Status.Status.Detail.Facts.Should().Contain(("recipe", "tailscale@1"));
        newer.Status.Status.Detail.Facts.Should().Contain(("recipe", "tailscale@1 · version 2 is in the library · ↵ v reviews it"));
        newer.Status.Status.Find("tailscale-app")!.Group.Should().Be(plain.Status.Status.Find("tailscale-app")!.Group, "a newer version never changes how the item looks");
        newer.Status.Status.Detail.Facts.Single(f => f.Key == "state").Should().Be(plain.Status.Status.Detail.Facts.Single(f => f.Key == "state"));
    }

    [TestMethod]
    public async Task V_in_the_menu_shows_the_review_with_its_changes_open_and_no_accepts_nothing()
    {
        var rig = await Build(Library);

        await rig.Shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        rig.Shell.Menu!.Actions.Should().Contain(a => a.Key == "v" && a.Label == "Review tailscale@2…");
        await rig.Shell.HandleKeyAsync(KeyPress.Of('v'));

        var question = rig.Shell.Question!;
        (question.Title, question.Yes, question.ShowsDetails).Should().Be(("Move to tailscale@2?", "move", true));
        question.Footer.Should().Be("Only hermitcrab.yaml changes, uncommitted until you save it.");
        question.Details.Should().Contain("Moves tailscale-app from version 1 to version 2.").And.Contain("    + exit 0");
        await rig.Shell.HandleKeyAsync(KeyPress.Of('n'));

        rig.Accepted.Should().BeEmpty();
        rig.Status.Transport.Files["/repo/hermitcrab.yaml"].Should().Be(Spec);
    }

    [TestMethod]
    public async Task Yes_accepts_the_version_reviewed()
    {
        var rig = await Build(Library);
        await rig.Shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await rig.Shell.HandleKeyAsync(KeyPress.Of('v'));

        await rig.Shell.HandleKeyAsync(KeyPress.Of('y'));

        rig.Accepted.Should().Equal(V2.Ref);
    }

    [TestMethod]
    public async Task Profile_recipe_edit_preserves_pins_and_shared_group_review_rejects_stale_approval()
    {
        const string path = "/repo/hermitcrab.yaml";
        const string yaml = """
            groups:
              shared:
                apps:
                  - id: cask:tailscale-app
                    recipe: tailscale@1
                    setup-check: mine
                    setup-launch: launch
            profiles:
              work: {includes: [shared]}
              home: {includes: [shared]}
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var workspace = (await Workspace.LoadForEditingAsync(fake, "/repo", yaml, "work")).Workspace!;
        var actions = new RepoActions(workspace) { Library = Library };
        var item = workspace.Items.Single();
        var review = await actions.ReviewNewerAsync(item);
        review!.What.Should().Contain("group shared");
        review.Details.Should().Contain("    + exit 0").And.Contain(line => line.Contains("own setup-check", StringComparison.Ordinal));
        fake.Files[path].Should().Be(yaml);
        (await actions.AcceptNewerAsync(item, V1.Ref)).Ok.Should().BeFalse();

        var editor = await actions.BeginEditAsync(item);
        var form = AddItemViewModel.ForEdit(actions, editor, _ => { });
        form.RecipeHeading.Should().Contain("tailscale@1");
        form.Note = "VPN";
        await form.Planning;
        await form.AddAsync();
        form.Problem.Should().BeNull();
        var changed = fake.Files[path];
        changed.Should().Contain("VPN").And.Contain("recipe: tailscale@1").And.Contain("setup-check: mine").And.Contain("setup-launch: launch");
        (await actions.AcceptNewerAsync(item, review.To)).Ok.Should().BeFalse();
        fake.Files[path].Should().Be(changed);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Profile_recipe_in_two_groups_refuses_direct_acceptance_even_with_an_edit_group()
    {
        const string path = "/repo/hermitcrab.yaml";
        const string yaml = """
            groups:
              base: {apps: [{id: cask:tailscale-app, recipe: tailscale@1}]}
              extra: {apps: [{id: cask:tailscale-app, recipe: tailscale@1}]}
            profiles: {work: {includes: [base, extra]}}
            """;
        var fake = new FakeTransport().WithFile(path, yaml);
        var workspace = (await Workspace.LoadForEditingAsync(fake, "/repo", yaml, "work")).Workspace!;
        var actions = new RepoActions(workspace) { Library = Library, EditGroup = "base" };
        var item = workspace.Items.Single();
        actions.Newer(item).Should().Be(V2.Ref);
        var review = await actions.ReviewNewerAsync(item);
        review!.Refusal.Should().Contain("base and extra").And.Contain("hermitcrab.yaml");
        (await actions.AcceptNewerAsync(item, V2.Ref)).Problem.Should().Be(review.Refusal);
        fake.Files[path].Should().Be(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Without_a_newer_version_the_menu_has_no_review()
    {
        var rig = await Build(LibraryLoader.BuiltIn);

        await rig.Shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));

        rig.Shell.Menu!.Actions.Should().NotContain(a => a.Key == "v");
    }
}
