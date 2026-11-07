using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Styles;
using HcTheme = HermitCrab.Tui.Styles.Theme;   // a control's own Theme property would hide it
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Log;

/// <summary>
/// Shows the window of the Log that fits, ending <see cref="ShellViewModel.LogScroll"/> lines above the newest, as
/// the renderer does. Only those lines are built, so a 5000-line log costs what a screenful does. The offset is
/// clamped to what there is and written back, so a <c>j</c> after scrolling past the top moves at once.
/// </summary>
public sealed partial class LogView : UserControl
{
    private readonly Controls.Pane _frame;
    private readonly Panel _body;
    private readonly ItemsControl _lines;
    private ShellViewModel? _shell;
    private LogViewModel? _log;

    public LogView()
    {
        AvaloniaXamlLoader.Load(this);
        _frame = this.FindControl<Controls.Pane>("Frame")!;
        _body = this.FindControl<Panel>("Body")!;
        _lines = this.FindControl<ItemsControl>("Lines")!;
        _body.SizeChanged += (_, _) => Show();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
            _log!.Lines.CollectionChanged -= OnLinesChanged;
        }

        _shell = DataContext as ShellViewModel;
        _log = _shell?.Status.Log;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
            _log!.Lines.CollectionChanged += OnLinesChanged;
        }

        Show();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.LogScroll) or nameof(ShellViewModel.View))
        {
            Show();
        }
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Show();

    private void Show()
    {
        if (_shell is not { } shell || _log is not { } log)
        {
            return;
        }

        var lines = log.Lines;
        _frame.Title = lines.Count == 1 ? "Log · 1 line" : $"Log · {lines.Count} lines";
        var height = (int)_body.Bounds.Height;
        if (shell.View != ShellView.Log || height <= 0 || lines.Count == 0)
        {
            _lines.ItemsSource = null;
            return;
        }

        var scroll = Math.Clamp(shell.LogScroll, 0, Math.Max(0, lines.Count - height));
        if (scroll != shell.LogScroll)
        {
            shell.LogScroll = scroll;   // raises LogScroll again, which shows the clamped window
            return;
        }

        var last = lines.Count - scroll;
        var first = Math.Max(0, last - height);
        _lines.ItemsSource = Enumerable.Range(first, last - first).Select(i => Line(lines[i])).ToList();
    }

    /// <summary>A log line in the renderer's colours: diff lines as the diff pane draws them, rules dim, errors and
    /// warnings in the drifted colour, the rest neutral-300.</summary>
    private static DiffLine Line(string line) =>
        line.StartsWith('+') || line.StartsWith('-') || line.StartsWith("@@", StringComparison.Ordinal)
            ? DiffLine.Parse(line)
            : new DiffLine(line, HcTheme.Brush(
                line.StartsWith("──", StringComparison.Ordinal) ? Tokens.Neutral600
                : line.StartsWith("error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("warning", StringComparison.OrdinalIgnoreCase) ? Tokens.DriftedFg
                : Tokens.Neutral300), null);
}
