using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class BoardView : UserControl
{
    private ShellViewModel? _shell;

    public BoardView() => AvaloniaXamlLoader.Load(this);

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
            Size();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.Columns) or nameof(ShellViewModel.Rows))
        {
            Size();
        }
    }

    /// <summary>The renderer's split: columns of a quarter of the width less the gaps, the last taking what's left
    /// over; the drawer a third of the body, 6 to 12 rows.</summary>
    private void Size()
    {
        var shell = _shell!;
        var count = ShellViewModel.BoardColumns.Count;
        var width = (shell.Columns - (count - 1)) / count;
        var columns = this.FindControl<Grid>("Columns")!.ColumnDefinitions;
        for (var c = 0; c < count - 1; c++)
        {
            columns[c * 2].Width = new GridLength(Math.Max(0, width));
        }

        this.FindControl<Grid>("Body")!.RowDefinitions[1].Height = new GridLength(BoardMath.Split(shell.Rows).Drawer);
    }
}
