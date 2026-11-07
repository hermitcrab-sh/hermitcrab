using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class PalettePopup : OverlayPopup
{
    public PalettePopup()
    {
        InitializeComponent();
        // The click has already selected the row (the list's own pointer handling); run it, as ↵ would.
        List.Tapped += (_, _) => (DataContext as ShellViewModel)?.RunPaletteRowCommand.Execute(null);
    }

    /// <summary>The query box: it has the typing while the palette is open.</summary>
    public override Control FocusTarget => Query;
}
