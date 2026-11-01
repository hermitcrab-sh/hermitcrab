using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Render;

/// <summary>
/// Draws the whole TUI into a <see cref="CellBuffer"/> from the shell's state and the terminal's size: design
/// direction 2a (design/README.md), wide at 120 columns and up, narrow below, compact under 60.
///
/// <para>It's pure apart from the scroll positions it keeps between frames, so a test can render any state at
/// any size and read the screen back. The Consolonia host only paints what this returns.</para>
/// </summary>
public sealed partial class ScreenRenderer
{
    /// <summary>Braille spinner frames for a row whose check or fix is running.</summary>
    public const string Spinner = "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏";

    public const int LeftWidth = 30;
    /// <summary>The detail column's width: the design's 48 when there's room, down to 36 so the list keeps about
    /// 50 columns at the 120-column breakpoint.</summary>
    public const int RightWidth = 48;
    public const int MinRightWidth = 36;
    public const int MinCentreWidth = 50;

    internal static int RightWidthFor(int columns) =>
        Math.Clamp(columns - LeftWidth - 2 - MinCentreWidth, MinRightWidth, RightWidth);
    public const int NarrowDetailHeight = 9;

    // The first list row on screen, kept between frames so the list scrolls only when the selection leaves it.
    private int _listTop;

    /// <param name="shell">What to draw.</param>
    /// <param name="width">Terminal columns.</param>
    /// <param name="height">Terminal rows.</param>
    /// <param name="tick">Advances the spinner; the host bumps it about ten times a second while anything runs.</param>
    public CellBuffer Render(ShellViewModel shell, int width, int height, int tick = 0)
    {
        var screen = new CellBuffer(width, height);
        var status = shell.Status;
        var body = new Box(0, 1, width, height - 3);

        var board = shell.Board && shell.View == ShellView.Status && shell.Layout != LayoutMode.Compact;
        if (board)
        {
            BoardHeader(screen, shell);
        }
        else
        {
            TabBar(screen, shell, width);
        }

        if (shell.View == ShellView.Log)
        {
            LogView(screen, status, shell, body);
        }
        else if (shell.View == ShellView.Settings)
        {
            SettingsView(screen, shell, body with { Y = 2, Height = height - 4 });
        }
        else if (board)
        {
            BoardBody(screen, shell, body with { Y = 2, Height = height - 4 });
        }
        else if (shell.Layout == LayoutMode.Wide)
        {
            WideBody(screen, shell, body with { Y = 2, Height = height - 4 }, tick);
        }
        else
        {
            NarrowBody(screen, shell, body, tick);
        }

        CommandRow(screen, shell, height - 2);
        StatusBar(screen, shell, height - 1, tick);

        switch (shell.Overlay)
        {
            case Overlay.CommandLine:
                Completions(screen, shell, height - 2);
                break;
            case Overlay.Palette:
                PaletteOverlay(screen, shell);
                break;
            case Overlay.Confirm:
                ConfirmOverlay(screen, status);
                break;
            case Overlay.Help:
                HelpOverlay(screen, shell);
                break;
            case Overlay.Detail:
                DetailOverlay(screen, shell, body);
                break;
        }

        return screen;
    }

    /// <summary>A rectangle of cells.</summary>
    private readonly record struct Box(int X, int Y, int Width, int Height)
    {
        public int Right => X + Width;

        public int Bottom => Y + Height;

        /// <summary>The inside of a frame drawn on this box.</summary>
        public Box Inner => new(X + 1, Y + 1, Math.Max(0, Width - 2), Math.Max(0, Height - 2));
    }

    // ── Tab bar ──────────────────────────────────────────────────────────────────────────────────────────

    private static void TabBar(CellBuffer screen, ShellViewModel shell, int width)
    {
        var status = shell.Status;
        var wide = shell.Layout == LayoutMode.Wide;
        var host = wide ? status.Host : Short(status.Host);
        var tab = new List<Seg>
        {
            new($" {host} ", Tokens.Accent100, Tokens.Accent900),
        };
        if (wide)
        {
            tab.Add(new Seg(status.Mode == "SSH" ? "ssh " : "local ", Tokens.Accent300, Tokens.Accent900));
        }

        tab.AddRange(Badges(status).Select(b => b with { Bg = Tokens.Accent900 }));
        var x = screen.Segs(0, 0, tab);
        if (wide)
        {
            screen.Text(x + 2, 0, "+ host", Tokens.Neutral700);
        }

        // The view tabs. Spec and Settings aren't built yet, so they're drawn dimmer than a tab you can open.
        List<Seg> views = wide
            ?
            [
                new("Status", shell.View == ShellView.Status ? Tokens.Accent200 : Tokens.Neutral500),
                new("  Spec", Tokens.Neutral700),
                new("  Log", shell.View == ShellView.Log ? Tokens.Accent200 : Tokens.Neutral500),
                new("  Settings ", shell.View == ShellView.Settings ? Tokens.Accent200 : shell.Settings is null ? Tokens.Neutral700 : Tokens.Neutral500),
            ]
            : [new(shell.View switch { ShellView.Log => "Log ", ShellView.Settings => "Settings ", _ => "Status " }, Tokens.Neutral500)];
        var viewsWidth = views.Sum(s => s.Text.Length);
        if (viewsWidth < width - x - 4)
        {
            screen.Segs(width - viewsWidth, 0, views);
        }
    }

