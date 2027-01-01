using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Consolonia.Core.Drawing.PixelBufferImplementation;
using Consolonia.Core.Dummy;
using Consolonia.Core.Infrastructure;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// A Consolonia console with no terminal behind it: Consolonia lays out and renders into it exactly as it would a
/// real one, and it keeps each finished frame (<see cref="Screen"/>) so a test can read the cells back — text and
/// colours. Keys pressed here go through Consolonia's own input path to the window, as a terminal's would.
/// </summary>
internal sealed class TestConsole(ushort width, ushort height) : ConsoleBase(new DummyConsoleOutput(width, height))
{
    private readonly Lock _gate = new();
    private Screen? _screen;
    private long _frameVersion;
    private TaskCompletionSource _nextFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ulong _timestamp;

    /// <summary>Raised on the render thread each time Consolonia finishes a frame.</summary>
    public event Action<Screen>? FrameRendered;

    /// <summary>The last frame Consolonia finished, or null before the first.</summary>
    public Screen? Latest
    {
        get
        {
            lock (_gate)
            {
                return _screen;
            }
        }
    }

    /// <summary>The last frame Consolonia finished alongside its monotonic frame version.</summary>
    public (Screen? Screen, long Version) LatestWithVersion
    {
        get
        {
            lock (_gate)
            {
                return (_screen, _frameVersion);
            }
        }
    }

    /// <summary>Completes as soon as a frame newer than <paramref name="version"/> finishes rendering.</summary>
    public Task WaitForFrameAfterAsync(long version, CancellationToken ct)
    {
        Task waiter;
        lock (_gate)
        {
            if (_frameVersion != version)
            {
                return Task.CompletedTask;
            }

            waiter = _nextFrame.Task;
        }

        return waiter.WaitAsync(ct);
    }

    /// <summary>Forget the last frame, so a new window's first frame isn't confused with the last one's.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _screen = null;
            _frameVersion++;
        }
    }

    public override void StartInputLoop()
    {
    }

    /// <summary>Consolonia ends each frame here with every cell as the terminal should now show it.</summary>
    public override void EndUpdate(PixelBuffer screen)
    {
        base.EndUpdate(screen);
        var grab = Screen.From(screen);
        TaskCompletionSource completed;
        lock (_gate)
        {
            _screen = grab;
            _frameVersion++;
            completed = _nextFrame;
            _nextFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        completed.TrySetResult();
        FrameRendered?.Invoke(grab);
    }

    /// <summary>Resize as a terminal would. Consolonia's <c>Size</c> raises its resize event, and only when the size
    /// changes: each one swaps in a blank buffer that only dirty regions repaint, so one more, or one for the same
    /// size, would leave later frames partly blank (docs/consolonia-findings.md, finding 5).</summary>
    public void Resize(ushort columns, ushort rows) => Size = new PixelBufferSize(columns, rows);

    /// <summary>Press and release a key. Call on the UI thread.</summary>
    public void Press(Key key, char character = '\0', RawInputModifiers modifiers = RawInputModifiers.None)
    {
        RaiseKeyPress(key, character, modifiers, true, ++_timestamp);
        RaiseKeyPress(key, character, modifiers, false, ++_timestamp);
    }

    /// <summary>Paste text: one text input with no keys behind it, as Consolonia raises a paste. Call on the UI thread.</summary>
    public void Paste(string text) => RaiseTextInput(text, ++_timestamp);

    /// <summary>Click the left button at a cell, as a terminal with mouse reporting sends it. Call on the UI thread.</summary>
    public void Click(int x, int y)
    {
        RaiseMouseEvent(RawPointerEventType.LeftButtonDown, new Point(x, y), null, RawInputModifiers.LeftMouseButton);
        RaiseMouseEvent(RawPointerEventType.LeftButtonUp, new Point(x, y), null, RawInputModifiers.None);
    }

    /// <summary>Press the left button at a cell and hold it, as the start of a drag. Call on the UI thread.</summary>
    public void Down(int x, int y) =>
        RaiseMouseEvent(RawPointerEventType.LeftButtonDown, new Point(x, y), null, RawInputModifiers.LeftMouseButton);

    /// <summary>Move the mouse to a cell with the left button held, as a drag does. Call on the UI thread.</summary>
    public void Drag(int x, int y) =>
        RaiseMouseEvent(RawPointerEventType.Move, new Point(x, y), null, RawInputModifiers.LeftMouseButton);

    /// <summary>Let the left button go at a cell, the end of a drag. Call on the UI thread.</summary>
    public void Up(int x, int y) =>
        RaiseMouseEvent(RawPointerEventType.LeftButtonUp, new Point(x, y), null, RawInputModifiers.None);

    /// <summary>Turn the mouse wheel over a cell: <paramref name="notches"/> up (positive) or down (negative), as a
    /// terminal with mouse reporting sends it. Call on the UI thread.</summary>
    public void Wheel(int x, int y, int notches) =>
        RaiseMouseEvent(RawPointerEventType.Wheel, new Point(x, y), new Vector(0, notches), RawInputModifiers.None);

    /// <summary>Type a printable character, as a terminal sends it.</summary>
    public void Type(char c) => Press(c is >= 'a' and <= 'z' ? Key.A + (c - 'a') : c is >= 'A' and <= 'Z' ? Key.A + (c - 'A') : Key.None, c,
        char.IsUpper(c) ? RawInputModifiers.Shift : RawInputModifiers.None);
}

