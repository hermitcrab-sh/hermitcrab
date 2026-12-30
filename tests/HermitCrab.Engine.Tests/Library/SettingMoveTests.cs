using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

[TestClass]
public sealed class SettingMoveTests
{
    private static async Task<(string Before, ProfileSettingsResult Updated)> UpdateAsync(Tweak first, Tweak newest)
    {
        var repo = new FakeTransport();
        var pinned = await ProfileSettingFixture.ResolveAsync(first, repo);
        var item = new CatalogItem(pinned.Items.Single(), null) { InSpec = true };
        (item.Item.TweakVersion, item.Item.Note).Should().Be((first.Version, first.Title));
        RepoActions.NewerFor(item, LibraryLoader.BuiltIn).Should().Be(newest.Ref);

        var updated = await ProfileSettingFixture.ResolveAsync(newest, repo);
        return (pinned.Files.Single().Value, updated);
    }

    [TestMethod]
    [DataRow("keyboard-key-repeat-rate-fast", 1, 4)]
    [DataRow("keyboard-key-repeat-rate-fast", 2, 4)]
    [DataRow("keyboard-repeat-delay-short", 2, 4)]
    [DataRow("trackpad-firstclickthreshold-2", 1, 2)]
    [DataRow("trackpad-dragging", 1, 2)]
    [DataRow("trackpad-draglock", 1, 2)]
    [DataRow("trackpad-trackpadthreefingerdrag", 1, 2)]
    public async Task A_choice_pinned_at_an_earlier_version_moves_to_the_version_that_activates_it(string id, int from, int to)
    {
        var (first, newest) = (Version(id, from), Version(id, to));
        var (before, updated) = await UpdateAsync(first, newest);

        var moved = updated.Items.Single();
        (moved.TweakVersion, moved.Check, moved.Note).Should().Be((to, first.Check, newest.Title));
        var script = updated.Files.Single().Value;
        script.Should().Be(before.Replace(first.Set, newest.Set, StringComparison.Ordinal)).And.NotBe(before);
        script.Should().Contain(SettingUndo.ActivateScript).And.Contain(RepoSetup.Lf(SettingUndo.SaveScript(newest.Undo!, TargetOs.MacOS)))
            .And.Contain("$(/usr/bin/stat -f %Su /dev/console)").And.Contain("$(/usr/bin/id -un)");
    }

    /// <summary>Rate's Standard wrote 6, which System Settings shows at the stop next to Fast, where macOS's own 5 is.
    /// Version 4 is that stop, 1 step below Fast, so taking it moves the item's check, script and note to 5 together, and
    /// Undo, which saves the same key first, still puts back what was there.</summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    public async Task Rate_standard_moves_from_6_to_the_sliders_stop_5(int from)
    {
        var (first, newest) = (Version("keyboard-key-repeat-rate-standard", from), Version("keyboard-key-repeat-rate-standard", 4));
        first.Check.Should().EndWith("grep -qxF \"6\"");
        newest.Check.Should().EndWith("grep -qxF \"5\"");
        var (before, updated) = await UpdateAsync(first, newest);

        var moved = updated.Items.Single();
        (moved.TweakVersion, moved.Check, moved.Note).Should().Be((4, newest.Check, "Key repeat rate · 1 step below Fast (83 ms)"));
        TweakCatalog.ForSetting(moved, TargetOs.MacOS).Should().BeSameAs(newest);
        updated.Files.Single().Value.Should().Be(before.Replace(first.Set, newest.Set, StringComparison.Ordinal))
            .And.Contain("\"KeyRepeat\" -int \"5\"").And.NotContain("-int \"6\"");
    }

    private static Tweak Version(string id, int version) => LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef(id, version));
}
