using Avalonia.Media;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>A run of text in one colour pair: a matched character, a diff line, a bullet.</summary>
public sealed record Piece(string Text, IBrush Foreground, IBrush? Background = null);

/// <summary>One line of an overlay, as pieces; already cut to the room it has.</summary>
public sealed record OverlayLine(IReadOnlyList<Piece> Pieces);

/// <summary>Where an overlay sits on the screen, in cells.</summary>
public readonly record struct Cells(int X, int Y, int Width, int Height);

/// <summary>The <c>^p</c> palette's rows on screen (design 1a).</summary>
public sealed record PaletteContent(string Query, string Count, string Rule, bool IsEmpty, IReadOnlyList<ListRow> Rows, string Footer);

/// <summary>A palette or completion row: the label with its matches lit, and what sits at the right.</summary>
public sealed record ListRow(IReadOnlyList<Piece> Label, IReadOnlyList<Piece> Meta, bool IsSelected);

/// <summary>The command line's autocomplete popup.</summary>
public sealed record CompletionContent(IReadOnlyList<ListRow> Rows, string Footer);

/// <summary>The fix confirmation: the plan, what's left alone, and the dry run.</summary>
public sealed record ConfirmContent(string Title, IReadOnlyList<OverlayLine> Lines, string? More);

/// <summary>The <c>?</c> help's lines.</summary>
public sealed record HelpContent(IReadOnlyList<HelpRow> Rows);

/// <summary>One line of the <c>?</c> help.</summary>
public sealed record HelpRow(string Key, string Label);

/// <summary>
/// What each overlay shows and where, from the shell's state and the screen's size. The geometry, the visible
/// window of a long list, and the cutting and wrapping are the renderer's (<c>ScreenRenderer.Overlays.cs</c>), so
/// the XAML overlays sit where it draws them and show the same characters; the views lay these out.
/// </summary>
public static class OverlayContentBuilder
{
    public const int CompletionRows = 8;

    // ── ^p palette ───────────────────────────────────────────────────────────────────────────────────────

    public static (Cells At, PaletteContent Content)? Palette(ShellViewModel shell, int width, int height)
    {
        if (shell.Palette is not { } palette)
        {
            return null;
        }

        var w = Math.Min(66, width - 4);
        var rows = Math.Clamp(palette.Results.Count, 1, Math.Max(1, height - 12));
        var at = new Cells((width - w) / 2, 2, w, rows + 5);
        var inner = w - 2;

        var count = $"{palette.Results.Count} of {shell.Commands.Count - 1}";
        var first = Math.Clamp(palette.SelectedIndex - rows + 1, 0, Math.Max(0, palette.Results.Count - rows));
        var list = new List<ListRow>();
        for (var i = 0; i < rows && first + i < palette.Results.Count; i++)
        {
            var item = palette.Results[first + i];
            var selected = first + i == palette.SelectedIndex;
            list.Add(new ListRow(
                Highlight(ScreenRenderer.Fit(item.Label, inner - item.Hint.Length - 4), palette.Query, selected ? Tokens.Accent100 : Tokens.Neutral200),
                [new Piece(item.Hint, Theme.Brush(Tokens.Neutral500))],
                selected));
        }

        return (at, new PaletteContent(
            ScreenRenderer.Fit(palette.Query, inner - count.Length - 6),
            count,
            new string('─', inner),
            palette.Results.Count == 0,
            list,
            ScreenRenderer.Fit("Fixes run via chezmoi apply · ↵ run · ⇥ dry-run", inner - 2)));
    }

    // ── : completions ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Anchored above the command line (the screen's second-last row), where the word being typed starts.</summary>
    public static (Cells At, CompletionContent Content)? Completions(ShellViewModel shell, int width, int height)
    {
        var line = shell.CommandLine;
        var completions = line.Completions;
        if (completions.Count == 0)
        {
            return null;
        }

        var first = Math.Clamp(line.SelectedIndex - CompletionRows + 1, 0, Math.Max(0, completions.Count - CompletionRows));
        var rows = Math.Min(CompletionRows, completions.Count);
        var w = Math.Min(60, width - 2);
        var h = rows + 3;
        var x = Math.Clamp(1 + line.Text.Length - line.CurrentWord.Length - 1, 0, width - w);
        var y = Math.Max(1, height - 2 - h);

        var list = new List<ListRow>();
        for (var i = 0; i < rows; i++)
        {
            var completion = completions[first + i];
            var selected = first + i == line.SelectedIndex;
            var meta = new List<Piece> { new(completion.Meta, Theme.Brush(Tokens.Neutral500)) };
            if (completion.Group is { } group and not DisplayGroup.Ok)
            {
                meta.Add(new Piece($" · {group.Glyph()}", Theme.Brush(Tokens.Fg(group))));
            }

            var metaWidth = meta.Sum(m => m.Text.Length);
            list.Add(new ListRow(
                Highlight(ScreenRenderer.Fit(completion.Text, w - metaWidth - 6), line.CurrentWord, selected ? Tokens.Accent100 : Tokens.Neutral200),
                meta,
                selected));
        }

        return (new Cells(x, y, w, h), new CompletionContent(list, ScreenRenderer.Fit("⇥ complete · ↑↓ choose · ^p for all commands", w - 4)));
    }

