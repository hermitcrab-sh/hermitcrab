using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using HermitCrab.Tui.Render;

namespace HermitCrab.Tui.Host;

/// <summary>
/// Paints a <see cref="CellBuffer"/>: one row of text blocks per screen row, one block per run of same-colored
/// cells. A row is rebuilt only when its runs changed since the last paint, so redrawing ten times a second costs
/// next to nothing when the screen is still.
///
/// <para>Colors are looked up by token in the application's resources, where Avalloy's
/// <c>ResourceCascade</c> put the theme preset; a token missing from the theme throws rather than drawing a
/// default color nobody chose.</para>
/// </summary>
internal sealed class CellSurface : Decorator
{
    private readonly StackPanel _rows = new() { Orientation = Orientation.Vertical };
    private readonly List<string> _painted = [];
    private readonly Dictionary<string, IBrush> _brushes = [];

    public CellSurface() => Child = _rows;

    public void Paint(CellBuffer buffer)
    {
        while (_rows.Children.Count < buffer.Height)
        {
            _rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Height = 1 });
            _painted.Add("");
        }

        while (_rows.Children.Count > buffer.Height)
        {
            _rows.Children.RemoveAt(_rows.Children.Count - 1);
            _painted.RemoveAt(_painted.Count - 1);
        }

        for (var y = 0; y < buffer.Height; y++)
        {
            var spans = buffer.Spans(y);
            var signature = string.Join('\u0001', spans.Select(s => $"{s.Fg}\u0002{s.Bg}\u0002{s.Text}"));
            if (signature == _painted[y])
            {
                continue;
            }

            _painted[y] = signature;
            var row = (StackPanel)_rows.Children[y];
            row.Children.Clear();
            foreach (var span in spans)
            {
                var block = new TextBlock { Text = TextPresentation(span.Text), Foreground = Brush(span.Fg) };
                if (span.Bg is { } bg)
                {
                    block.Background = Brush(bg);
                }

                row.Children.Add(block);
            }
        }
    }

    /// <summary>Forget cached brushes and repaint everything: the theme changed.</summary>
    public void Reset()
    {
        _brushes.Clear();
        for (var i = 0; i < _painted.Count; i++)
        {
            _painted[i] = "";
        }
    }

    /// <summary>
    /// Consolonia treats ☑ (U+2611) as an emoji, two cells wide, but the renderer gives every character one cell,
    /// so the rest of its row would move one column right. U+FE0E asks for the one-cell text form.
    /// </summary>
    private static string TextPresentation(string text) => text.Contains('☑') ? text.Replace("☑", "☑\uFE0E") : text;

    private IBrush Brush(string token)
    {
        if (!_brushes.TryGetValue(token, out var brush))
        {
            brush = Application.Current!.Resources.TryGetResource(token, null, out var value) && value is IBrush found
                ? found
                : throw new InvalidOperationException($"The theme has no color for token {token}.");
            _brushes[token] = brush;
        }

        return brush;
    }
}
