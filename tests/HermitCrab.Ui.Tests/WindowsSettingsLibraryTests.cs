using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class WindowsSettingsLibraryTests
{
    [TestMethod]
    public void A_refreshed_preset_keeps_its_own_revision_and_the_required_review_warnings()
    {
        var builtIn = WindowsRecommendations.For(LibraryLoader.BuiltIn);
        var original = WindowsPreset.From(builtIn);
        var updated = builtIn with
        {
            Revision = "aaaaaaaa0123456789abcdef0123456789abcdef",
            Notes = ["New guidance."],
            Recommended = ["windows-task-view-on", "windows-copilot-user-off"],
        };

        var preset = WindowsPreset.From(updated);

        original.Revision.Should().Be(builtIn.Revision);
        preset.Revision.Should().Be(updated.Revision);
        preset.Ids.Should().Equal(updated.Recommended);
        preset.Notes.Should().Contain("New guidance.")
            .And.Contain(note => note.Contains("Snapshot policies are skipped"))
            .And.Contain(note => note.Contains("administrator approval"));
    }
}
