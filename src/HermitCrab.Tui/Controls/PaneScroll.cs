using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Controls;

/// <summary>
/// Scrolls a pane's <see cref="ScrollViewer"/> to a line offset the view model owns (<c>DetailScroll</c>,
/// <c>DiffScroll</c>), and shows <c>3–10/24</c> in the pane's caption while there's more than fits. The view model
/// only knows the keys pressed, not how many lines there are, so the offset is clamped here and the clamped
/// value written back, as the renderer does: a <c>k</c> after scrolling past the end then moves at once.
/// A scroller with no pane (the narrow detail split) gets the clamping without the caption.
/// </summary>
public sealed class PaneScroll
{
    private readonly Pane? _pane;
    private readonly ScrollViewer _scroller;
    private readonly string _property;
    private readonly Func<int> _get;
    private readonly Action<int> _set;
    private INotifyPropertyChanged? _owner;

    /// <param name="property">The view model property's name, to follow its changes.</param>
    public PaneScroll(Pane? pane, ScrollViewer scroller, string property, Func<int> get, Action<int> set)
    {
        _pane = pane;
        _scroller = scroller;
        _property = property;
        _get = get;
        _set = set;
        scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty || e.Property == ScrollViewer.ExtentProperty)
            {
                Apply();
            }
        };
    }

    /// <summary>Follow <paramref name="owner"/>'s scroll property (null to stop).</summary>
    public void Follow(INotifyPropertyChanged? owner)
    {
        if (_owner is not null)
        {
            _owner.PropertyChanged -= OnChanged;
        }

        _owner = owner;
        if (_owner is not null)
        {
            _owner.PropertyChanged += OnChanged;
        }

        Apply();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == _property)
        {
            Apply();
        }
    }

    private void Apply()
    {
        // A hidden scroller (the other layout's detail) keeps its last extent; it mustn't clamp the offset to it.
        var height = (int)_scroller.Viewport.Height;
        if (_owner is null || height <= 0 || !_scroller.IsEffectivelyVisible)
        {
            return;
        }

        var lines = (int)Math.Ceiling(_scroller.Extent.Height);
        var scroll = Math.Clamp(_get(), 0, Math.Max(0, lines - height));
        if (scroll != _get())
        {
            _set(scroll);
        }

        _scroller.Offset = new Vector(0, scroll);
        if (_pane is null)
        {
            return;
        }

        if (lines > height)
        {
            _caption.Text = $"{scroll + 1}–{Math.Min(lines, scroll + height)}/{lines}";
            _pane.Caption = _caption;
        }
        else
        {
            _pane.Caption = null;
        }
    }

    private readonly TextBlock _caption = new() { Foreground = Theme.Brush(Tokens.Neutral600) };
}
