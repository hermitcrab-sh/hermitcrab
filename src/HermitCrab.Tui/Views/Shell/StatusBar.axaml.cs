using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>One status-bar key hint: <c>f fix</c>, after the separator that keeps it from the one before.</summary>
public sealed record KeyHint(string Separator, string Key, string Label);

public sealed partial class StatusBar : UserControl
{
    private ShellViewModel? _shell;

    public StatusBar()
    {
        AvaloniaXamlLoader.Load(this);
        SizeChanged += (_, _) => FitHints();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnChanged;
            _shell.Status.PropertyChanged -= OnChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnChanged;
            _shell.Status.PropertyChanged += OnChanged;
        }

        FitHints();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.Layout) or nameof(ShellViewModel.View) or nameof(ShellViewModel.Board)
            or nameof(StatusViewModel.CheckedAgo) or nameof(StatusViewModel.IsChecking))
        {
            FitHints();
        }
    }

    /// <summary>The shell's hints, right-aligned, dropping from the end the ones that would run into the left side
    /// (as the design does).</summary>
    private void FitHints()
    {
        var hints = this.FindControl<ItemsControl>("Hints")!;
        if (_shell is not { } shell)
        {
            hints.ItemsSource = null;
            return;
        }

        var status = shell.Status;
        var settings = shell.View == ShellView.Settings;
        var wide = shell.Layout == LayoutMode.Wide && !settings;
        // In cells, as Consolonia lays them out: a host or OS name may hold wide characters.
        static int W(string text) => Words.Width(text);
        var left = settings
            ? W(" SETTINGS ") + W("  saved as you go") + (status.IsChecking ? W("  ⠋ checking…") : 0)
            : W($" {status.Mode} ") + W($"  {status.Host}") + (status.ProfileLabel is { } profile ? W($" · {profile}") : 0) + (wide
                ? W($" · {status.OsName}") + 3 + (status.Revision is { } rev ? W(rev) + 3 : 0)
                    + (status.IsChecking ? W("⠋ checking…") : W(status.CheckedAgo))
                : status.IsChecking ? W("  ⠋ checking…") : 0);
        // The wide list's hints are spaced; Settings', the narrow layouts' and the board's are dotted (design 2a,
        // 1c, S1), as the design draws them.
        var separator = wide && !shell.Board ? "  " : " · ";
        var width = (int)Bounds.Width;
        var all = shell.Hints(shell.Layout).ToList();
        for (var count = all.Count; count > 0; count--)
        {
            var fitted = all.Take(count).Select((h, i) => new KeyHint(i == 0 ? "" : separator, h.Key, " " + h.Label + (i == count - 1 ? " " : ""))).ToList();
            if (width == 0 || width - fitted.Sum(h => W(h.Separator) + W(h.Key) + W(h.Label)) > left + 2)
            {
                hints.ItemsSource = fitted;
                return;
            }
        }

        hints.ItemsSource = null;
    }
}
