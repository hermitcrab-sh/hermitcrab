using System.ComponentModel;
using Avalonia.Controls;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class NarrowDetail : UserControl
{
    private ShellViewModel? _shell;
    private StatusViewModel? _status;

    public NarrowDetail() => InitializeComponent();

    /// <summary>The focusable scroll viewer that holds the detail's keyboard focus.</summary>
    public ScrollViewer Body => Scroller;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
            _shell.Status.PropertyChanged -= OnStatusChanged;
        }

        _shell = DataContext as ShellViewModel;
        _status = _shell?.Status;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
            _shell.Status.PropertyChanged += OnStatusChanged;
        }

        ShowFocus();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.Focus) or nameof(ShellViewModel.Overlay))
        {
            ShowFocus();
        }
    }

    /// <summary>The rule is the accent while the detail has focus: the narrow split focused, or the compact
    /// detail open.</summary>
    private void ShowFocus()
    {
        Rule.Classes.Set("active", _shell is { Focus: Pane.Detail } or { Overlay: Overlay.Detail });
        // Workaround: Consolonia's LineSeparator doesn't redraw when its brush changes (docs/consolonia-findings.md, 11).
        Rule.InvalidateVisual();
    }

    /// <summary>A new selection starts at its top. No frame here, so no <c>3–10/24</c> caption: the scroll bar
    /// says where it is.</summary>
    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StatusViewModel.Selected))
        {
            Scroller.Offset = default;
        }
    }
}
