using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class StatesPane : UserControl
{
    public StatesPane() => AvaloniaXamlLoader.Load(this);
}
