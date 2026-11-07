using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>
/// Which screens the XAML views draw yet. Everything else falls back to the cell renderer in the same window, so
/// <c>HERMITCRAB_TUI=xaml</c> stays usable while the screens move over. Each hunt that builds a screen in XAML
/// widens this, and the cut-over deletes it.
/// </summary>
internal static class XamlCoverage
{
    public static bool Covers(ShellViewModel shell) =>
        shell is { View: ShellView.Status, Layout: LayoutMode.Wide, Board: false, Overlay: Overlay.None };
}
