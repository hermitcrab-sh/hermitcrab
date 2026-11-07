using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class ItemsPane : UserControl
{
    public ItemsPane() => AvaloniaXamlLoader.Load(this);
}