    /// <summary>The tab's counts: non-zero drifted and missing, or a green ✓ when nothing needs fixing.</summary>
    private static IEnumerable<Seg> Badges(StatusViewModel status)
    {
        var drifted = status.CountOf(DisplayGroup.Drifted);
        var missing = status.CountOf(DisplayGroup.Missing);
        if (drifted > 0)
        {
            yield return new Seg($"~{drifted} ", Tokens.DriftedFg);
        }

        if (missing > 0)
        {
            yield return new Seg($"✗{missing} ", Tokens.MissingFg);
        }

        if (drifted == 0 && missing == 0 && status.Items.Any(i => i.Result is not null))
        {
            yield return new Seg("✓ ", Tokens.OkFg);
        }
    }

    private static string Short(string host) => host.Split('.', '-')[0] is { Length: > 0 } first && first.Length < host.Length ? first : host;

    // ── Command line and status bar ──────────────────────────────────────────────────────────────────────

    private static void CommandRow(CellBuffer screen, ShellViewModel shell, int y)
    {
        if (shell.Overlay == Overlay.CommandLine)
        {
            var line = shell.CommandLine;
            var x = screen.Text(0, y, ":", Tokens.Accent);
            x = screen.Text(x, y, line.Text, Tokens.Neutral200);
            screen.Text(x, y, " ", Tokens.Bg, Tokens.Accent300);   // the block cursor
            screen.Text(x + 1, y, line.Ghost, Tokens.Neutral700);
            return;
        }

        if (shell.Overlay == Overlay.Filter)
        {
            var x = screen.Text(0, y, "/ ", Tokens.Accent);
            x = screen.Text(x, y, shell.FilterText, Tokens.Neutral200);
            screen.Text(x, y, " ", Tokens.Bg, Tokens.Accent300);
            if (shell.FilterText.Length == 0)
            {
                screen.Text(x + 2, y, "text, state:drifted, kind:dotfile, backend:brew; -word excludes · ↵ keep · esc clear", Tokens.Neutral700);
            }

            return;
        }

        if (shell.Status.Message is { Length: > 0 } message)
        {
            screen.Text(1, y, message, Tokens.Neutral400, max: screen.Width - 2);
        }
    }

    private static void StatusBar(CellBuffer screen, ShellViewModel shell, int y, int tick)
    {
        var status = shell.Status;
        screen.Fill(0, y, screen.Width, 1, Tokens.Surface);
        var ssh = status.Mode == "SSH";
        var x = shell.View == ShellView.Settings
            ? screen.Text(0, y, " SETTINGS ", Tokens.Accent100, Tokens.Accent800)
            : screen.Text(0, y, $" {status.Mode} ", ssh ? Tokens.SshFg : Tokens.LocalFg, ssh ? Tokens.SshBg : Tokens.LocalBg);

        var wide = shell.Layout == LayoutMode.Wide;
        var left = new List<Seg> { new($"  {status.Host}", Tokens.Neutral400, Tokens.Surface) };
        if (shell.View == ShellView.Settings)
        {
            left = [new("  saved as you go", Tokens.Neutral400, Tokens.Surface)];
            wide = false;
        }
        if (wide)
        {
            left.Add(new Seg($" · {status.OsName}", Tokens.Neutral400, Tokens.Surface));
            var checkedText = status.IsChecking ? $"{Spinner[tick % Spinner.Length]} checking…" : status.CheckedAgo;
            left.Add(new Seg($"   {(status.Revision is { } rev ? rev + " · " : "")}{checkedText}", Tokens.Neutral600, Tokens.Surface));
        }
        else if (status.IsChecking)
        {
            left.Add(new Seg($"  {Spinner[tick % Spinner.Length]} checking…", Tokens.Neutral600, Tokens.Surface));
        }

        x = screen.Segs(x, y, left);

        // Key hints, right-aligned; the ones that don't fit are dropped from the left end of the list's tail.
        var hints = shell.Hints(shell.Layout).ToList();
        var separator = shell.Layout == LayoutMode.Wide && !shell.Board && shell.View != ShellView.Settings ? "  " : " · ";
        while (hints.Count > 0)
        {
            var segs = new List<Seg>();
            for (var i =0; i < hints.Count; i++)
            {
                if (i > 0)
                {
                    segs.Add(new Seg(separator, Tokens.Neutral600, Tokens.Surface));
                }

                segs.Add(new Seg(hints[i].Key, Tokens.Accent200, Tokens.Surface));
                segs.Add(new Seg(" " + hints[i].Label, Tokens.Neutral400, Tokens.Surface));
            }

            segs.Add(new Seg(" ", Tokens.Neutral400, Tokens.Surface));
            var w = segs.Sum(s => s.Text.Length);
            if (screen.Width - w > x + 2)
            {
                screen.Segs(screen.Width - w, y, segs);
                return;
            }

            hints.RemoveAt(hints.Count - 1);
        }
    }

    // ── Text helpers ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Cut <paramref name="text"/> to <paramref name="width"/> cells, ending in … when cut.</summary>
    internal static string Fit(string text, int width) =>
        width <= 0 ? "" : text.Length <= width ? text : width == 1 ? "…" : text[..(width - 1)] + "…";

    /// <summary>Word-wrap to <paramref name="width"/>; a word longer than a line is broken.</summary>
    internal static IReadOnlyList<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        if (width <= 0)
        {
            return lines;
        }

        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var w = word;
                while (w.Length > width)
                {
                    if (line.Length > 0)
                    {
                        lines.Add(line);
                        line = "";
                    }

                    lines.Add(w[..width]);
                    w = w[width..];
                }

                if (line.Length == 0)
                {
                    line = w;
                }
                else if (line.Length + 1 + w.Length <= width)
                {
                    line += " " + w;
                }
                else
                {
                    lines.Add(line);
                    line = w;
                }
            }

            lines.Add(line);
        }

        return lines;
    }
}