    // ── Fix confirmation ─────────────────────────────────────────────────────────────────────────────────

    public static (Cells At, ConfirmContent Content)? Confirm(StatusViewModel status, int width, int height)
    {
        if (status.PendingFix is not { } pending)
        {
            return null;
        }

        var w = Math.Min(90, width - 4);
        var inner = w - 4;
        var lines = new List<List<Piece>> { new() { Plain("chezmoi apply will:", Tokens.Neutral400) } };
        foreach (var action in pending.Plan.Actions)
        {
            var wrapped = ScreenRenderer.Wrap(action.Description, inner - 2);
            lines.AddRange(wrapped.Select((l, i) => new List<Piece> { Plain(i == 0 ? "• " : "  ", Tokens.Neutral600), Plain(l, Tokens.Neutral200) }));
        }

        if (pending.Plan.Refused.Count > 0)
        {
            lines.Add([]);
            lines.Add([Plain($"Left alone ({pending.Plan.Refused.Count}):", Tokens.Neutral400)]);
            lines.AddRange(pending.Plan.Refused.Select(r => new List<Piece>
            {
                Plain("• ", Tokens.Neutral600), Plain(ScreenRenderer.Fit($"{r.Id}: {r.Summary}", inner - 2), Tokens.Neutral500),
            }));
        }

        if (pending.Preview.Trim() is { Length: > 0 } preview)
        {
            lines.Add([]);
            lines.AddRange(preview.Split('\n').Select(l => new List<Piece> { Diff(l, inner) }));
        }

        var h = Math.Min(lines.Count + 4, height - 4);
        var at = new Cells((width - w) / 2, Math.Max(1, (height - h) / 2), w, h);
        var room = h - 4;
        var items = pending.Items.Count == 1 ? "1 item" : $"{pending.Items.Count} items";
        var more = lines.Count > room
            ? ScreenRenderer.Fit($"… {lines.Count - room} more lines (d writes the whole dry run to the Log)", inner)
            : null;
        return (at, new ConfirmContent($"{pending.Title} · {items}", [.. lines.Take(Math.Max(0, room)).Select(l => new OverlayLine(Cut(l, inner)))], more));
    }

    // ── ? help ───────────────────────────────────────────────────────────────────────────────────────────

    public static (Cells At, HelpContent Content) Help(ShellViewModel shell, int width, int height)
    {
        var commands = shell.Commands.Where(c => c.Key.Length > 0).ToList();
        var w = Math.Min(70, width - 4);
        var h = Math.Min(commands.Count + ScreenRenderer.Navigation.Length + 5, height - 2);
        var at = new Cells((width - w) / 2, Math.Max(1, (height - h) / 2), w, h);
        var rows = ScreenRenderer.Navigation.Concat([("", "")]).Concat(commands.Select(c => (c.Key, Label: ScreenRenderer.HelpLabel(c))))
            .Take(Math.Max(0, h - 2))
            .Select(r => new HelpRow(r.Item1, ScreenRenderer.Fit(r.Item2, w - 13)))
            .ToList();
        return (at, new HelpContent(rows));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Text with the characters that match <paramref name="query"/> (as a subsequence, first match
    /// first) in accent-300 and the rest in <paramref name="fg"/>.</summary>
    public static IReadOnlyList<Piece> Highlight(string text, string query, string fg)
    {
        var pieces = new List<Piece>();
        var run = new System.Text.StringBuilder();
        string? token = null;
        var q = 0;
        foreach (var c in text)
        {
            var match = q < query.Length && char.ToLowerInvariant(c) == char.ToLowerInvariant(query[q]);
            if (match)
            {
                q++;
            }

            var next = match ? Tokens.Accent300 : fg;
            if (token is not null && next != token)
            {
                pieces.Add(Plain(run.ToString(), token));
                run.Clear();
            }

            token = next;
            run.Append(c);
        }

        if (token is not null)
        {
            pieces.Add(Plain(run.ToString(), token));
        }

        return pieces;
    }

    /// <summary>A dry-run line in the diff colours; added and removed lines shaded the full width.</summary>
    private static Piece Diff(string line, int width)
    {
        var diff = DiffLine.Parse(line);
        return diff.Background is null
            ? new Piece(diff.Text, diff.Foreground)
            : new Piece(ScreenRenderer.Fit(diff.Text, width).PadRight(width), diff.Foreground, diff.Background);
    }

    /// <summary>Pieces cut together to <paramref name="max"/> cells, without an ellipsis (as the renderer cuts).</summary>
    private static List<Piece> Cut(List<Piece> pieces, int max)
    {
        var cut = new List<Piece>();
        foreach (var piece in pieces)
        {
            if (max <= 0)
            {
                break;
            }

            cut.Add(piece.Text.Length <= max ? piece : piece with { Text = piece.Text[..max] });
            max -= piece.Text.Length;
        }

        return cut;
    }

    private static Piece Plain(string text, string token) => new(text, Theme.Brush(token));
}
