using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HermitCrab.Engine.Processes;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Tui.Views.Setup;

public sealed partial class ProfileSetupView : UserControl
{
    private ProfileSetupViewModel Model => (ProfileSetupViewModel)DataContext!;
    private Key _pending;
    private bool _busy;

    public ProfileSetupView(ProfileSetupViewModel model) : this() => DataContext = model;

    public ProfileSetupView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, Handle, RoutingStrategies.Tunnel);
        Loaded += (_, _) =>
        {
            Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Loaded);
            _ = RunAsync(() => Model.ReviewAsync());
        };
    }

    public Action? ClosePanel { get; init; }
    public Action? Apply { get; init; }
    public Func<string, IReadOnlyList<string>?, Task>? Report { get; init; }

    private async Task RunAsync(Func<Task> run)
    {
        _busy = true;
        Message.Text = "Please wait…";
        Hints.Text = "";
        try
        {
            await run();
            Draw();
        }
        catch (Exception ex) when (ProfileSetupViewModel.IsExpected(ex))
        {
            Review.Text = "";
            Message.Text = ToolText.Line(ex.Message);
            Hints.Text = "r Refresh · Esc back";
            if (Report is not null)
            {
                await Report($"Profile {Model.Profile} · {Message.Text}", null);
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private void Draw()
    {
        Title.Text = ToolText.Line($"Active · {Model.Active ?? "none"}   Selection · {Model.Profile}");
        Review.Text = string.Join("\n", Model.Lines);
        Body.ScrollToHome();
        Message.Text = Model.Message;
        var action = Model.CanCheck ? "c Check · a Set up · " : Model.CanSave ? "s Assign · " : "";
        Hints.Text = action + "x Exclusions · o Overrides · r Refresh · ↑↓ Scroll · Esc back";
    }

    private void Handle(object? sender, KeyEventArgs e)
    {
        if (_busy)
        {
            e.Handled = true;
            return;
        }
        if (Input.IsVisible && e.Key is not (Key.Enter or Key.Escape))
        {
            return;
        }

        e.Handled = true;
        var pending = _pending;
        _pending = Key.None;
        if (Input.IsVisible)
        {
            Input.IsVisible = false;
            Focus();
            if (e.Key == Key.Enter)
            {
                var value = Input.Text ?? "";
                _ = RunAsync(() => pending == Key.X
                    ? Model.ReviewAsync(value, Model.Overrides)
                    : Model.ReviewAsync(Model.Excludes, string.IsNullOrWhiteSpace(value) ? "{}" : value));
                return;
            }
            Draw();
            return;
        }

        if (pending != Key.None)
        {
            if (e.Key == Key.Y && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                _ = RunAsync(() => ConfirmAsync(pending));
            }
            else
            {
                Draw();
            }
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                ClosePanel?.Invoke();
                break;
            case Key.X or Key.O:
                _pending = e.Key;
                Message.Text = e.Key == Key.X ? "Comma-separated keys, e.g. cli.git" : "YAML mapping, e.g. {manual: {vpn: Sign in}}";
                Hints.Text = "Enter review · Esc cancel";
                Input.IsVisible = true;
                Input.Text = e.Key == Key.X ? Model.Excludes : Model.Overrides;
                Input.Focus();
                Input.SelectAll();
                break;
            case Key.R:
                _ = RunAsync(() => Model.ReviewAsync());
                break;
            case Key.S when Model.CanSave:
            case Key.C or Key.A when Model.CanCheck:
                _pending = e.Key;
                Message.Text = e.Key switch
                {
                    Key.S => "Save this machine's profile and exceptions? Nothing will be installed.",
                    Key.C => "Run the selected checks, including scripts, and record status?",
                    _ => "Set up this machine? Setup asks before running commands and applying changes.",
                };
                Hints.Text = "y Confirm · any other key cancels";
                break;
            case Key.Up or Key.Down or Key.PageUp or Key.PageDown:
                var delta = e.Key is Key.PageUp or Key.PageDown ? Math.Max(1, Body.Bounds.Height - 1) : 1;
                Body.Offset = new Vector(0, Math.Max(0, Body.Offset.Y + (e.Key is Key.Up or Key.PageUp ? -delta : delta)));
                break;
        }
    }

    private async Task ConfirmAsync(Key action)
    {
        if (action == Key.A)
        {
            if (await Model.ReadyAsync())
            {
                Apply?.Invoke();
            }
            return;
        }

        IReadOnlyList<string>? results = null;
        if (action == Key.S)
        {
            await Model.SaveAsync();
        }
        else if (action == Key.C)
        {
            results = await Model.CheckAsync();
        }
        if (Report is not null)
        {
            await Report(Model.Message, results);
        }
    }
}
