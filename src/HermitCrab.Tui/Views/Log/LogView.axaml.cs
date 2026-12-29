using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Log;

/// <summary>
/// The Log's scroll viewer owns its offset; this keeps it at the end while it's following. It follows from the
/// moment the Log opens; scrolling back (keys or the wheel) stops it, and coming back to the end (End, G, or
/// scrolling down to it) starts it again. Home and End (g and G, through the window) go to the top and the end:
/// Avalonia's ScrollViewer takes only PgUp and PgDn, and Consolonia's adds the arrows.
/// </summary>
public sealed partial class LogView : UserControl
{
    private ShellViewModel? _shell;
    private bool _following = true;

    public LogView()
    {
        InitializeComponent();
        Scroller.ScrollChanged += OnScrollChanged;
        Scroller.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Bubble);
        Scroller.AddHandler(KeyDownEvent, OnUserInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(PointerWheelChangedEvent, OnUserInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Whether new output scrolls into view: the Log is at its end.</summary>
    public bool IsFollowing => _following;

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
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.View) && _shell!.View == ShellView.Log)
        {
            // Opening the Log shows its end.
            _following = true;
            Dispatcher.UIThread.Post(Scroller.ScrollToEnd, DispatcherPriority.Loaded);
        }
    }

    /// <summary>The user scrolled, or only the offset moved: follow exactly when that reached the end. Then, while
    /// following and not at the end (new lines, a resize, a wrapped line taller than the panel guessed), go there.
    /// Lines wrap to different heights, so the extent is the panel's estimate until the lines in view are measured,
    /// and an offset change can come with an extent change: when the user scrolled (Home while following measures
    /// the top), it's still theirs; otherwise it's the panel settling, which mustn't stop the following.</summary>
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.Y != 0 && (_userScrolled || Held || (e.ExtentDelta.Y == 0 && e.ViewportDelta.Y == 0)))
        {
            _following = AtEnd;
        }

        _userScrolled = false;
        if (_following && !AtEnd)
        {
            Scroller.ScrollToEnd();
        }
    }

    /// <summary>The Log shows its last row.</summary>
    private bool AtEnd => Scroller.Offset.Y >= Scroller.Extent.Height - Scroller.Viewport.Height - 0.5;

    /// <summary>A key, the wheel or the mouse on the Log, until the layout it caused has run: an offset change then
    /// is the user's. It doesn't outlast that, or a key that went nowhere (j at the end) would make the panel's
    /// settling after the next output look like the user scrolling back.</summary>
    private bool _userScrolled;

    private void OnUserInput(object? sender, RoutedEventArgs e)
    {
        if (!_userScrolled)
        {
            _userScrolled = true;
            Dispatcher.UIThread.Post(() => _userScrolled = false, DispatcherPriority.Background);
        }
    }

    /// <summary>The pointer last pressed on the Log, while it may still be held there.</summary>
    private IPointer? _pressed;

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = e.Pointer;
        OnUserInput(sender, e);
    }

    /// <summary>The button is held on the Log: a drag of the scroll bar's thumb, or its track or arrows held down,
    /// keeps moving the offset long after the press. The pointer is captured by what was pressed until it's let go
    /// or loses the capture, so asking where the capture is, rather than keeping a flag, can't outlast either.</summary>
    private bool Held
    {
        get
        {
            if (_pressed?.Captured is Visual captured && (ReferenceEquals(captured, Scroller) || Scroller.IsVisualAncestorOf(captured)))
            {
                return true;
            }

            _pressed = null;
            return false;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Home:
                Scroller.ScrollToHome();
                e.Handled = true;
                break;
            case Key.End:
                _following = true;
                _userScrolled = false;   // on its way to the end, whatever the estimate says
                Scroller.ScrollToEnd();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Put keyboard focus in the scroll viewer while the Log shows, so its keys scroll it.</summary>
    public void Follow()
    {
        FollowNow();
        Dispatcher.UIThread.Post(FollowNow, DispatcherPriority.Loaded);
    }

    private void FollowNow()
    {
        if (_shell is { View: ShellView.Log, Overlay: Overlay.None } && IsEffectivelyVisible && !Scroller.IsFocused)
        {
            Scroller.Focus();
        }
    }
}
