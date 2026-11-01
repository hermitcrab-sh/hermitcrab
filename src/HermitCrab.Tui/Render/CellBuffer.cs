using System.Text;

namespace HermitCrab.Tui.Render;

/// <summary>One terminal cell: a character, and the theme tokens for its foreground and background. A null
/// background is the screen's own (<see cref="Tokens.Bg"/>).</summary>
public readonly record struct Cell(char Ch, string Fg, string? Bg);

/// <summary>A run of text in one color pair.</summary>
public readonly record struct Seg(string Text, string Fg, string? Bg = null);

/// <summary>A run of same-colored cells in one row, as the painter draws them.</summary>
public readonly record struct Span(int X, string Text, string Fg, string? Bg);

/// <summary>
/// The screen as cells, drawn by <see cref="ScreenRenderer"/> and painted by the Consolonia host. Colors are
/// theme token names, never values, so the renderer can't use a color the theme doesn't define, and tests read
/// both the text and the colors off the buffer without a terminal.
/// </summary>
public sealed class CellBuffer
{
    private readonly Cell[] _cells;

    public CellBuffer(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _cells = new Cell[Width * Height];
        Array.Fill(_cells, new Cell(' ', Tokens.Text, null));
    }

    public int Width { get; }

    public int Height { get; }

    public Cell this[int x, int y] => _cells[(y * Width) + x];

    /// <summary>Write <paramref name="text"/> from (<paramref name="x"/>, <paramref name="y"/>), cut at
    /// <paramref name="max"/> cells and at the buffer's edge. Returns the column after the last cell written.</summary>
    public int Text(int x, int y, string text, string fg, string? bg = null, int max = int.MaxValue)
    {
        if (y < 0 || y >= Height)
        {
            return x;
        }

        var end = (int)Math.Min((long)x + Math.Min(max, text.Length), Width);
        for (var i = 0; x + i < end; i++)
        {
            if (x + i >= 0)
            {
                _cells[(y * Width) + x + i] = new Cell(text[i], fg, bg);
            }
        }

        return Math.Max(x, end);
    }

    /// <summary>Write segments one after another, together cut at <paramref name="max"/> cells.</summary>
    public int Segs(int x, int y, IEnumerable<Seg> segs, int max = int.MaxValue)
    {
        var limit = (int)Math.Min((long)x + max, Width);
        foreach (var seg in segs)
        {
            if (x >= limit)
            {
                break;
            }

            x = Text(x, y, seg.Text, seg.Fg, seg.Bg, limit - x);
        }

        return x;
    }

    /// <summary>Paint a rectangle's background (and blank its text).</summary>
    public void Fill(int x, int y, int width, int height, string? bg, string fg = Tokens.Text)
    {
        for (var row = Math.Max(0, y); row < Math.Min(Height, y + height); row++)
        {
            for (var col = Math.Max(0, x); col < Math.Min(Width, x + width); col++)
            {
                _cells[(row * Width) + col] = new Cell(' ', fg, bg);
            }
        }
    }

    /// <summary>Recolor a row's background from <paramref name="x"/> for <paramref name="width"/> cells,
    /// keeping its text and foreground: a selected row.</summary>
    public void Shade(int x, int y, int width, string bg)
    {
        if (y < 0 || y >= Height)
        {
            return;
        }

        for (var col = Math.Max(0, x); col < Math.Min(Width, x + width); col++)
        {
            var cell = _cells[(y * Width) + col];
            _cells[(y * Width) + col] = cell with { Bg = bg };
        }
    }

    /// <summary>
    /// A pane: a single-line box with rounded corners and its title inset into the top border
    /// (<c>╭─ [3] Items · 147 ──── list board v ─╮</c>). The focused pane's border is the accent; the others are
    /// neutral-800 (design/README.md › Interactions › Focus).
    /// </summary>
    public void Frame(int x, int y, int width, int height, bool focused, IReadOnlyList<Seg> title, IReadOnlyList<Seg>? right = null, string? bg = null)
    {
        if (width < 4 || height < 2)
        {
            return;
        }

        var border = focused ? Tokens.Accent : Tokens.Neutral800;
        Fill(x, y, width, height, bg);
        Text(x, y, "╭" + new string('─', width - 2) + "╮", border, bg);
        Text(x, y + height - 1, "╰" + new string('─', width - 2) + "╯", border, bg);
        for (var row = y + 1; row < y + height - 1; row++)
        {
            Text(x, row, "│", border, bg);
            Text(x + width - 1, row, "│", border, bg);
        }

        // Right label first, so a long title is cut short rather than overwriting it.
        var rightWidth = right?.Sum(s => s.Text.Length) ?? 0;
        if (right is not null && rightWidth + 6 < width)
        {
            var at = x + width - 3 - rightWidth;
            Text(at - 1, y, " ", border, bg);
            Segs(at, y, right);
            Text(at + rightWidth, y, " ", border, bg);
        }

        if (title.Count > 0)
        {
            var room = width - 6 - (rightWidth > 0 ? rightWidth + 3 : 0);
            Text(x + 2, y, " ", border, bg);
            var end = Segs(x + 3, y, title.Select(s => s with { Bg = s.Bg ?? bg }), Math.Max(0, room));
            Text(end, y, " ", border, bg);
        }
    }

    /// <summary>The row's characters, trailing spaces kept.</summary>
    public string RowText(int y)
    {
        var sb = new StringBuilder(Width);
        for (var x = 0; x < Width; x++)
        {
            sb.Append(this[x, y].Ch);
        }

        return sb.ToString();
    }

    /// <summary>The whole screen as text, one line per row with trailing spaces trimmed.</summary>
    public string Dump() => string.Join('\n', Enumerable.Range(0, Height).Select(y => RowText(y).TrimEnd()));

    /// <summary>The row as runs of same-colored cells.</summary>
    public IReadOnlyList<Span> Spans(int y)
    {
        var spans = new List<Span>();
        var start = 0;
        var sb = new StringBuilder();
        for (var x = 0; x <= Width; x++)
        {
            if (x == Width || (x > start && (this[x, y].Fg != this[start, y].Fg || this[x, y].Bg != this[start, y].Bg)))
            {
                spans.Add(new Span(start, sb.ToString(), this[start, y].Fg, this[start, y].Bg));
                sb.Clear();
                start = x;
            }

            if (x < Width)
            {
                sb.Append(this[x, y].Ch);
            }
        }

        return spans;
    }

    /// <summary>Where <paramref name="text"/> first appears, as (column, row), or null.</summary>
    public (int X, int Y)? Find(string text)
    {
        for (var y = 0; y < Height; y++)
        {
            var at = RowText(y).IndexOf(text, StringComparison.Ordinal);
            if (at >= 0)
            {
                return (at, y);
            }
        }

        return null;
    }
}
