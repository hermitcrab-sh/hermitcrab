using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class StatusLayouts : UserControl
{
    private readonly Panel _host;
    private ShellViewModel? _shell;
    private WideStatusView? _wide;
    private NarrowStatusView? _narrow;
    private BoardView? _board;

    public StatusLayouts()
    {
        AvaloniaXamlLoader.Load(this);
        _host = this.FindControl<Panel>("Host")!;
        DataContextChanged += (_, _) => Attach(DataContext as ShellViewModel);
        DetachedFromVisualTree += (_, _) => Attach(null);
    }

    private void Attach(ShellViewModel? shell)
    {
        if (ReferenceEquals(_shell, shell))
        {
            return;
        }

        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }

        _shell = shell;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
        }

        Sync();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.View) or nameof(ShellViewModel.Board) or nameof(ShellViewModel.Layout))
        {
            Sync();
        }
    }

    private void Sync()
    {
        var screen = _shell is null || _shell.View != ShellView.Status
            ? StatusScreen.Other
            : _shell.Board && _shell.Layout != LayoutMode.Compact ? StatusScreen.Board
            : _shell.Layout == LayoutMode.Wide ? StatusScreen.Wide
            : StatusScreen.Narrow;

        if (screen == StatusScreen.Wide && _wide is null)
        {
            _wide = new WideStatusView();
            _host.Children.Add(_wide);
        }
        else if (screen == StatusScreen.Narrow && _narrow is null)
        {
            _narrow = new NarrowStatusView();
            _host.Children.Add(_narrow);
        }
        else if (screen == StatusScreen.Board && _board is null)
        {
            _board = new BoardView();
            _host.Children.Add(_board);
        }

        if (_wide is not null)
        {
            _wide.IsVisible = screen == StatusScreen.Wide;
        }

        if (_narrow is not null)
        {
            _narrow.IsVisible = screen == StatusScreen.Narrow;
        }

        if (_board is not null)
        {
            _board.IsVisible = screen == StatusScreen.Board;
        }
    }
}
