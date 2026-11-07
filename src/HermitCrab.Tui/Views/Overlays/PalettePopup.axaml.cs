using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class PalettePopup : UserControl
{
    public PalettePopup() => AvaloniaXamlLoader.Load(this);
}
