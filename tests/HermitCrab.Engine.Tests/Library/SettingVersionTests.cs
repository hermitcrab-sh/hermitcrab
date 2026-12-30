using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

[TestClass]
public sealed class SettingVersionTests
{
    private static readonly Tweak First = LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef("desktop-createdesktop", 1));

    // The built-in library, with a second version of one setting whose check has changed.
    private static readonly Tweak Second = First with { Version = 2, Check = First.Check.Replace("grep -qxF", "grep -qx", StringComparison.Ordinal), Title = "All icons: hidden" };
    private static readonly LibraryFile WithSecond = LibraryLoader.BuiltIn with { Settings = [.. LibraryLoader.BuiltIn.Settings, Second] };

    private static SpecItem Setting(int version, string check) => new(First.Id, ItemKind.Setting)
    {
        Os = [TargetOs.MacOS], Check = check, Apply = "a.sh", Tweak = First.Id, TweakVersion = version,
    };

    [TestMethod]
    public void The_catalog_offers_the_newest_version_and_every_version_keeps_its_link()
    {
        TweakCatalog.For(TargetOs.MacOS, WithSecond).Where(t => t.Id == First.Id).Should().ContainSingle().Which.Should().BeSameAs(Second);

        TweakCatalog.ForSetting(Setting(1, First.Check), TargetOs.MacOS, WithSecond).Should().BeSameAs(First);
        TweakCatalog.ForSetting(Setting(2, Second.Check), TargetOs.MacOS, WithSecond).Should().BeSameAs(Second);
        TweakCatalog.ForSetting(Setting(2, First.Check), TargetOs.MacOS, WithSecond).Should().BeNull("version 2's check isn't this one");
        TweakCatalog.ForSetting(Setting(1, Second.Check), TargetOs.MacOS, WithSecond).Should().BeNull("version 1's check isn't this one");
        TweakCatalog.ForSetting(Setting(3, First.Check), TargetOs.MacOS, WithSecond).Should().BeNull("there's no version 3");
    }

    [TestMethod]
    public async Task A_pinned_setting_keeps_its_undo_once_there_is_a_newer_version()
    {
        var item = new CatalogItem(Setting(1, First.Check), null) { InSpec = true };
        var transport = new FakeTransport();

        var before = await SettingUndo.PlanAsync(transport, transport.Target, item, LibraryLoader.BuiltIn);
        var after = await SettingUndo.PlanAsync(transport, transport.Target, item, WithSecond);

        before.Should().NotBeNull();
        after.Should().BeEquivalentTo(before);
        (await SettingUndo.PlanAsync(transport, transport.Target, item with { Item = item.Item with { TweakVersion = 2 } }, WithSecond))
            .Should().BeNull("it isn't version 2's setting");
    }

    [TestMethod]
    public async Task Only_a_newer_version_is_offered_for_a_pinned_setting()
    {
        var pinned = await ProfileSettingFixture.ResolveAsync(First);
        var item = new CatalogItem(pinned.Items.Single(), null) { InSpec = true };
        RepoActions.NewerFor(item, LibraryLoader.BuiltIn).Should().BeNull();
        RepoActions.NewerFor(item, WithSecond).Should().Be(Second.Ref);
        RepoActions.NewerFor(item with { InSpec = false }, WithSecond).Should().BeNull();
        RepoActions.NewerFor(item with { Item = Setting(2, Second.Check) }, WithSecond).Should().BeNull();
    }

    [TestMethod]
    public async Task A_profile_setting_keeps_its_reviewed_library_version()
    {
        var result = await ProfileSettingFixture.ResolveAsync(First);
        var added = result.Items.Single();
        (added.Tweak, added.TweakVersion).Should().Be((First.Id, 1));
        TweakCatalog.ForSetting(added, TargetOs.MacOS).Should().BeSameAs(First);
    }
}
