using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Render;

public sealed partial class ScreenRenderer
{
    // ── Command line completions (screenshot 01) ─────────────────────────────────────────────────────────

    /// <summary>The autocomplete popup, anchored above the command line where the word being typed starts.</summary>
    private static void Completions(CellBuffer screen, ShellViewModel shell, int commandRow)
    {
        var line = shell.CommandLine;
        var completions = line.Completions;
        if (completions.Count == 0)
        {
            return;
        }

        const int maxRows = 8;
        var first = Math.Clamp(line.SelectedIndex - maxRows + 1, 0, Math.Max(0, completions.Count - maxRows));
        var rows = Math.Min(maxRows, completions.Count);
        var width = Math.Min(60, screen.Width - 2);
        var height = rows + 3;
        var x = Math.Clamp(1 + line.Text.Length - line.CurrentWord.Length - 1, 0, screen.Width - width);
        var y = Math.Max(1, commandRow - height);
        screen.Frame(x, y, width, height, false, [], bg: Tokens.Surface);
        Recolor(screen, x, y, width, height, Tokens.Neutral700);

        for (var i = 0; i < rows; i++)
        {
            var completion = completions[first + i];
            var row = y + 1 + i;
            var selected = first + i == line.SelectedIndex;
            var bg = selected ? Tokens.Accent900 : Tokens.Surface;
            screen.Fill(x + 1, row, width - 2, 1, bg);

            var meta = new List<Seg> { new(completion.Meta, Tokens.Neutral500, bg) };
            if (completion.Group is { } group and not DisplayGroup.Ok)
            {
                meta.Add(new Seg($" · {group.Glyph()}", Tokens.Fg(group), bg));
            }

            var metaWidth = meta.Sum(m => m.Text.Length);
            screen.Segs(x + width - 2 - metaWidth, row, meta);
            Highlighted(screen, x + 2, row, Fit(completion.Text, width - metaWidth - 6), line.CurrentWord, selected ? Tokens.Accent100 : Tokens.Neutral200, bg);
        }

        screen.Fill(x + 1, y + height - 2, width - 2, 1, Tokens.Surface);
        screen.Text(x + 2, y + height - 2, Fit("⇥ complete · ↑↓ choose · ^p for all commands", width - 4), Tokens.Neutral600, Tokens.Surface);
    }

    // ── ^p palette (screenshot 03) ───────────────────────────────────────────────────────────────────────

    private static void PaletteOverlay(CellBuffer screen, ShellViewModel shell)
    {
        if (shell.Palette is not { } palette)
        {
            return;
        }

        var width = Math.Min(66, screen.Width - 4);
        var rows = Math.Clamp(palette.Results.Count, 1, Math.Max(1, screen.Height - 12));
        var height = rows + 5;
        var x = (screen.Width - width) / 2;
        const int y = 2;
        screen.Frame(x, y, width, height, true, [], bg: Tokens.Surface);

        var inner = new Box(x + 1, y + 1, width - 2, height - 2);
        var count = $"{palette.Results.Count} of {shell.Commands.Count - 1}";
        var end = screen.Text(inner.X + 1, inner.Y, "› ", Tokens.Accent, Tokens.Surface);
        end = screen.Text(end, inner.Y, Fit(palette.Query, inner.Width - count.Length - 6), Tokens.Neutral200, Tokens.Surface);
        screen.Text(end, inner.Y, " ", Tokens.Bg, Tokens.Accent300);
        screen.Text(inner.Right - 1 - count.Length, inner.Y, count, Tokens.Neutral600, Tokens.Surface);
        screen.Text(inner.X, inner.Y + 1, new string('─', inner.Width), Tokens.Neutral800, Tokens.Surface);

        if (palette.Results.Count == 0)
        {
            screen.Text(inner.X + 1, inner.Y + 2, "No command matches.", Tokens.Neutral600, Tokens.Surface);
        }

        var first = Math.Clamp(palette.SelectedIndex - rows + 1, 0, Math.Max(0, palette.Results.Count - rows));
        for (var i = 0; i < rows && first + i < palette.Results.Count; i++)
        {
            var item = palette.Results[first + i];
            var row = inner.Y + 2 + i;
            var selected = first + i == palette.SelectedIndex;
            var bg = selected ? Tokens.Accent900 : Tokens.Surface;
            screen.Fill(inner.X, row, inner.Width, 1, bg);
            screen.Text(inner.Right - 1 - item.Hint.Length, row, item.Hint, Tokens.Neutral500, bg);
            Highlighted(screen, inner.X + 1, row, Fit(item.Label, inner.Width - item.Hint.Length - 4), palette.Query,
                selected ? Tokens.Accent100 : Tokens.Neutral200, bg);
        }

        screen.Text(inner.X + 1, inner.Bottom - 1, Fit("Fixes run via chezmoi apply · ↵ run · ⇥ dry-run", inner.Width - 2), Tokens.Neutral600, Tokens.Surface);
    }

