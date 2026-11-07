using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class ListRowView : UserControl
{
    public ListRowView() => AvaloniaXamlLoader.Load(this);
}
