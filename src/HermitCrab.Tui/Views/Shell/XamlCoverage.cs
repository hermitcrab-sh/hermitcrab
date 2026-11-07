using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>
/// Which screens the XAML views draw yet. Everything else falls back to the cell renderer in the same window, so
/// <c>HERMITCRAB_TUI=xaml</c> stays usable while the screens move over. Each hunt that builds a screen in XAML
/// widens this, and the cut-over deletes it.
/// </summary>
internal static class XamlCoverage
{
    /// <summary>The screen under the overlays, and the overlay over it, are both built.</summary>
    public static bool Covers(ShellViewModel shell) => CoversScreen(shell) && CoversOverlay(shell.Overlay);

    /// <summary>The screen under any overlay: every view (Status, the Log and Settings) in every layout, and the
    /// board.</summary>
    public static bool CoversScreen(ShellViewModel shell) =>
        shell.View is ShellView.Status or ShellView.Log or ShellView.Settings;

    /// <summary>Every overlay is built (Views/Overlays), the compact layout's full-screen detail included.</summary>
    public static bool CoversOverlay(Overlay overlay) =>
        overlay is Overlay.None or Overlay.CommandLine or Overlay.Filter or Overlay.Palette or Overlay.Confirm or Overlay.Help or Overlay.Detail;
}
