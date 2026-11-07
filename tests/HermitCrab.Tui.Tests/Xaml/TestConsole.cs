using System.Reflection;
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
    private ulong _timestamp;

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

    /// <summary>Forget the last frame, so a new window's first frame isn't confused with the last one's.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _screen = null;
        }
    }

    public override void StartInputLoop()
    {
    }

    public override void EndFrame(PixelBuffer screen)
    {
        base.EndFrame(screen);
        var grab = Screen.From(screen);
        lock (_gate)
        {
            _screen = grab;
        }
    }

    /// <summary>Resize as a terminal would: the new size, then Consolonia's resize event.</summary>
    public void Resize(ushort columns, ushort rows)
    {
        Size = new PixelBufferSize(columns, rows);
        // The event has no raiser a subclass can call; its backing field is the compiler's usual one.
        var field = typeof(ConsoleBase).GetField("m_Resized", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? typeof(ConsoleBase).GetField("Resized", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("ConsoleBase's Resized event field moved.");
        (field.GetValue(this) as Action)?.Invoke();
    }

    /// <summary>Press and release a key. Call on the UI thread.</summary>
    public void Press(Key key, char character = '\0', RawInputModifiers modifiers = RawInputModifiers.None)
    {
        RaiseKeyPress(key, character, modifiers, true, ++_timestamp);
        RaiseKeyPress(key, character, modifiers, false, ++_timestamp);
    }

    /// <summary>Click the left button at a cell, as a terminal with mouse reporting sends it. Call on the UI thread.</summary>
    public void Click(int x, int y)
    {
        RaiseMouseEvent(RawPointerEventType.LeftButtonDown, new Point(x, y), null, RawInputModifiers.LeftMouseButton);
        RaiseMouseEvent(RawPointerEventType.LeftButtonUp, new Point(x, y), null, RawInputModifiers.None);
    }

    /// <summary>Turn the mouse wheel over a cell: <paramref name="notches"/> up (positive) or down (negative), as a
    /// terminal with mouse reporting sends it. Call on the UI thread.</summary>
    public void Wheel(int x, int y, int notches) =>
        RaiseMouseEvent(RawPointerEventType.Wheel, new Point(x, y), new Vector(0, notches), RawInputModifiers.None);

    /// <summary>Type a printable character, as a terminal sends it.</summary>
    public void Type(char c) => Press(c is >= 'a' and <= 'z' ? Key.A + (c - 'a') : c is >= 'A' and <= 'Z' ? Key.A + (c - 'A') : Key.None, c,
        char.IsUpper(c) ? RawInputModifiers.Shift : RawInputModifiers.None);
}

/// <summary>One rendered frame: each row's text, and each cell's foreground and background colour.</summary>
internal sealed class Screen
{
    private readonly string[] _rows;
    private readonly Color[][] _fg;
    private readonly Color[][] _bg;

    private Screen(string[] rows, Color[][] fg, Color[][] bg)
    {
        _rows = rows;
        _fg = fg;
        _bg = bg;
    }

    public int Height => _rows.Length;

    /// <summary>The frame's width in cells.</summary>
    public int Width { get; private init; }

    /// <summary>A row as text. A double-width glyph is one character, as the terminal shows it.</summary>
    public string Row(int y) => _rows[y];

    public IEnumerable<string> Rows => _rows;

    public string Dump() => string.Join('\n', _rows.Select(r => r.TrimEnd()));

    /// <summary>Where <paramref name="text"/> first appears, as (column, row), or null.</summary>
    public (int X, int Y)? Find(string text)
    {
        for (var y = 0; y < _rows.Length; y++)
        {
            var at = _rows[y].IndexOf(text, StringComparison.Ordinal);
            if (at >= 0)
            {
                return (at, y);
            }
        }

        return null;
    }

    /// <summary>The foreground colour at a row's character index (as in <see cref="Row"/>).</summary>
    public Color Fg(int x, int y) => _fg[y][x];

    public Color Bg(int x, int y) => _bg[y][x];

    public static Screen From(PixelBuffer buffer)
    {
        var rows = new string[buffer.Height];
        var fg = new Color[buffer.Height][];
        var bg = new Color[buffer.Height][];
        for (ushort y = 0; y < buffer.Height; y++)
        {
            var text = new System.Text.StringBuilder(buffer.Width);
            var fgs = new List<Color>(buffer.Width);
            var bgs = new List<Color>(buffer.Width);
            for (ushort x = 0; x < buffer.Width;)
            {
                var pixel = buffer[x, y];
                if (pixel.Width == 0)
                {
                    x++;
                    continue;
                }

                var symbol = pixel.Foreground.Symbol;
                var glyph = symbol.NothingToDraw() ? " " : symbol.GetText();
                // A glyph asked for in text form (☑ + U+FE0E) reads as the glyph alone.
                glyph = glyph.Replace("︎", "", StringComparison.Ordinal);
                foreach (var _ in glyph)
                {
                    fgs.Add(pixel.Foreground.Color);
                    bgs.Add(pixel.EffectiveBackgroundColor);
                }

                text.Append(glyph);
                x += pixel.Width;
            }

            rows[y] = text.ToString();
            fg[y] = [.. fgs];
            bg[y] = [.. bgs];
        }

        return new Screen(rows, fg, bg) { Width = buffer.Width };
    }
}
