using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class NarrowStatusView : UserControl
{
    private ShellViewModel? _shell;

    public NarrowStatusView() => AvaloniaXamlLoader.Load(this);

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
            SizeSplit();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.Rows) or nameof(ShellViewModel.Columns))
        {
            SizeSplit();
        }
    }

    /// <summary>The detail split: <see cref="ScreenRenderer.NarrowDetailHeight"/> rows, or half the body on a short
    /// terminal; none when compact (the renderer's rule). The body is everything but the tab bar, command row and
    /// status bar.</summary>
    private void SizeSplit()
    {
        var shell = _shell!;
        var split = shell.Layout == LayoutMode.Narrow ? Math.Min(ScreenRenderer.NarrowDetailHeight, (shell.Rows - 3) / 2) : 0;
        this.FindControl<Grid>("Rows")!.RowDefinitions[2].Height = new GridLength(split);
    }
}
