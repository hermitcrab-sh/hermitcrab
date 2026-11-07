using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Controls;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class NarrowDetail : UserControl
{
    private readonly PaneScroll _scroll;
    private ShellViewModel? _shell;

    public NarrowDetail()
    {
        AvaloniaXamlLoader.Load(this);
        // No frame, so no "3–10/24" caption: the renderer's split shows none either.
        _scroll = new PaneScroll(null, this.FindControl<ScrollViewer>("Scroller")!,
            nameof(ShellViewModel.DetailScroll), () => _shell?.DetailScroll ?? 0, v => _shell!.DetailScroll = v);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _shell = DataContext as ShellViewModel;
        _scroll.Follow(_shell);
    }
}
