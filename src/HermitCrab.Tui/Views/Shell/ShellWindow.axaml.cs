using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Views.Spec;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>Open a profile source without preparing, checking or assigning this machine.</summary>
public sealed partial class ShellWindow : Window
{
    private readonly ITransport _transport;
    private readonly Func<PreferencesService<HermitCrabPreferences>> _createPreferences;
    private PreferencesService<HermitCrabPreferences>? _prefs;
    private readonly DispatcherTimer _timer;
    private readonly LeakedEscapeFilter _escapes = new();
    private bool _delivering;
    private string? _source;
    private string? _displayFolder;
    private string? _retrySelection;
    private bool _loading;
    private string? _afterLoad;
    private ProfilePreviewViewModel? _preview;
    private WelcomeViewModel? _welcome;
    private string? _problem;

    public ShellWindow() : this(new LocalTransport(), null, TuiApp.CreatePreferences) { }

    public ShellWindow(ITransport transport, string? source, PreferencesService<HermitCrabPreferences> prefs, string? lead = null)
        : this(transport, source, () => prefs, lead)
    {
        _prefs = prefs;
    }

    internal ShellWindow(ITransport transport, string? source, Func<PreferencesService<HermitCrabPreferences>> createPreferences, string? lead = null)
    {
        _transport = transport;
        _source = source;
        _createPreferences = createPreferences;
        _afterLoad = lead;
        AvaloniaXamlLoader.Load(this);
        var startup = this.FindControl<StartupView>("Startup")!;
        startup.RetryRequested += (_, _) => Retry();
        startup.QuitRequested += (_, _) => Close();

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) =>
        {
            e.Handled |= !_delivering
                && !(e.Text is { Length: > 1 } && FocusManager?.GetFocusedElement() is TextBox { IsReadOnly: false });
        }, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => Redraw();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => OnTimer());
        Opened += (_, _) =>
        {
            _timer.Start();
            _ = LoadAsync();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _prefs?.Dispose();
        };
    }

    private string? SavedSource()
    {
        try
        {
            if (_prefs is not null)
            {
                return _prefs.LastLoadError is null ? _prefs.Current.Status.SpecRepo
                    : throw new InvalidDataException("Unreadable settings.");
            }

            using var settings = _createPreferences();
            return settings.Peek() switch
            {
                null => null,
                { Status: { } status } => status.SpecRepo,
                _ => throw new InvalidDataException("Invalid settings."),
            };
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("Cannot read preferences. Repair them and retry, or choose a folder.", ex);
        }
    }

    private void RememberSource(string folder)
    {
        if (_prefs is null)
        {
            var settings = _createPreferences();
            try
            {
                // Initialize seeds defaults for a missing file. Never do that after a failed read.
                if (settings.Peek() is { Status: null })
                {
                    throw new InvalidDataException("Invalid settings.");
                }

                settings.Initialize();
                _prefs = settings;
            }
            catch
            {
                settings.Dispose();
                throw;
            }
        }

        if (_prefs.LastLoadError is not null)
        {
            throw new InvalidOperationException("Profile saved. Could not read settings to remember the folder.");
        }

        _prefs.Current.Status.SpecRepo = folder;
        _prefs.SaveNow();
    }

    private async Task LoadAsync(string? selection = null)
    {
        var folder = selection ?? _source;
        _loading = true;
        _displayFolder = folder;
        // Only a folder chosen in Welcome should retain that intent across retries.
        _retrySelection = selection;
        Redraw();
        try
        {
            var target = await _transport.DescribeForPreviewAsync();
            folder ??= SavedSource();
            var remember = selection is not null || string.IsNullOrWhiteSpace(folder);
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = await RepoSetup.SourceDirectoryAsync(_transport, target) ?? "~/.local/share/chezmoi";
            }

            if (folder.StartsWith("~/", StringComparison.Ordinal) || folder.StartsWith("~\\", StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(target.HomeDirectory))
                {
                    throw new InvalidOperationException("Cannot find your home directory. Choose a folder.");
                }

                folder = target.HomeDirectory.TrimEnd('/', '\\') + folder[1..];
            }

            var windows = target.Os == TargetOs.Windows;
            folder = windows ? folder.Replace('/', '\\') : folder;
            if (windows ? folder.Length < 4 || !char.IsAsciiLetter(folder[0]) || folder[1..3] != ":\\"
                        : !folder.StartsWith('/') || folder.Length == 1)
            {
                throw new InvalidOperationException("Choose an absolute folder path below the filesystem root.");
            }

            folder = folder.TrimEnd('/', '\\');
            var preview = await ProfilePreviewViewModel.TryOpenAsync(_transport, folder);
            if (preview is null)
            {
                ShowWelcome("Folder occupied. Files left untouched. Choose a fresh folder.", folder);
                return;
            }

            if (remember)
            {
                preview.Saved = () => RememberSource(preview.Source);
            }
            ConfigureProfileEditor(preview);
            this.FindControl<ContentControl>("Preview")!.Content = new ProfilePreviewView { DataContext = preview };
            _source = folder;
            _preview = preview;
            _welcome = null;
            _displayFolder = null;
            _retrySelection = null;
        }
        catch (Exception ex)
        {
            ShowWelcome($"Could not open. {ToolText.Line(ex.Message)}", folder);
        }
        finally
        {
            _loading = false;
            Redraw();
        }
    }

    private void ShowWelcome(string? problem = null, string? displayFolder = null)
    {
        _problem = problem;
        _displayFolder = displayFolder;
        _welcome = new WelcomeViewModel(_transport, _source ?? "", problem is null && _preview?.Fresh == true,
            folder => LoadAsync(folder));
        if (!_loading)
        {
            Redraw();
        }
    }

    private void Retry()
    {
        if (!_loading && _welcome is { IsIdle: true })
        {
            _ = LoadAsync(_retrySelection);
        }
    }

    private void HandOver(HandoffRequest request)
    {
        TuiHost.Request(request);
        Close();
    }

    partial void ConfigureProfileEditor(ProfilePreviewViewModel preview);
    partial void OpenProfileTasks(ITransport transport, string source, string profile, ref bool opened);
    partial void OpenProfileSetup(ITransport transport, string source, string profile, ref bool opened);
    partial void HandleProfileSetupKey(KeyEventArgs e);

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_loading)
        {
            e.Handled = true;
            return;
        }

        if (_delivering)
        {
            return;   // a key Deliver is handing to the focused control
        }

        if (_preview is not null && _welcome is null)
        {
            HandleProfileSetupKey(e);
            if (e.Handled || this.FindControl<ContentControl>("Preview")!.Content is not ProfilePreviewView)
            {
                return;
            }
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
        if (_loading)
        {
            return;
        }

        if (_welcome is { } welcome)
        {
            WelcomeKey(welcome, key);
            return;
        }

        if (_preview is { } preview)
        {
            if (preview.Busy)
            {
                return;
            }

            if (key is { Ctrl: false, Char: 'w' } && !preview.Editing && preview.PanelTitle is null)
            {
                ShowWelcome();
            }
            else if (preview.CanOpenPanel && !key.Ctrl && key.Char is 't' or 'a' &&
                preview.Preview.SelectedProfile is { } profile)
            {
                var opened = false;
                if (key.Char == 't')
                {
                    OpenProfileTasks(_transport, preview.Source, profile, ref opened);
                }
                else
                {
                    OpenProfileSetup(_transport, preview.Source, profile, ref opened);
                }

                if (!opened)
                {
                    preview.Notice = "This machine panel is unavailable.";
                }
            }
            else if (key is { Ctrl: false, Char: 'q' } && !preview.Editing && !preview.Typing || key is { Ctrl: true, Char: 'c' })
            {
                Close();
            }
            else if (!key.Ctrl && !preview.HandleKey(key))
            {
                Deliver(key);
            }
        }
    }

    private void WelcomeKey(WelcomeViewModel welcome, KeyPress key)
    {
        if (key is { Ctrl: true, Char: 'c' } && !welcome.IsBusy)
        {
            Close();
            return;
        }

        if (welcome.IsBusy || key.Ctrl)
        {
            return;
        }

        if (welcome.ConfirmingClone)
        {
            if (key.Char == 'y')
            {
                _ = welcome.ConfirmCloneAsync();
            }
            else if (key.Key == KeyName.Escape)
            {
                welcome.CancelEdit();
            }
        }
        else if (key.Key == KeyName.Enter)
        {
            _ = welcome.ActivateAsync();
        }
        else if (key.Key == KeyName.Escape)
        {
            if (welcome.IsEditing)
            {
                welcome.CancelEdit();
            }
            else if (_preview is not null)
            {
                _welcome = null;
                _displayFolder = null;
                _retrySelection = null;
                Redraw();
            }
        }
        else if (welcome.IsEditing)
        {
            Deliver(key);
        }
        else if (key.Char == 'j' || key.Key == KeyName.Down)
        {
            welcome.Move(1);
        }
        else if (key.Char == 'k' || key.Key == KeyName.Up)
        {
            welcome.Move(-1);
        }
        else if (key.Char == 'q')
        {
            Close();
        }
        else if (key.Char == 'r')
        {
            Retry();
        }
    }

    private void Deliver(KeyPress key)
    {
        if (FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true } target)
        {
            return;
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
            return;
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
    }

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

    private void OnTimer()
    {
        foreach (var press in _escapes.Flush(Environment.TickCount64))
        {
            Dispatch(press);
        }

        BusySpinner.Shared.Advance();
    }

    private void Redraw()
    {
        var startup = this.FindControl<StartupView>("Startup")!;
        var host = this.FindControl<ContentControl>("Preview")!;
        host.IsVisible = !_loading && _preview is not null && _welcome is null;
        startup.IsVisible = !host.IsVisible;
        if (_loading)
        {
            startup.ShowLoading(_displayFolder ?? _source);
        }
        else if (_welcome is not null)
        {
            startup.ShowWelcome(_displayFolder ?? _source, _problem, _welcome);
        }
        else if (_preview is { } preview)
        {
            preview.Resize(Math.Max(20, (int)ClientSize.Width), Math.Max(8, (int)ClientSize.Height));
        }
        else
        {
            startup.ShowLoading(_source);
        }
    }
}
