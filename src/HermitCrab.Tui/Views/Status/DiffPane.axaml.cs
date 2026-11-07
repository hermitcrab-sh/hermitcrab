using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Controls;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class DiffPane : UserControl
{
    private readonly PaneScroll _scroll;
    private ShellViewModel? _shell;

    public DiffPane()
    {
        AvaloniaXamlLoader.Load(this);
        _scroll = new PaneScroll(this.FindControl<Controls.Pane>("Frame")!, this.FindControl<ScrollViewer>("Scroller")!,
            nameof(ShellViewModel.DiffScroll), () => _shell?.DiffScroll ?? 0, v => _shell!.DiffScroll = v);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _shell = DataContext as ShellViewModel;
        _scroll.Follow(_shell);
    }
}
