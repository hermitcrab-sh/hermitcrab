using System.ComponentModel;
using Avalloy.Preferences;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Views.Log;
using HermitCrab.Tui.Views.Settings;
using HermitCrab.Tui.Views.Overlays;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>
/// The XAML TUI's window (<c>HERMITCRAB_TUI=xaml</c>). It does what <see cref="TuiWindow"/> does — loads the
/// workspace, builds the view models and checks on launch — and routes the keys.
///
/// <para><b>Keys.</b> Every key is caught here first (a tunnel handler), turned into a <see cref="KeyPress"/>
/// (<see cref="KeyTranslator"/>) and passed through <see cref="LeakedEscapeFilter"/>, which holds or drops what
/// may be a leaked escape sequence (docs/consolonia-findings.md, findings 2 and 3). Each key the filter releases
/// goes to whoever <see cref="ShellViewModel.OwnerOf"/> names: the shell's keys (commands, Tab and 1–5, Esc, ↵)
/// to <see cref="ShellViewModel.HandleKeyAsync"/>, and the rest (moving, scrolling, typing) back to the focused
/// control as a key or text event of our own (<see cref="Deliver"/>), j/k as ↓/↑. Nothing reaches a control
/// except through the filter, so a leaked <c>[1;2F</c> can't type into a text box any more than it can fix a
/// group. Screens not built from controls yet hand every key to the shell, as before.</para>
///
/// <para>What isn't built in XAML yet (<see cref="XamlCoverage"/>) is painted by the cell renderer in this same
/// window until it is. Before the shell exists, <see cref="StartupView"/> shows loading, the welcome or the load
/// error.</para>
/// </summary>
public sealed partial class ShellWindow : Window
{
    private readonly ITransport? _transport;
    private readonly string? _source;
    private readonly PreferencesService<HermitCrabPreferences>? _prefs;
    private readonly CellSurface _surface = new();
    private readonly ScreenRenderer _renderer = new();
    private readonly DispatcherTimer _timer;
    private readonly LeakedEscapeFilter _escapes = new();
    private bool _delivering;
    private WorkspaceLoad? _failed;
    private ShellViewModel? _shell;
    private int _tick;

    /// <summary>A window with nothing loaded; <see cref="Present"/> gives it a shell (the tests do).</summary>
    public ShellWindow()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Panel>("Fallback")!.Children.Add(_surface);
        var startup = this.FindControl<StartupView>("Startup")!;
        startup.RetryRequested += (_, _) => Retry();
        startup.QuitRequested += (_, _) => Close();