/// <summary>
/// One rendered frame: each cell's text (its glyph, combining marks and all), foreground and background colour, all
/// indexed by terminal cell. <see cref="Row"/> is one character per cell, for reading a column: a glyph two cells
/// wide whose text is one character (中) is followed by <see cref="Continuation"/>, one that is a surrogate pair
/// (🐚) takes its two characters, and a letter with a combining mark (e + U+0301) is its letter. <see cref="Find"/>,
/// <see cref="Rows"/> and <see cref="Dump"/> read every cell's whole glyph, as the terminal shows it, and
/// <see cref="Find"/> still answers in cell columns.
/// </summary>
internal sealed class Screen
{
    /// <summary>Stands in a row for the second cell of a wide glyph whose text is one character.</summary>
    public const char Continuation = '\uFFFF';

    private readonly string[] _cells;
    private readonly string[] _shown;
    private readonly int[]?[] _columns;
    private readonly Color[][] _fg;
    private readonly Color[][] _bg;

    private Screen(string[] cells, string[] shown, int[]?[] columns, Color[][] fg, Color[][] bg)
    {
        _cells = cells;
        _shown = shown;
        _columns = columns;
        _fg = fg;
        _bg = bg;
    }

    public int Height => _cells.Length;

    /// <summary>The frame's width in cells.</summary>
    public int Width { get; private init; }

    /// <summary>A row, one character per cell: <c>Row(y)[x]</c> is cell x, and a wide glyph's second cell is
    /// <see cref="Continuation"/> (or its low surrogate).</summary>
    public string Row(int y) => _cells[y];

    /// <summary>Each row's text as the terminal shows it, for searching.</summary>
    public IEnumerable<string> Rows => _shown;

    public string Dump() => string.Join('\n', _shown.Select(r => r.TrimEnd()));

    /// <summary>Where <paramref name="text"/> first appears, as (cell column, row), or null.</summary>
    public (int X, int Y)? Find(string text)
    {
        for (var y = 0; y < _cells.Length; y++)
        {
            if (FindIn(y, text) is { } x)
            {
                return (x, y);
            }
        }

        return null;
    }

