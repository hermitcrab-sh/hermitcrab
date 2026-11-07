using System.ComponentModel;
using Avalloy.Preferences;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>
/// The XAML TUI's window (<c>HERMITCRAB_TUI=xaml</c>). It does what <see cref="TuiWindow"/> does — loads the
/// workspace, builds the view models, checks on launch, and hands every key to <see cref="ShellViewModel"/>
/// through <see cref="KeyTranslator"/> and <see cref="LeakedEscapeFilter"/> — but the screen is XAML bound one way
/// to the view models. No control takes keyboard focus or writes selection back: the view models own keys, focus,
/// selection and scrolling, so every key behaves as it does under the renderer and its tests stay valid.
///
/// <para>What isn't built in XAML yet (<see cref="XamlCoverage"/>) — Settings below 120 columns — is painted by
/// the cell renderer in this same window until it is. Before the shell exists, <see cref="StartupView"/> shows
/// loading, the welcome or the load error.</para>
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
    private WorkspaceLoad? _failed;
    private ShellViewModel? _shell;
    private int _tick;

    /// <summary>A window with nothing loaded; <see cref="Present"/> gives it a shell (the tests do).</summary>
    public ShellWindow()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Panel>("Fallback")!.Children.Add(_surface);

        // Tunnel, so the window sees every key before any control could.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);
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
            var work = shell.HandleKeyAsync(key);
            Redraw();
            if (!work.IsCompleted)
            {
                _ = RunGuardedAsync(() => work);
            }

            return;
        }

        // Before the status screen: the load error and welcome screens take r and q.
        if (key.Char == 'q' || key is { Ctrl: true, Char: 'c' })
        {
            Close();
        }
        else if (key.Char == 'r' && _failed is not null)
        {
            _ = LoadAsync();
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
