using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class BoardDrawer : UserControl
{
    private ShellViewModel? _shell;

    public BoardDrawer() => AvaloniaXamlLoader.Load(this);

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
            SizeHalves();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Columns))
        {
            SizeHalves();
        }
    }

    /// <summary>The renderer's halves: the left from the frame's second column, two cells short of half the inside;
    /// the right from a cell past the half, wrapping three short of it.</summary>
    private void SizeHalves()
    {
        var half = (_shell!.Columns - 2) / 2;
        var columns = this.FindControl<Grid>("Halves")!.ColumnDefinitions;
        columns[1].Width = new GridLength(Math.Max(0, half - 2));
        columns[3].Width = new GridLength(Math.Max(0, half - 3));
        columns[4].Width = new GridLength(1, GridUnitType.Star);
    }
}
