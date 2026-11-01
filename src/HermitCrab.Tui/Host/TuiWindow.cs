using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HermitCrab.Engine;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Host;

/// <summary>Posts view-model updates to Avalonia's UI thread.</summary>
internal sealed class AvaloniaDispatcher : IUiDispatcher
{
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}

/// <summary>
/// The one window: loads the workspace, then hands keys to the <see cref="ShellViewModel"/> and paints what
/// <see cref="ScreenRenderer"/> draws. It redraws on every key and ten times a second, so streamed check results,
/// spinners and "checked 12s ago" stay live without wiring every property change to a repaint.
/// </summary>
internal sealed class TuiWindow : Window
{
    private readonly ITransport _transport;
    private readonly string? _source;
    private readonly CellSurface _surface = new();
    private readonly ScreenRenderer _renderer = new();
    private readonly DispatcherTimer _timer;
    private WorkspaceLoad? _failed;
    private ShellViewModel? _shell;
    private int _tick;
    private int _seconds;

    public TuiWindow(ITransport transport, string? source)
    {
        _transport = transport;
        _source = source;
        Content = _surface;
        Background = Avalonia.Application.Current!.Resources.TryGetResource(Tokens.Bg, null, out var bg) ? bg as Avalonia.Media.IBrush : null;

        // Tunnel, so the window sees every key before anything else could (nothing else takes focus).
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => OnTimer());
        Opened += (_, _) =>
        {
            _timer.Start();
            _ = LoadAsync();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private async Task LoadAsync()
    {
        _failed = null;
        _shell = null;
        Redraw();
        var load = await Workspace.LoadAsync(_transport, _source);
        if (load.Workspace is not { } workspace || StartupRenderer.IsFirstRun(load))
        {
            _failed = load;
            Redraw();
            return;
        }

        var status = new StatusViewModel(workspace, new AvaloniaDispatcher(), TimeProvider.System);
        foreach (var warning in status.LoadWarnings)
        {
            status.Log.Append(warning);
        }

        if (status.LoadWarnings.Count > 0)
        {
            status.Message = $"{status.LoadWarnings.Count} warning(s) loading the spec repo; L shows them in the Log.";
        }

        _shell = new ShellViewModel(status, Close);
        Redraw();

        // "Run all checks on launch" (Settings, S1) is on by default; the screen shows the fleet file's last
        // results until each check comes back.
        await RunGuardedAsync(() => status.CheckAsync());
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (KeyTranslator.Translate(e.Key, e.KeyModifiers, e.KeySymbol) is not { } key)
        {
            return;
        }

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
        _tick++;
        if (++_seconds % 10 == 0)
        {
            _shell?.Status.RefreshClock();
        }

        Redraw();
    }

    private void Redraw()
    {
        var width = Math.Max(20, (int)ClientSize.Width);
        var height = Math.Max(8, (int)ClientSize.Height);
        CellBuffer buffer;
        if (_shell is { } shell)
        {
            if (shell.Columns != width || shell.Rows != height)
            {
                shell.Resize(width, height);
            }

            buffer = _renderer.Render(shell, width, height, _tick);
        }
        else
        {
            buffer = _failed is { } failed ? StartupRenderer.Failed(failed, width, height) : StartupRenderer.Loading(_source, width, height, _tick);
        }

        _surface.Paint(buffer);
    }
}
