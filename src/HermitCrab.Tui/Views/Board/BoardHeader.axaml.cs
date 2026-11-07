using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class BoardHeader : UserControl
{
    public BoardHeader() => AvaloniaXamlLoader.Load(this);
}
