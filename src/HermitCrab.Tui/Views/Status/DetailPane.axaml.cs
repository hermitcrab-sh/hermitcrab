using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Controls;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class DetailPane : UserControl
{
    private readonly PaneScroll _scroll;
    private ShellViewModel? _shell;

    public DetailPane()
    {
        AvaloniaXamlLoader.Load(this);
        _scroll = new PaneScroll(this.FindControl<Controls.Pane>("Frame")!, this.FindControl<ScrollViewer>("Scroller")!,
            nameof(ShellViewModel.DetailScroll), () => _shell?.DetailScroll ?? 0, v => _shell!.DetailScroll = v);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _shell = DataContext as ShellViewModel;
        _scroll.Follow(_shell);
    }
}
