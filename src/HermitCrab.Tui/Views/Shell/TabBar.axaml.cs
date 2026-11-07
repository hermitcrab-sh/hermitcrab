using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Shell;

public sealed partial class TabBar : UserControl
{
    public TabBar() => AvaloniaXamlLoader.Load(this);
}
