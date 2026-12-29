using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

/// <summary>A newer version of a library setting the repo pins (<c>tweak: id@N</c>): reviewed with its check and its
/// script, and moved only on a yes, when its script can be replaced cleanly and Undo still puts back what was there.</summary>
[TestClass]
public sealed class SettingMoveTests
{
    private const string Spec = "/repo/hermitcrab.yaml";

    private static readonly Tweak First = LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef("desktop-createdesktop", 1));

    // Version 2 checks and sets it another way, and saves the same value first.
    private static readonly Tweak Second = First with
    {
        Version = 2,
        Check = First.Check.Replace("grep -qxF", "grep -qx", StringComparison.Ordinal),
        Set = First.Set.Replace("-bool \"false\"", "-bool false", StringComparison.Ordinal),
    };

    private static LibraryFile With(Tweak tweak) => LibraryLoader.BuiltIn with { Settings = [.. LibraryLoader.BuiltIn.Settings, tweak] };

    private static FakeTransport Transport() => new FakeTransport().WithFile(Spec, "items: []\n");

    private static RepoActions Actions(FakeTransport transport, LibraryFile? library = null) =>
        new(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [], [])) { Library = library };

    // The setting as Add writes it from the library, at version 1.
    private static async Task<CatalogItem> AddedAsync(FakeTransport transport)
    {
        (await Actions(transport).AddItemAsync(ItemKind.Setting, First.Id, null, First.Check, First.Set, tweak: First.Id)).Problem.Should().BeNull();
        return Read(transport);
    }

    private static CatalogItem Read(FakeTransport transport) => new(SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single(), null) { InSpec = true };

    private static string ScriptOf(FakeTransport transport, CatalogItem item) => transport.Files["/repo/" + item.Item.Apply];

    [TestMethod]
    public async Task The_review_shows_the_check_and_the_script_and_writes_nothing()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        var before = new Dictionary<string, string>(transport.Files);

        var review = await Actions(transport, With(Second)).ReviewNewerAsync(item);

        review!.Title.Should().Be("Move desktop-createdesktop to desktop-createdesktop@2?");
        review.Refusal.Should().BeNull();
        review.Details.Should().Contain("Undo still puts back what was there before HermitCrab set it: the new version saves the same value first.")
            .And.Contain("  check:").And.Contain("  set:");
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task Accepting_moves_the_check_the_pin_and_the_script_together()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        var script = ScriptOf(transport, item);
        var library = With(Second);

        var result = await Actions(transport, library).AcceptNewerAsync(item, Second.Ref);

        result.Problem.Should().BeNull();
        var moved = Read(transport);
        (moved.Item.Tweak, moved.Item.TweakVersion, moved.Item.Check).Should().Be((First.Id, 2, Second.Check));
        TweakCatalog.ForSetting(moved.Item, TargetOs.MacOS, library).Should().BeSameAs(Second, "its check is version 2's");
        ScriptOf(transport, moved).Should().Be(script.Replace(First.Set, Second.Set, StringComparison.Ordinal));
        script.Should().Contain(First.Set, "the test's replace has to have had something to replace");
    }

    [TestMethod]
    public async Task A_version_that_saves_a_different_value_first_is_refused_since_undo_couldnt_put_it_back()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        var before = new Dictionary<string, string>(transport.Files);
        var elsewhere = Second with { Undo = First.Undo! with { Key = "ShowDesktop" } };

        var review = await Actions(transport, With(elsewhere)).ReviewNewerAsync(item);
        var result = await Actions(transport, With(elsewhere)).AcceptNewerAsync(item, elsewhere.Ref);

        review!.Refusal.Should().Be("Version 2 saves a different value before it sets one, so Undo couldn't put back what was there before. To use it, remove desktop-createdesktop and add it again from the library.");
        result.Problem.Should().Be(review.Refusal);
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task A_script_changed_by_hand_is_kept_and_nothing_is_written()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        transport.WithFile("/repo/" + item.Item.Apply, ScriptOf(transport, item) + "echo mine\n");
        var before = new Dictionary<string, string>(transport.Files);

        var result = await Actions(transport, With(Second)).AcceptNewerAsync(item, Second.Ref);

        result.Problem.Should().Be($"{item.Item.Apply} isn't the script HermitCrab wrote for desktop-createdesktop@1 (it's missing or was changed), so it's kept and nothing was written.");
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task Accepting_refuses_a_version_that_isnt_higher()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);

        var result = await Actions(transport, With(Second)).AcceptNewerAsync(item, First.Ref);

        result.Problem.Should().Be("desktop-createdesktop@1 isn't a newer version of desktop-createdesktop, so nothing was written.");
        Read(transport).Item.TweakVersion.Should().Be(1);
    }

    [TestMethod]
    public void A_setting_on_the_newest_version_is_offered_no_lower_one()
    {
        var item = new CatalogItem(SpecLoader.Parse($"items:\n  - id: desktop\n    kind: setting\n    os: macos\n    check: '{Second.Check}'\n    apply: a.sh\n    tweak: {Second.Ref}\n").Spec!.Items.Single(), null) { InSpec = true };

        TweakCatalog.ForSetting(item.Item, TargetOs.MacOS, With(Second)).Should().BeSameAs(Second, "the test has to pin version 2");
        RepoActions.NewerFor(item, With(Second)).Should().BeNull("version 1 is lower, and a pin never moves down");
    }

    [TestMethod]
    public async Task No_newer_version_is_offered_with_only_the_one_it_pins()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);

        RepoActions.NewerFor(item, LibraryLoader.BuiltIn).Should().BeNull();
        RepoActions.NewerFor(item, With(Second)).Should().Be(Second.Ref);
    }

    /// <summary>A repo that added a key repeat choice before version 2, as a HermitCrab then wrote it: version 2 is offered
    /// and taking it replaces the script with one that activates the value. The script's content changes, so chezmoi's
    /// next apply runs it again, which activates it on a Mac whose saved value already matches.</summary>
    [TestMethod]
    public async Task A_key_repeat_choice_pinned_at_version_1_moves_to_the_version_that_activates_it()
    {
        var first = LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef("keyboard-key-repeat-rate-fast", 1));
        var second = LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef("keyboard-key-repeat-rate-fast", 2));
        const string apply = ".chezmoiscripts/run_onchange_keyboard-key-repeat-rate-fast.sh.tmpl";
        var transport = Transport();
        transport.WithFile(Spec, RepoActions.WithItem("items: []\n", ItemKind.Setting, first.Id, null, first.Check, TargetOs.MacOS, apply, first.Ref.ToString()));
        var before = RepoActions.SetScript(SettingUndo.SaveScript(first.Undo!, TargetOs.MacOS) + "\n" + first.Set, TargetOs.MacOS);
        transport.WithFile("/repo/" + apply, before);
        var item = Read(transport);
        item.Item.TweakVersion.Should().Be(1);

        RepoActions.NewerFor(item, LibraryLoader.BuiltIn).Should().Be(second.Ref);
        var review = await Actions(transport, LibraryLoader.BuiltIn).ReviewNewerAsync(item);
        review!.Refusal.Should().BeNull();
        var result = await Actions(transport, LibraryLoader.BuiltIn).AcceptNewerAsync(item, second.Ref);

        result.Problem.Should().BeNull();
        var moved = Read(transport);
        (moved.Item.TweakVersion, moved.Item.Check).Should().Be((2, first.Check));
        var script = ScriptOf(transport, moved);
        script.Should().Be(before.Replace(first.Set, second.Set, StringComparison.Ordinal)).And.NotBe(before);
        script.Should().Contain(SettingUndo.ActivateScript).And.Contain(SettingUndo.SaveScript(second.Undo!, TargetOs.MacOS));
    }
}
