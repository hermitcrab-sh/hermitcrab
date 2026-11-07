using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class HelpDialog : UserControl
{
    public HelpDialog() => AvaloniaXamlLoader.Load(this);
}
