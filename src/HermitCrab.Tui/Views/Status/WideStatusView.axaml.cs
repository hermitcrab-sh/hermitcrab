using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class WideStatusView : UserControl
{
    private ShellViewModel? _shell;

    public WideStatusView() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
            SizeRightColumn();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Columns))
        {
            SizeRightColumn();
        }
    }

    /// <summary>The detail column: the design's 48 when there's room, narrowing to 36 so the list keeps its
    /// columns at the 120-column breakpoint (the renderer's rule).</summary>
    private void SizeRightColumn() =>
        this.FindControl<Grid>("Columns")!.ColumnDefinitions[4].Width = new GridLength(ScreenRenderer.RightWidthFor(_shell!.Columns));
}
