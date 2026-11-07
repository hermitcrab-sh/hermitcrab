using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class CompletionPopup : UserControl
{
    public CompletionPopup() => AvaloniaXamlLoader.Load(this);
}