    // ── Fix confirmation ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>What a fix will do and the dry-run diff, waiting for a yes.</summary>
    private static void ConfirmOverlay(CellBuffer screen, StatusViewModel status)
    {
        if (status.PendingFix is not { } pending)
        {
            return;
        }

        var width = Math.Min(90, screen.Width - 4);
        var inner = width - 4;
        var lines = new List<List<Seg>> { new() { new("chezmoi apply will:", Tokens.Neutral400) } };
        foreach (var action in pending.Plan.Actions)
        {
            var wrapped = Wrap(action.Description, inner - 2);
            lines.AddRange(wrapped.Select((l, i) => new List<Seg> { new(i == 0 ? "• " : "  ", Tokens.Neutral600), new(l, Tokens.Neutral200) }));
        }

        if (pending.Plan.Refused.Count > 0)
        {
            lines.Add([]);
            lines.Add([new($"Left alone ({pending.Plan.Refused.Count}):", Tokens.Neutral400)]);
            lines.AddRange(pending.Plan.Refused.Select(r => new List<Seg> { new("• ", Tokens.Neutral600), new(Fit($"{r.Id}: {r.Summary}", inner - 2), Tokens.Neutral500) }));
        }

        if (pending.Preview.Trim() is { Length: > 0 } preview)
        {
            lines.Add([]);
            lines.AddRange(preview.Split('\n').Select(l => new List<Seg> { DiffSeg(l, inner) }));
        }

        var height = Math.Min(lines.Count + 4, screen.Height - 4);
        var x = (screen.Width - width) / 2;
        var y = Math.Max(1, (screen.Height - height) / 2);
        var items = pending.Items.Count == 1 ? "1 item" : $"{pending.Items.Count} items";
        screen.Frame(x, y, width, height, true, [new($"{pending.Title} · {items}", Tokens.Accent300, Tokens.Surface)], bg: Tokens.Surface);

        var room = height - 4;
        for (var i = 0; i < room && i < lines.Count; i++)
        {
            screen.Segs(x + 2, y + 1 + i, lines[i].Select(s => s with { Bg = s.Bg ?? Tokens.Surface }), inner);
        }

        if (lines.Count > room)
        {
            screen.Text(x + 2, y + height - 3, $"… {lines.Count - room} more lines (d writes the whole dry run to the Log)", Tokens.Neutral600, Tokens.Surface, inner);
        }

        screen.Segs(x + 2, y + height - 2,
        [
            new("y", Tokens.Accent200, Tokens.Surface), new(" apply   ", Tokens.Neutral400, Tokens.Surface),
            new("n", Tokens.Accent200, Tokens.Surface), new(" cancel", Tokens.Neutral400, Tokens.Surface),
        ]);
    }

    // ── ? key help ───────────────────────────────────────────────────────────────────────────────────────

