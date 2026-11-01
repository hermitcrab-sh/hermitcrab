using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Render;

/// <summary>The board view (design 1c, screenshot 05): a column per state that needs attention, a card per item,
/// and a drawer with the selected item's detail.</summary>
public sealed partial class ScreenRenderer
{
    public const int CardHeight = 4;

    // The first card on screen in each column, kept between frames like the list's.
    private readonly int[] _cardTop = new int[4];

    /// <summary>The board's header row: host, how many items are ok, and a bar split ok / drifted / missing.</summary>
    private static void BoardHeader(CellBuffer screen, ShellViewModel shell)
    {
        var status = shell.Status;
        var total = status.Items.Count;
        var ok = status.CountOf(DisplayGroup.Ok);
        var percent = total == 0 ? 0 : (int)Math.Round(100.0 * ok / total);
        var x = screen.Segs(0, 0,
        [
            new($" {status.Host} ", Tokens.Neutral100),
            new($" {total} items · ", Tokens.Neutral500),
            new($"{ok} ok", Tokens.Neutral300),
            new($" · {percent}%  ", Tokens.Neutral500),
        ]);

        const string views = "Status  Spec  Log  Settings ";
        var barWidth = screen.Width - x - views.Length - 3;
        if (barWidth >= 10 && total > 0)
        {
            // Whole cells only: a sliver of a state still gets one cell, so a single missing item is visible.
            int Cells(int n) => n == 0 ? 0 : Math.Max(1, (int)Math.Round((double)barWidth * n / total));
            var drifted = Cells(status.CountOf(DisplayGroup.Drifted));
            var missing = Cells(status.CountOf(DisplayGroup.Missing));
            var green = Math.Min(Cells(ok), barWidth - drifted - missing);
            x = screen.Text(x, 0, new string('█', green), Tokens.OkFg);
            x = screen.Text(x, 0, new string('█', drifted), Tokens.DriftedFg);
            x = screen.Text(x, 0, new string('█', missing), Tokens.MissingFg);
            screen.Text(x, 0, new string('█', Math.Max(0, barWidth - green - drifted - missing)), Tokens.Neutral900);
        }

        screen.Segs(screen.Width - views.Length, 0,
        [
            new("Status", Tokens.Accent200), new("  Spec", Tokens.Neutral700), new("  Log", Tokens.Neutral500), new("  Settings ", Tokens.Neutral700),
        ]);
    }

    private void BoardBody(CellBuffer screen, ShellViewModel shell, Box body)
    {
        var status = shell.Status;
        var columns = ShellViewModel.BoardColumns;
        var drawerHeight = Math.Clamp(body.Height / 3, 6, 12);
        var area = body with { Height = body.Height - drawerHeight };
        var width = (area.Width - (columns.Count - 1)) / columns.Count;

        for (var c = 0; c < columns.Count; c++)
        {
            var box = new Box(area.X + (c * (width + 1)), area.Y, c == columns.Count - 1 ? area.Right - (area.X + (c * (width + 1))) : width, area.Height);
            Column(screen, shell, columns[c], c, box);
        }

        Drawer(screen, status, body with { Y = area.Bottom, Height = drawerHeight });
    }

    private void Column(CellBuffer screen, ShellViewModel shell, DisplayGroup group, int index, Box box)
    {
        var cards = shell.Cards(group);
        var focused = shell.BoardColumn == index;
        screen.Frame(box.X, box.Y, box.Width, box.Height, focused,
            [new($"{group.Glyph()} {group.Title()} {cards.Count}", Tokens.Fg(group))]);
        var inner = box.Inner;

        // The column's bulk action, on its last row.
        var footer = group switch
        {
            DisplayGroup.Drifted or DisplayGroup.Missing when cards.Any(i => i.IsFixable) => "F fix column",
            DisplayGroup.Manual when cards.Count > 0 => "␣ tick · commits to fleet/",
            _ => "",
        };
        screen.Text(inner.X + 1, inner.Bottom - 1, Fit(footer, inner.Width - 2), Tokens.Neutral600);

        var room = Math.Max(1, (inner.Height - 2) / CardHeight);
        var selected = -1;
        for (var i = 0; i < cards.Count; i++)
        {
            if (ReferenceEquals(cards[i], shell.Status.SelectedItem))
            {
                selected = i;
            }
        }

        if (selected >= 0)
        {
            _cardTop[index] = selected < _cardTop[index] ? selected : selected >= _cardTop[index] + room ? selected - room + 1 : _cardTop[index];
        }

        _cardTop[index] = Math.Clamp(_cardTop[index], 0, Math.Max(0, cards.Count - room));
        var y = inner.Y;
        for (var i = _cardTop[index]; i < cards.Count && i < _cardTop[index] + room; i++)
        {
            Card(screen, cards[i], i == selected, inner.X + 1, y, inner.Width - 2);
            y += CardHeight;
        }

        var hidden = cards.Count - Math.Min(cards.Count, room);
        if (hidden > 0)
        {
            screen.Text(inner.X + 1, inner.Bottom - 2, $"+{hidden} more · j/k scrolls", Tokens.Neutral600);
        }
    }

