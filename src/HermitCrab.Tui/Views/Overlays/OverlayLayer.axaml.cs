using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalloy.Commands;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>
/// Shows the shell's open overlay over the screen. Follows the shell, its command line, the open palette and the
/// pending fix; on any change it shows the one overlay <see cref="ShellViewModel.Overlay"/> names, at the place
/// <see cref="OverlayContentBuilder"/> gives, with what it shows. One way: nothing here writes to a view model
/// (the full-screen detail's <c>PaneScroll</c> clamps <c>DetailScroll</c>, as the panes do).
/// </summary>
public sealed partial class OverlayLayer : UserControl
{
    private readonly CompletionPopup _completions;
    private readonly PalettePopup _palette;
    private readonly HelpDialog _help;
    private readonly DetailOverlay _detail;
    private readonly ConfirmDialog _confirm;
    private ShellViewModel? _shell;
    private CommandPaletteViewModel? _following;

    public OverlayLayer()
    {
        AvaloniaXamlLoader.Load(this);
        _completions = this.FindControl<CompletionPopup>("Completions")!;
        _palette = this.FindControl<PalettePopup>("Palette")!;
        _help = this.FindControl<HelpDialog>("Help")!;
        _detail = this.FindControl<DetailOverlay>("Detail")!;
        _confirm = this.FindControl<ConfirmDialog>("Confirm")!;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnChanged;
            _shell.CommandLine.PropertyChanged -= OnChanged;
            _shell.Status.PropertyChanged -= OnStatusChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnChanged;
            _shell.CommandLine.PropertyChanged += OnChanged;
            _shell.Status.PropertyChanged += OnStatusChanged;
        }

        Update();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Queue();

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusViewModel.PendingFix) or nameof(StatusViewModel.Items))
        {
            Queue();
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Queue();

    /// <summary>Update at once, so the overlay is in the same frame as the change that moved it (the ghost and
    /// the popup together). Each change leaves the view model consistent, so a burst of them just repeats.</summary>
    private void Queue() => Update();

    private void Update()
    {
        Follow(_shell?.Palette);
        var shell = _shell;
        var overlay = shell?.Overlay ?? Overlay.None;
        var (width, height) = shell is null ? (0, 0) : (shell.Columns, shell.Rows);

        var completions = overlay == Overlay.CommandLine ? OverlayContentBuilder.Completions(shell!, width, height) : null;
        Show(_completions, completions?.At, completions?.Content);

        var palette = overlay == Overlay.Palette ? OverlayContentBuilder.Palette(shell!, width, height) : null;
        Show(_palette, palette?.At, palette?.Content);

        var help = overlay == Overlay.Help ? OverlayContentBuilder.Help(shell!, width, height) : ((Cells, HelpContent)?)null;
        Show(_help, help?.Item1, help?.Item2);

        var confirm = overlay == Overlay.Confirm ? OverlayContentBuilder.Confirm(shell!.Status, width, height) : null;
        Show(_confirm, confirm?.At, confirm?.Content);

        // The body, between the tab bar and the command row, as the renderer's.
        Show(_detail, overlay == Overlay.Detail ? new Cells(0, 1, width, height - 3) : null, shell);
    }

    private static void Show(Control control, Cells? at, object? content)
    {
        if (at is not { } cells || content is null)
        {
            control.IsVisible = false;
            return;
        }

        Canvas.SetLeft(control, cells.X);
        Canvas.SetTop(control, cells.Y);
        control.Width = Math.Max(0, cells.Width);
        control.Height = Math.Max(0, cells.Height);
        control.DataContext = content;
        control.IsVisible = true;
    }

    /// <summary>Follow the open palette's query, selection and results.</summary>
    private void Follow(CommandPaletteViewModel? palette)
    {
        if (ReferenceEquals(palette, _following))
        {
            return;
        }

        if (_following is not null)
        {
            _following.PropertyChanged -= OnChanged;
            if (_following.Results is INotifyCollectionChanged old)
            {
                old.CollectionChanged -= OnCollectionChanged;
            }
        }

        _following = palette;
        if (palette is not null)
        {
            palette.PropertyChanged += OnChanged;
            if (palette.Results is INotifyCollectionChanged results)
            {
                results.CollectionChanged += OnCollectionChanged;
            }
        }
    }
}
