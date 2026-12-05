using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// Draws a <see cref="PtySession"/>'s screen: XTerm.NET's buffer, one cell per console cell, with its colours as theme
/// tokens (<see cref="TerminalColors"/>), the cursor as a cell in reverse, and the scrollback under the mouse wheel.
/// Its size is the pty's: a resize resizes the emulator and the pty, so the command gets SIGWINCH.
///
/// <para>Text goes through <see cref="FormattedText"/>, one run per stretch of cells with the same colours, which is
/// the path Consolonia's own <c>TextBlock</c> takes. Iciclecreek's control draws glyph runs of its own, which
/// Consolonia doesn't show.</para>
/// </summary>
internal sealed class TerminalSurface : Control
{
    private PtySession? _session;

    public TerminalSurface()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => FitSession();
    }

    /// <summary>The session shown, or null for an empty pane.</summary>
    public PtySession? Session
    {
        get => _session;
        set
        {
            if (_session is { } old)
            {
                old.Changed -= InvalidateVisual;
            }

            _session = value;
            if (value is not null)
            {
                value.Changed += InvalidateVisual;
                FitSession();
            }

            InvalidateVisual();
        }
    }

    /// <summary>The size the pty should be: the cells this control has.</summary>
    public (int Cols, int Rows) Cells => ((int)Bounds.Width, (int)Bounds.Height);

    private void FitSession()
    {
        if (_session is { } session && Cells is { Cols: > 0, Rows: > 0 } cells)
        {
            session.Resize(cells.Cols, cells.Rows);
        }
    }

    /// <summary>Scroll the view through the scrollback by <paramref name="lines"/> (negative is back).</summary>
    public void Scroll(int lines)
    {
        _session?.Terminal.ScrollLines(lines);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        Scroll(e.Delta.Y > 0 ? -3 : 3);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(TerminalColors.Brush(Tokens.Bg), new Rect(Bounds.Size));
        if (_session is not { } session)
        {
            return;
        }

        var terminal = session.Terminal;
        var buffer = terminal.Buffer;
        var typeface = new Typeface(TextElement.GetFontFamily(this));
        var size = TextElement.GetFontSize(this);
        var rows = Math.Min(terminal.Rows, (int)Bounds.Height);
        var run = new StringBuilder();
        for (var y = 0; y < rows; y++)
        {
            if (buffer.GetLine(buffer.ViewportY + y) is not { } line)
            {
                continue;
            }

            var cols = Math.Min(line.Length, (int)Bounds.Width);
            var start = 0;
            (string Fg, string? Bg) colours = default;
            run.Clear();
            for (var x = 0; x <= cols; x++)
            {
                var cell = x < cols ? line[x] : default;
                if (x < cols && cell.Width == 0)
                {
                    continue;   // the second half of a wide character, drawn with its first
                }

                var these = x < cols ? TerminalColors.Of(cell.Attributes) : default;
                if (x == cols || (run.Length > 0 && these != colours))
                {
                    Draw(context, run.ToString(), start, y, colours, typeface, size, x - start);
                    run.Clear();
                    start = x;
                }

                if (x < cols)
                {
                    colours = these;
                    run.Append(cell.Content is { Length: > 0 } content && !cell.Attributes.IsInvisible() ? content : " ");
                }
            }
        }

        // The cursor: the cell under it in reverse, while the program shows it and the view is at the live screen.
        if (session.ExitCode is null && terminal.CursorVisible && buffer.ViewportY == buffer.YBase
            && buffer.X < (int)Bounds.Width && buffer.Y < rows && buffer.GetLine(buffer.YBase + buffer.Y) is { } cursorLine)
        {
            var cell = buffer.X < cursorLine.Length ? cursorLine[buffer.X] : default;
            var text = cell.Content is { Length: > 0 } c ? c : " ";
            var colours = TerminalColors.Of(cell.Attributes);
            Draw(context, text, buffer.X, buffer.Y, (colours.Bg ?? Tokens.Bg, colours.Fg), typeface, size, 1);
        }
    }

    private static void Draw(DrawingContext context, string text, int x, int y, (string Fg, string? Bg) colours,
        Typeface typeface, double size, int cells)
    {
        if (colours.Bg is { } bg)
        {
            context.FillRectangle(TerminalColors.Brush(bg), new Rect(x, y, cells, 1));
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size,
            TerminalColors.Brush(colours.Fg ?? Tokens.Text));
        context.DrawText(formatted, new Point(x, y));
    }
}
