using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Setup;

public sealed record WindowsPreset(IReadOnlyList<string> Ids, IReadOnlyList<string> Notes, string Revision)
{
    internal static WindowsPreset From(WindowsSettingsData settings) =>
        new(settings.Recommended, WindowsRecommendations.ReviewNotes(settings), settings.Revision);
}
