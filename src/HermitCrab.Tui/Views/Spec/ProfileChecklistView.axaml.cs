using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Views.Spec;

public sealed partial class ProfileChecklistView : UserControl
{
    public event EventHandler? CloseRequested;

    public static async Task ShowAsync(ContentControl preview, ITransport transport, string source, string profile)
    {
        var previous = preview.Content;
        var focus = TopLevel.GetTopLevel(preview)?.FocusManager?.GetFocusedElement();
        var model = await ProfileChecklistViewModel.OpenAsync(transport, source, profile);
        if (!ReferenceEquals(preview.Content, previous) || !preview.IsEffectivelyVisible)
        {
            return;
        }

        var view = new ProfileChecklistView { DataContext = model };
        view.CloseRequested += (_, _) =>
        {
            if (ReferenceEquals(preview.Content, view))
            {
                preview.Content = previous;
                Dispatcher.UIThread.Post(() => focus?.Focus(), DispatcherPriority.Loaded);
            }
        };
        preview.Content = view;
    }

    public ProfileChecklistView()
    {
        InitializeComponent();
        Loaded += (_, _) => Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
        AddHandler(KeyDownEvent, Handle, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ProfileChecklistViewModel model)
        {
            var first = model.Rows.TakeWhile(r => r.Item is null && !r.Diagnostic).Count();
            Place(model, first < model.Rows.Count ? first : 0);
        }
    }

    private void Place(ProfileChecklistViewModel model, int index)
    {
        Tasks.ItemsSource = model.Rows;
        Tasks.SelectedIndex = Math.Clamp(index, 0, model.Rows.Count - 1);
        Dispatcher.UIThread.Post(() =>
        {
            Tasks.ScrollIntoView(Tasks.SelectedIndex);
            if (IsEffectivelyVisible)
            {
                Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    private async void Handle(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ProfileChecklistViewModel model)
        {
            return;
        }

        if (model.Busy || e.KeyModifiers != KeyModifiers.None ||
            KeyTranslator.Translate(e.Key, e.KeyModifiers, e.KeySymbol) is not { } key)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        var index = Tasks.SelectedIndex;
        switch (key)
        {
            case { Key: KeyName.Escape }:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
            case { Char: ' ' } or { Key: KeyName.Enter }:
                await model.ToggleAsync(index);
                if (!ReferenceEquals(Tasks.ItemsSource, model.Rows))
                {
                    Place(model, index);
                }

                break;
            case { Key: KeyName.Up } or { Char: 'k' }:
            case { Key: KeyName.Down } or { Char: 'j' }:
                var step = key.Key == KeyName.Up || key.Char == 'k' ? -1 : 1;
                var next = index + step;
                while (model.Rows.ElementAtOrDefault(next) is { Heading: true } && model.Rows.ElementAtOrDefault(next + step) is not null)
                {
                    next += step;
                }

                if (next >= 0 && next < model.Rows.Count)
                {
                    Tasks.SelectedIndex = next;
                    Tasks.ScrollIntoView(next);
                }

                break;
            case { Key: KeyName.Home or KeyName.End }:
                Tasks.SelectedIndex = key.Key == KeyName.Home ? 0 : model.Rows.Count - 1;
                Tasks.ScrollIntoView(Tasks.SelectedIndex);
                break;
        }
    }
}
