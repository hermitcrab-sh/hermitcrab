using Avalonia.Controls;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// Spike, developer-only: runs one command in a pseudo-terminal in a pane over the body, and takes every
/// key while it runs, so a password prompt is answered there. Once the command has exited it says how, and ↵ or esc
/// closes it. ⇧PgUp and ⇧PgDn scroll back through its output, as the mouse wheel does.
/// </summary>
public sealed partial class DevTerminalPane : UserControl
{
    private PtySession? _session;

    public DevTerminalPane()
    {
        InitializeComponent();
    }

    /// <summary>The pane closed; the window puts focus back.</summary>
    public event Action? Closed;

    /// <summary>Start <paramref name="app"/> with <paramref name="args"/>, titled <paramref name="title"/>.</summary>
    public async Task RunAsync(string title, string app, IReadOnlyList<string> args)
    {
        Close();
        IsVisible = true;
        Frame.Title = title;
        State.Text = "starting…";
        // Laid out at its full size first, so the pty starts at the size it will be shown at.
        UpdateLayout();
        var (cols, rows) = Surface.Cells;
        try
        {
            var session = await PtySession.StartAsync(app, args, cols > 0 ? cols : 80, rows > 0 ? rows : 24);
            _session = session;
            session.Exited += code =>
            {
                State.Text = $"exited {code} · ↵ or esc closes";
                State.Foreground = TerminalColors.Brush(code == 0 ? Tokens.OkFg : Tokens.MissingFg);
            };
            State.Text = "running · keys go to the command";
            State.ClearValue(TextBlock.ForegroundProperty);
            Surface.Session = session;
        }
        catch (Exception ex)
        {
            State.Text = $"couldn't start: {ex.Message} · esc closes";
            State.Foreground = TerminalColors.Brush(Tokens.MissingFg);
            _failedToStart = true;
        }
    }

    private bool _failedToStart;

    /// <summary>Take one key: to the command while it runs, else ↵ or esc closes.</summary>
    public void Key(KeyPress key)
    {
        if (key is { Shift: true, Key: KeyName.PageUp or KeyName.PageDown })
        {
            var page = Math.Max(1, Surface.Cells.Rows - 1);
            Surface.Scroll(key.Key == KeyName.PageUp ? -page : page);
            return;
        }

        if (_session is null && !_failedToStart)
        {
            return;   // still starting
        }

        if (_session is { ExitCode: null } running)
        {
            running.Terminal.ScrollToBottom();
            running.Send(TerminalKeys.Encode(running.Terminal, key));
            return;
        }

        if (key.Key is KeyName.Enter or KeyName.Escape || key.Char == 'q')
        {
            Close();
            Closed?.Invoke();
        }
    }

    /// <summary>Pasted text, to the command while it runs: XTerm.NET brackets it when the command asked for bracketed
    /// paste, as a terminal does.</summary>
    public void Paste(string text)
    {
        if (_session is { ExitCode: null } running)
        {
            running.Terminal.ScrollToBottom();
            running.Terminal.Paste(text);
        }
    }

    /// <summary>Hide the pane, killing the command if it still runs.</summary>
    public void Close()
    {
        if (_session is { } session)
        {
            Surface.Session = null;
            session.Dispose();
            _session = null;
        }

        _failedToStart = false;
        IsVisible = false;
    }

    /// <summary>Whether the pane has the keys: it's on screen (starting, running, exited, or saying it couldn't start).</summary>
    public bool WantsKeys => IsVisible;
}