    /// <summary>The cell column where <paramref name="text"/> first starts in row <paramref name="y"/> at or after
    /// cell <paramref name="from"/>, or null.</summary>
    public int? FindIn(int y, string text, int from = 0)
    {
        var shown = _shown[y];
        var cols = _columns[y];
        if (cols is null)
        {
            if (from >= shown.Length)
            {
                return null;
            }

            var index = shown.IndexOf(text, from, StringComparison.Ordinal);
            return index >= 0 ? index : null;
        }

        var startChar = 0;
        while (startChar < cols.Length && cols[startChar] < from)
        {
            startChar++;
        }

        if (startChar >= shown.Length)
        {
            return null;
        }

        var at = shown.IndexOf(text, startChar, StringComparison.Ordinal);
        return at >= 0 ? cols[at] : null;
    }

    /// <summary>The foreground colour of cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public Color Fg(int x, int y) => _fg[y][x];

    /// <summary>The background colour of cell (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public Color Bg(int x, int y) => _bg[y][x];

    public static Screen From(PixelBuffer buffer)
    {
        var height = buffer.Height;
        var width = buffer.Width;
        var rows = new string[height];
        var shownRows = new string[height];
        var rowColumns = new int[]?[height];
        var fg = new Color[height][];
        var bg = new Color[height][];
        var cellChars = new char[width];
        var shown = new System.Text.StringBuilder(width);
        var cols = new List<int>(width);

        for (ushort y = 0; y < height; y++)
        {
            Array.Fill(cellChars, ' ');
            shown.Clear();
            cols.Clear();
            var simple = true;
            var fgs = new Color[width];
            var bgs = new Color[width];
            for (ushort x = 0; x < width;)
            {
                var pixel = buffer[x, y];
                if (pixel.Width == 0)
                {
                    // Covered by the wide glyph before it, which already filled this cell.
                    x++;
                    continue;
                }

                var symbol = pixel.Foreground.Symbol;
                var cellWidth = Math.Min((int)pixel.Width, width - x);
                if (symbol.IsEmpty)
                {
                    cellChars[x] = ' ';
                    shown.Append(' ');
                    cols.Add(x);
                    for (var i = 1; i < cellWidth; i++)
                    {
                        cellChars[x + i] = Continuation;
                        simple = false;
                    }
                }
                else
                {
                    var glyph = symbol.GetText();
                    // A glyph with a presentation selector (☑ + U+FE0E for text, 🐚 + U+FE0F for emoji, which Consolonia
                    // appends) reads as the glyph alone.
                    if (glyph.IndexOf('\uFE0E') >= 0)
                    {
                        glyph = glyph.Replace("\uFE0E", "", StringComparison.Ordinal);
                    }

                    if (glyph.IndexOf('\uFE0F') >= 0)
                    {
                        glyph = glyph.Replace("\uFE0F", "", StringComparison.Ordinal);
                    }

                    if (cellWidth == 1 && glyph.Length == 1)
                    {
                        cellChars[x] = glyph[0];
                        shown.Append(glyph[0]);
                        cols.Add(x);
                    }
                    else
                    {
                        simple = false;
                        for (var i = 0; i < cellWidth; i++)
                        {
                            cellChars[x + i] = i < glyph.Length ? glyph[i] : Continuation;
                        }

                        shown.Append(glyph);
                        for (var i = 0; i < glyph.Length; i++)
                        {
                            cols.Add(x);
                        }
                    }
                }

                var fgColor = pixel.Foreground.Color;
                var bgColor = pixel.EffectiveBackgroundColor;
                for (var i = 0; i < cellWidth; i++)
                {
                    fgs[x + i] = fgColor;
                    bgs[x + i] = bgColor;
                }

                x += pixel.Width;
            }

            rows[y] = new string(cellChars);
            shownRows[y] = simple ? rows[y] : shown.ToString();
            rowColumns[y] = simple ? null : [.. cols];
            fg[y] = fgs;
            bg[y] = bgs;
        }

        return new Screen(rows, shownRows, rowColumns, fg, bg) { Width = width };
    }
}
