using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Status;

/// <summary>
/// Keeps the selected row on screen as the renderer does: the list scrolls only when the selection leaves it, and
/// scrolling up to a group's first item brings its header too. The first row shown is kept between changes, like
/// the renderer's, so results streaming in don't make the list jump.
/// </summary>
public sealed partial class ItemsPane : UserControl
{
    private readonly ScrollViewer _scroller;
    private StatusViewModel? _status;
    private int _top;

    public ItemsPane()
    {
        AvaloniaXamlLoader.Load(this);
        _scroller = this.FindControl<ScrollViewer>("Scroller")!;
        _scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty || e.Property == ScrollViewer.ExtentProperty)
            {
                Scroll();
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_status is not null)
        {
            _status.PropertyChanged -= OnStatusChanged;
        }

        _status = (DataContext as ShellViewModel)?.Status;
        if (_status is not null)
        {
            _status.PropertyChanged += OnStatusChanged;
        }

        _top = 0;
        Scroll();
    }

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusViewModel.Rows) or nameof(StatusViewModel.Selected))
        {
            Scroll();
        }
    }

    private void Scroll()
    {
        var height = (int)_scroller.Viewport.Height;
        if (_status is null || height <= 0)
        {
            return;
        }

        // The lines on screen: a blank before every group header but the first (ItemsPane.axaml's margin).
        var lines = new List<IStatusRow?>();
        foreach (var row in _status.Rows)
        {
            if (row is GroupViewModel && lines.Count > 0)
            {
                lines.Add(null);
            }

            lines.Add(row);
        }

        var selected = _status.Selected is { } s ? lines.FindIndex(l => ReferenceEquals(l, s)) : -1;
        if (selected >= 0)
        {
            if (selected < _top)
            {
                _top = selected > 0 && lines[selected - 1] is GroupViewModel ? selected - 1 : selected;
            }
            else if (selected >= _top + height)
            {
                _top = selected - height + 1;
            }
        }

        _top = Math.Clamp(_top, 0, Math.Max(0, lines.Count - height));
        _scroller.Offset = new Vector(0, _top);
    }
}