    internal static readonly (string Key, string Label)[] Navigation =
    [
        ("j k ↑↓", "move the selection (in the detail panes: scroll)"),
        ("h l ←→", "close or open a group"),
        ("↵", "open a group, or go to the item's detail"),
        ("⇥ ⇧⇥", "next or previous pane"),
        ("1–5", "go to a pane by its number"),
        ("esc", "back to the list"),
    ];

    private static void HelpOverlay(CellBuffer screen, ShellViewModel shell)
    {
        var commands = shell.Commands.Where(c => c.Key.Length > 0).ToList();
        var width = Math.Min(70, screen.Width - 4);
        var height = Math.Min(commands.Count + Navigation.Length + 5, screen.Height - 2);
        var x = (screen.Width - width) / 2;
        var y = Math.Max(1, (screen.Height - height) / 2);
        screen.Frame(x, y, width, height, true, [new("Keys", Tokens.Accent300, Tokens.Surface)], [new("any key closes", Tokens.Neutral600, Tokens.Surface)], Tokens.Surface);

        var row = y + 1;
        foreach (var (key, label) in Navigation.Concat([("", "")]).Concat(commands.Select(c => (c.Key, Label: HelpLabel(c)))))
        {
            if (row >= y + height - 1)
            {
                break;
            }

            screen.Text(x + 2, row, key, Tokens.Accent200, Tokens.Surface);
            screen.Text(x + 11, row, Fit(label, width - 13), Tokens.Neutral400, Tokens.Surface);
            row++;
        }
    }

    // The palette labels name the selected item ("Fix selected · .zshrc"); the help describes the key in general.
    internal static string HelpLabel(ShellCommand command) => command.Id switch
    {
        "fix.selected" => "fix the selected item (chezmoi apply)",
        "fix.group" => "fix the selected group; asks first if it would overwrite edits",
        "fix.all" => "fix everything that can be fixed, after a confirm",
        "fix.dry-run" => "dry run: what a fix would do, into the Log",
        "tick" => "tick or untick a manual step on this machine",
        "check.selected" => "check the selected item again",
        "check.all" => "check everything again",
        "view.log" => "show the Log, or go back",
        "filter" => "filter the list: text, state:, kind:, backend:, -word",
        "view.settings" => "settings",
        "view.board" => "board view, or back to the list",
        _ => command.Label().ToLowerInvariant(),
    };

    // ── Compact layout's full-screen detail ──────────────────────────────────────────────────────────────

    private static void DetailOverlay(CellBuffer screen, ShellViewModel shell, Box body)
    {
        var lines = NarrowDetailLines(shell.Status, body.Width - 4);
        shell.DetailScroll = Scrolled(screen, body, true, shell.Status.SelectedItem?.Id ?? "Detail", lines, shell.DetailScroll);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Text with the characters that match <paramref name="query"/> (as a subsequence) in accent-300.</summary>
    private static void Highlighted(CellBuffer screen, int x, int y, string text, string query, string fg, string bg)
    {
        var q = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var match = q < query.Length && char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(query[q]);
            if (match)
            {
                q++;
            }

            screen.Text(x + i, y, text[i].ToString(), match ? Tokens.Accent300 : fg, bg);
        }
    }

    /// <summary>Recolor a frame's border: popups use neutral-700, not a pane's neutral-800 or accent.</summary>
    private static void Recolor(CellBuffer screen, int x, int y, int width, int height, string fg)
    {
        for (var col = x; col < x + width; col++)
        {
            Border(col, y);
            Border(col, y + height - 1);
        }

        for (var row = y; row < y + height; row++)
        {
            Border(x, row);
            Border(x + width - 1, row);
        }

        void Border(int col, int row)
        {
            if (col >= 0 && col < screen.Width && row >= 0 && row < screen.Height)
            {
                var cell = screen[col, row];
                screen.Text(col, row, cell.Ch.ToString(), fg, cell.Bg);
            }
        }
    }
}
