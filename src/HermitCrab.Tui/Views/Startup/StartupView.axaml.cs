using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using HermitCrab.Engine;
using HermitCrab.Tui.Render;
using HcTheme = HermitCrab.Tui.Styles.Theme;   // a control's own Theme property would hide it

namespace HermitCrab.Tui.Views.Startup;

/// <summary>A run of text in one colour.</summary>
public sealed record StartupSegment(string Text, IBrush Foreground);

/// <summary>A line of the welcome or load-failed box; no runs is a blank line.</summary>
public sealed record StartupLine(IReadOnlyList<StartupSegment> Segments);

/// <summary>
/// What <see cref="Shell.ShellWindow"/> shows before the status screen exists: <see cref="ShowLoading"/> while the
/// workspace loads, <see cref="ShowFailed"/> when it didn't (the first-run welcome, or the load error). The words
/// and their colours are <see cref="StartupRenderer"/>'s, laid out where it puts them: the loading line at the
/// middle row, centred; the box centred, 84 columns at most, as tall as its lines.
/// </summary>
public sealed partial class StartupView : UserControl
{
    private readonly StackPanel _loading;
    private readonly TextBlock _loadingText;
    private readonly Controls.Pane _box;
    private readonly ItemsControl _lines;
    private WorkspaceLoad? _failed;
    private string? _source;
    private Size _laidOut;

    public StartupView()
    {
        AvaloniaXamlLoader.Load(this);
        _loading = this.FindControl<StackPanel>("Loading")!;
        _loadingText = this.FindControl<TextBlock>("LoadingText")!;
        _box = this.FindControl<Controls.Pane>("Box")!;
        _lines = this.FindControl<ItemsControl>("Lines")!;
        this.FindControl<ItemsControl>("Footer")!.ItemsSource = new[] { Line(StartupRenderer.Footer) };
        SizeChanged += (_, _) => Layout(force: true);
    }

    /// <summary>The loading screen, for <paramref name="source"/> (null: the repo chezmoi names).</summary>
    public void ShowLoading(string? source)
    {
        var changed = _failed is not null || _source != source;
        _failed = null;
        _source = source;
        Layout(changed);
    }

    /// <summary>The welcome screen when this is the first run, else the load error.</summary>
    public void ShowFailed(WorkspaceLoad load)
    {
        var changed = !ReferenceEquals(_failed, load);
        _failed = load;
        Layout(changed);
    }

    private void Layout(bool force)
    {
        var width = (int)Bounds.Width;
        var height = (int)Bounds.Height;
        if (width <= 0 || height <= 0 || (!force && _laidOut == Bounds.Size))
        {
            return;
        }

        _laidOut = Bounds.Size;
        _loading.IsVisible = _failed is null;
        _box.IsVisible = _failed is not null;
        if (_failed is not { } load)
        {
            var text = StartupRenderer.LoadingText(_source);
            _loadingText.Text = " " + text;
            var length = 2 + text.Length;   // the spinner, a space, the text
            _loading.Margin = new Thickness(Math.Max(0, (width - length) / 2), height / 2, 0, 0);
            return;
        }

        var boxWidth = StartupRenderer.BoxWidth(width);
        var (title, lines) = StartupRenderer.Content(load, boxWidth - 4);
        var boxHeight = Math.Min(lines.Count + 4, height - 2);
        _box.Title = title;
        _box.Width = boxWidth;
        _box.Height = boxHeight;
        _box.Margin = new Thickness((width - boxWidth) / 2, Math.Max(0, (height - boxHeight) / 2), 0, 0);
        _lines.ItemsSource = lines.Select(Line).ToList();
    }

    private static StartupLine Line(IEnumerable<Seg> segs) => new([.. segs.Select(s => new StartupSegment(s.Text, HcTheme.Brush(s.Fg)))]);
}
