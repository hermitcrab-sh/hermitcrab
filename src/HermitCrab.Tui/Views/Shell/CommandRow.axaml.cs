using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Shell;

public sealed partial class CommandRow : UserControl
{
    public CommandRow() => AvaloniaXamlLoader.Load(this);
}
