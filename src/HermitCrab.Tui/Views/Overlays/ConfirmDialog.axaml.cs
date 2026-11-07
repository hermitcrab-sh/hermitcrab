using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class ConfirmDialog : UserControl
{
    public ConfirmDialog() => AvaloniaXamlLoader.Load(this);
}