    /// <summary>A card: glyph and id, then kind and backend. Selected cards get the accent; can't-check cards a
    /// dashed border and dimmed text (design 1c).</summary>
    private static void Card(CellBuffer screen, ItemViewModel item, bool selected, int x, int y, int width)
    {
        var cantCheck = item.Group == DisplayGroup.CantCheck;
        var bg = selected ? Tokens.Accent900 : null;
        var border = selected ? Tokens.Accent600 : cantCheck ? Tokens.Neutral700 : Tokens.Neutral800;
        var (h, v) = cantCheck ? ('┄', '┆') : ('─', '│');
        screen.Fill(x, y, width, CardHeight - 1, bg);
        screen.Text(x, y, "╭" + new string(h, width - 2) + "╮", border, bg);
        screen.Text(x, y + 1, v.ToString(), border, bg);
        screen.Text(x + width - 1, y + 1, v.ToString(), border, bg);
        screen.Text(x, y + 2, v.ToString(), border, bg);
        screen.Text(x + width - 1, y + 2, v.ToString(), border, bg);
        screen.Text(x, y + 3, "╰" + new string(h, width - 2) + "╯", border, bg);

        var glyph = item.Glyph;
        screen.Text(x + 2, y + 1, glyph, Tokens.Fg(item.Group), bg);
        screen.Text(x + 4, y + 1, Fit(item.Id, width - 6), selected ? Tokens.Accent100 : cantCheck ? Tokens.Neutral500 : Tokens.Neutral200, bg);
        var meta = item.BackendLabel.Length > 0 ? $"{item.KindLabel} · {item.BackendLabel}" : item.KindLabel;
        screen.Text(x + 2, y + 2, Fit(meta, width - 4), selected ? Tokens.Accent300 : Tokens.Neutral500, bg);
    }

    /// <summary>The drawer: the note and where the item comes from on the left; what the check expected and got
    /// (or what it said) and what a fix would do on the right.</summary>
    private static void Drawer(CellBuffer screen, StatusViewModel status, Box box)
    {
        var item = status.SelectedItem;
        screen.Frame(box.X, box.Y, box.Width, box.Height, false, [new(item?.Id ?? status.SelectedGroup?.Group.Title() ?? "", Tokens.Neutral400)]);
        var inner = box.Inner;
        if (item is null)
        {
            screen.Text(inner.X + 1, inner.Y, "Nothing in this column.", Tokens.Neutral600);
            return;
        }

        var half = inner.Width / 2;
        var left = new List<List<Seg>>();
        if (item.Note is { Length: > 0 } note)
        {
            left.AddRange(Wrap(note, half - 3).Select(l => new List<Seg> { new(l, Tokens.Neutral200) }));
            left.Add([]);
        }

        var spec = item.Item.Item;
        foreach (var (key, value) in status.Detail.Facts.Where(f => f.Key is "check" or "apply" or "os" or "source" or "last local result"))
        {
            left.Add([new(key.PadRight(9), Tokens.Neutral600), new(Fit(value, half - 13), Tokens.Neutral300)]);
        }

        var right = new List<List<Seg>>();
        var got = status.Detail.CheckOutput;
        if (spec.Expected is { Length: > 0 } expected)
        {
            right.Add([new("expected", Tokens.Neutral600)]);
            right.AddRange(Wrap(expected, half - 3).Select(l => new List<Seg> { new(l, Tokens.OkFg) }));
            right.Add([]);
        }

        if (got is not null)
        {
            right.Add([new("got", Tokens.Neutral600)]);
            right.AddRange(Wrap(got, half - 3).Select(l => new List<Seg> { new(l, item.IsFixable ? Tokens.MissingFg : Tokens.Fg(item.Group)) }));
        }
        else
        {
            right.AddRange(Wrap($"{item.Glyph} {item.Summary}", half - 3).Select(l => new List<Seg> { new(l, Tokens.Fg(item.Group)) }));
        }

        if (status.Detail.FixPath is { } fix)
        {
            right.Add([]);
            right.AddRange(Wrap("fix: " + fix, half - 3).Select(l => new List<Seg> { new(l, Tokens.Neutral400) }));
        }

        for (var i = 0; i < inner.Height; i++)
        {
            if (i < left.Count)
            {
                screen.Segs(inner.X + 1, inner.Y + i, left[i], half - 2);
            }

            if (i < right.Count)
            {
                screen.Segs(inner.X + half + 1, inner.Y + i, right[i], inner.Width - half - 2);
            }
        }
    }
}