        // Tunnel, so the window sees every key before any control could.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) => e.Handled |= !_delivering, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => Redraw();

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => OnTimer());
        Opened += (_, _) =>
        {
            _timer.Start();
            if (_transport is not null)
            {
                _ = LoadAsync();
            }
            else
            {
                Redraw();
            }
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _prefs?.SaveNow();   // a change made in the last moment would otherwise wait on the debounce
            _prefs?.Dispose();
        };
    }

    public ShellWindow(ITransport transport, string? source, PreferencesService<HermitCrabPreferences> prefs)
        : this()
    {
        _transport = transport;
        _source = source;
        _prefs = prefs;
    }

    /// <summary>The shell on screen, or null while loading.</summary>
    public ShellViewModel? Shell => _shell;

    /// <summary>Show the status screen for <paramref name="shell"/>.</summary>
    public void Present(ShellViewModel shell)
    {
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }

        _shell = shell;
        _failed = null;
        shell.PropertyChanged += OnShellChanged;
        this.FindControl<Grid>("Screen")!.DataContext = shell;
        Redraw();
        FollowFocus();
    }

    private async Task LoadAsync()
    {
        _failed = null;
        _shell = null;
        Redraw();
        var prefs = _prefs!.Current.Status;
        var load = await Workspace.LoadAsync(_transport!, _source ?? prefs.SpecRepo);
        if (load.Workspace is not { } workspace || StartupRenderer.IsFirstRun(load))
        {
            _failed = load;
            Redraw();
            return;
        }

        var status = new StatusViewModel(workspace, new AvaloniaDispatcher(), TimeProvider.System,
            new StatusOptions(prefs.ConfirmFixAll, prefs.ShowOkExpanded));
        foreach (var warning in status.LoadWarnings)
        {
            status.Log.Append(warning);
        }

        if (status.LoadWarnings.Count > 0)
        {
            status.Message = $"{status.LoadWarnings.Count} warning(s) loading the spec repo; L shows them in the Log.";
        }

        var transport = _transport!;
        var shell = new ShellViewModel(status, Close)
        {
            Settings = new SettingsViewModel(_prefs.Current, _prefs.PreferencesPath, status,
                ct => BackendProbe.ProbeAsync(transport, workspace.Context.Target, ct)),
        };
        if (_prefs.LastLoadError is { } error)
        {
            status.Message = $"Settings didn't load ({error.Message}); using the defaults.";
        }

        Present(shell);

        // "Run all checks on launch" (Settings, S1), on by default; the screen shows the fleet file's last
        // results until each check comes back. Off, they stay until R.
        if (prefs.CheckOnLaunch)
        {
            await RunGuardedAsync(() => status.CheckAsync());
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_delivering)
        {
            return;   // a key Deliver is handing to the focused control
        }

        // Handled, so Consolonia doesn't also raise it as text input; Deliver does that when it should.
        e.Handled = true;
        if (KeyTranslator.Translate(e.Key, e.KeyModifiers, e.KeySymbol) is { } key)
        {
            foreach (var press in _escapes.Accept(key, Environment.TickCount64))
            {
                Dispatch(press);
            }
        }
    }

    private void Dispatch(KeyPress key)
    {
        if (_shell is { } shell)
        {
            if (shell.OwnerOf(key) == KeyOwner.Control && Deliver(key))
            {
                return;
            }

            var work = shell.HandleKeyAsync(key);
            Redraw();
            if (!work.IsCompleted)
            {
                _ = RunGuardedAsync(() => work);
            }

            return;
        }

        // Before the status screen: the load error and welcome screens take r (or ↵, Try again being the default
        // button) and q.
        if (key.Char == 'q' || key is { Ctrl: true, Char: 'c' })
        {
            Close();
        }
        else if (key.Char == 'r' || key.Key == KeyName.Enter)
        {
            Retry();
        }
    }

    private void Retry()
    {
        if (_failed is not null)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Hand <paramref name="key"/> to the focused control, as Consolonia would have: a typed character
    /// as text input into a text box, a named key as a key event (j and k as ↓ and ↑, h and l as ← and →, for the
    /// lists and the tree; g and G as Home and End, for the Log). False when nothing has focus or the key means nothing to it, and the shell has it.</summary>
    private bool Deliver(KeyPress key)
    {
        // While a line is open its text box has the typing, even before it has taken focus (`:` then `h` in one
        // burst). Otherwise the focused control, unless it was hidden since it took focus (the line just closed).
        // The same goes for an overlay's text box (the palette's query), and for the control an overlay focuses.
        var line = _shell is { } shell
            ? this.FindControl<CommandRow>("CommandRow")!.BoxFor(shell.Overlay) ?? Overlays?.BoxFor(shell.Overlay) ?? Overlays?.FocusTargetFor(shell.Overlay)
            : null;
        if ((line ?? FocusManager?.GetFocusedElement()) is not Control { IsEffectivelyVisible: true } target)
        {
            return false;
        }

        var typing = target as TextBox ?? target.FindAncestorOfType<TextBox>();
        RoutedEventArgs? args = (key, typing) switch
        {
            ({ Char: { } c }, not null) => new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = c.ToString() },
            ({ Char: 'j' }, null) => KeyEvent(Key.Down),
            ({ Char: 'k' }, null) => KeyEvent(Key.Up),
            ({ Char: 'h' }, null) => KeyEvent(Key.Left),
            ({ Char: 'l' }, null) => KeyEvent(Key.Right),
            ({ Char: 'g' }, null) => KeyEvent(Key.Home),
            ({ Char: 'G' }, null) => KeyEvent(Key.End),
            ({ Char: null }, _) when ControlKey(key.Key) is { } named => KeyEvent(named, key.Shift),
            _ => null,
        };
        if (args is null)
        {
            return false;
        }

        _delivering = true;
        try
        {
            (typing ?? target).RaiseEvent(args);
        }
        finally
        {
            _delivering = false;
        }

        return true;
    }

    private OverlayLayer? Overlays => this.FindDescendantOfType<OverlayLayer>();

    private static KeyEventArgs KeyEvent(Key key, bool shift = false) =>
        new() { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = shift ? KeyModifiers.Shift : KeyModifiers.None };

    private static Key? ControlKey(KeyName key) => key switch
    {
        KeyName.Up => Key.Up,
        KeyName.Down => Key.Down,
        KeyName.Left => Key.Left,
        KeyName.Right => Key.Right,
        KeyName.PageUp => Key.PageUp,
        KeyName.PageDown => Key.PageDown,
        KeyName.Home => Key.Home,
        KeyName.End => Key.End,
        KeyName.Backspace => Key.Back,
        _ => null,
    };

    /// <summary>Keyboard focus follows the view model: the open line's text box, else the focused pane.</summary>
    private void FollowFocus()
    {
        if (_shell is not { } shell)
        {
            return;
        }

        if ((this.FindControl<CommandRow>("CommandRow")!.BoxFor(shell.Overlay) ?? Overlays?.FocusTargetFor(shell.Overlay)) is { } box)
        {
            // Now, and again once its binding has made it visible (this handler can run before the binding's).
            box.Focus();
            Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Loaded);
        }
        else
        {
            // Each screen puts focus in its own control when it's the one showing.
            this.FindDescendantOfType<WideStatusView>()?.Follow();
            this.FindDescendantOfType<SettingsView>()?.Follow();
            this.FindDescendantOfType<LogView>()?.Follow();
        }
    }

    private async Task RunGuardedAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            if (_shell is { } shell)
            {
                shell.Status.Message = $"Failed: {ex.Message}";
                shell.Status.Log.Append($"error: {ex}");
            }
        }

        Redraw();
    }

    private void OnTimer()
    {
        foreach (var press in _escapes.Flush(Environment.TickCount64))
        {
            Dispatch(press);
        }

        BusySpinner.Shared.Advance();
        if (++_tick % 10 == 0)
        {
            _shell?.Status.RefreshClock();
        }

        // The XAML screen updates itself through its bindings; only the fallback is painted each tick.
        if (_shell is null || !XamlCoverage.Covers(_shell))
        {
            Redraw();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.View) or nameof(ShellViewModel.Layout) or nameof(ShellViewModel.Board) or nameof(ShellViewModel.Overlay))
        {
            Redraw();
            FollowFocus();
        }
    }

    private void Redraw()
    {
        var width = Math.Max(20, (int)ClientSize.Width);
        var height = Math.Max(8, (int)ClientSize.Height);
        var screen = this.FindControl<Grid>("Screen")!;
        if (_shell is { } shell)
        {
            if (shell.Columns != width || shell.Rows != height)
            {
                shell.Resize(width, height);
            }

            this.FindControl<StartupView>("Startup")!.IsVisible = false;
            var xaml = XamlCoverage.Covers(shell);
            screen.IsVisible = xaml;
            _surface.IsVisible = !xaml;
            if (!xaml)
            {
                _surface.Paint(_renderer.Render(shell, width, height, _tick));
            }

            return;
        }

        screen.IsVisible = false;
        _surface.IsVisible = false;
        var startup = this.FindControl<StartupView>("Startup")!;
        startup.IsVisible = true;
        if (_failed is { } failed)
        {
            startup.ShowFailed(failed);
        }
        else
        {
            startup.ShowLoading(_source);
        }
    }
}
