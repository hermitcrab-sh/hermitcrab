using Avalloy.Preferences;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using HermitCrab.Engine;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Xaml;

/// <summary>
/// SPIKE (HERMITCRAB_TUI=xaml): the States and Items panes as Consolonia XAML over the same
/// <see cref="StatusViewModel"/> the cell renderer draws. The ListBox moves the selection itself; only the keys
/// the spike needs are wired.
/// </summary>
public sealed partial class XamlStatusWindow : Window
{
    private readonly ITransport _transport;
    private readonly string? _source;
    private readonly PreferencesService<HermitCrabPreferences> _prefs;

    // The XAML loader needs a parameterless constructor.
    public XamlStatusWindow()
        : this(new LocalTransport(), null, null!)
    {
    }

    public XamlStatusWindow(ITransport transport, string? source, PreferencesService<HermitCrabPreferences> prefs)
    {
        _transport = transport;
        _source = source;
        _prefs = prefs;
        AvaloniaXamlLoader.Load(this);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => _ = LoadAsync();
        Closed += (_, _) => _prefs?.Dispose();
    }

    private StatusViewModel? Status => DataContext as StatusViewModel;

    private async Task LoadAsync()
    {
        var prefs = _prefs.Current.Status;
        var load = await Workspace.LoadAsync(_transport, _source ?? prefs.SpecRepo);
        if (load.Workspace is not { } workspace)
        {
            this.FindControl<TextBlock>("ItemsTitle")!.Text = "[3] Items · the spec repo didn't load";
            return;
        }

        var status = new StatusViewModel(workspace, new AvaloniaDispatcher(), TimeProvider.System,
            new StatusOptions(prefs.ConfirmFixAll, prefs.ShowOkExpanded));
        DataContext = status;
        UpdateTitle();
        status.Groups.ToList().ForEach(g => g.PropertyChanged += (_, _) => UpdateTitle());
        // Focus once the rows exist, so the ListBox's own arrow-key handling has something to move.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => this.FindControl<ListBox>("ItemsList")!.Focus(),
            Avalonia.Threading.DispatcherPriority.Loaded);
        if (prefs.CheckOnLaunch)
        {
            await status.CheckAsync();
        }
    }

    private void UpdateTitle() =>
        this.FindControl<TextBlock>("ItemsTitle")!.Text = $"[3] Items · {Status?.Items.Count ?? 0}";

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Status is not { } status)
        {
            if (e.KeySymbol == "q")
            {
                Close();
            }

            return;
        }

        switch (e.KeySymbol)
        {
            case "q":
                Close();
                break;
            case "R":
                _ = status.CheckAsync();
                break;
            case "h":
                status.Collapse();
                break;
            case "l":
                status.Expand();
                break;
            case "j":
                status.MoveSelection(1);
                break;
            case "k":
                status.MoveSelection(-1);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
