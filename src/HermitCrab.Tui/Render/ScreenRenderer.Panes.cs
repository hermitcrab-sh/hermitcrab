using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Render;

public sealed partial class ScreenRenderer
{
    // ── Layouts ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Wide (screenshot 01): States and Repo, Items, then the detail over the diff.</summary>
    private void WideBody(CellBuffer screen, ShellViewModel shell, Box body, int tick)
    {
        var status = shell.Status;
        var left = new Box(body.X, body.Y, LeftWidth, body.Height);
        var rightWidth = RightWidthFor(body.Width);
        var right = new Box(body.Right - rightWidth, body.Y, rightWidth, body.Height);
        var centre = new Box(left.Right + 1, body.Y, right.X - left.Right - 2, body.Height);

        var states = left with { Height = Math.Min(7, left.Height) };
        StatesPane(screen, shell, states);
        RepoPane(screen, shell, left with { Y = states.Bottom, Height = left.Height - states.Height });

        ItemsPane(screen, shell, centre, tick, wide: true);

        var detail = DetailLines(status, rightWidth - 4);
        var detailHeight = Math.Clamp(detail.Count + 2, 8, Math.Max(8, right.Height / 2));
        var detailBox = right with { Height = Math.Min(detailHeight, right.Height) };
        var title = status.SelectedItem is { } item ? $"[4] {item.Id}" : status.SelectedGroup is { } g ? $"[4] {g.Group.Title()}" : "[4] Detail";
        shell.DetailScroll = Scrolled(screen, detailBox, shell.Focus == Pane.Detail, title, detail, shell.DetailScroll);

        var diffBox = right with { Y = detailBox.Bottom, Height = right.Height - detailBox.Height };
        shell.DiffScroll = Scrolled(screen, diffBox, shell.Focus == Pane.Diff, "[5] chezmoi diff", DiffLines(status, rightWidth - 2), shell.DiffScroll);
    }

    /// <summary>Narrow (screenshot 02): the list full width, the detail as a bottom split.</summary>
    private void NarrowBody(CellBuffer screen, ShellViewModel shell, Box body, int tick)
    {
        if (shell.Layout == LayoutMode.Compact)
        {
            ItemsPane(screen, shell, body, tick, wide: false);
            return;
        }

        var split = Math.Min(NarrowDetailHeight, body.Height / 2);
        ItemsPane(screen, shell, body with { Height = body.Height - split }, tick, wide: false);

        var y = body.Bottom - split;
        var focused = shell.Focus == Pane.Detail;
        screen.Text(0, y, new string('─', screen.Width), focused ? Tokens.Accent : Tokens.Neutral800);
        var lines = NarrowDetailLines(shell.Status, screen.Width - 2);
        var room = split - 1;
        shell.DetailScroll = Math.Clamp(shell.DetailScroll, 0, Math.Max(0, lines.Count - room));
        for (var i = 0; i < room && shell.DetailScroll + i < lines.Count; i++)
        {
            screen.Segs(1, y + 1 + i, lines[shell.DetailScroll + i], screen.Width - 2);
        }
    }

    // ── [1] States ───────────────────────────────────────────────────────────────────────────────────────

    private static void StatesPane(CellBuffer screen, ShellViewModel shell, Box box)
    {
        var focused = shell.Focus == Pane.States;
        screen.Frame(box.X, box.Y, box.Width, box.Height, focused, [Title("[1] States", focused)]);
        var inner = box.Inner;
        var y = inner.Y;
        foreach (var group in DisplayGroups.Order)
        {
            if (y >= inner.Bottom)
            {
                break;
            }

            var fg = Tokens.Fg(group);
            screen.Text(inner.X + 1, y, $"{group.Glyph()} {group.Label()}", fg);
            var count = shell.Status.CountOf(group).ToString();
            screen.Text(inner.Right - 1 - count.Length, y, count, fg);
            if (focused && shell.Status.SelectedGroup?.Group == group)
            {
                screen.Shade(inner.X, y, inner.Width, Tokens.Accent900);
            }

            y++;
        }
    }

    // ── [2] Repo ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The spec repo as HermitCrab reads it: its own spec, the package files, the dotfiles that need attention
    /// (the rest are counted), and this machine's fleet file. Each file carries the worst state of the items it
    /// lists, and the file behind the selected item is highlighted.
    /// </summary>
    private static void RepoPane(CellBuffer screen, ShellViewModel shell, Box box)
    {
        var focused = shell.Focus == Pane.Repo;
        screen.Frame(box.X, box.Y, box.Width, box.Height, focused, [Title("[2] Repo", focused)]);
        var inner = box.Inner;
        var status = shell.Status;
        var selected = status.SelectedItem;

        var entries = new List<(string Name, IReadOnlyList<ItemViewModel> Items, bool Child)>
        {
            (SpecLoader.FileName, [.. status.Items.Where(i => i.Kind is ItemKind.Setting or ItemKind.Manual or ItemKind.Wish)], false),
        };
        var brew = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Brew).ToList();
        if (brew.Count > 0)
        {
            entries.Add(("Brewfile", brew, false));
        }

        var winget = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Winget).ToList();
        if (winget.Count > 0)
        {
            entries.Add(("configuration.dsc.yaml", winget, false));
        }

        var dotfiles = status.Items.Where(i => i.Kind == ItemKind.Dotfile).ToList();
        var shown = dotfiles.Where(d => d.Group is DisplayGroup.Drifted or DisplayGroup.Missing or DisplayGroup.CantCheck || ReferenceEquals(d, selected)).ToList();
        if (dotfiles.Count > 0)
        {
            entries.Add(("dotfiles/", [.. dotfiles], false));
            entries.AddRange(shown.Select(d => (d.Id, (IReadOnlyList<ItemViewModel>)[d], true)));
            if (dotfiles.Count > shown.Count)
            {
                entries.Add(($"{dotfiles.Count - shown.Count} more, in step", [], true));
            }
        }

        entries.Add(($"fleet/{status.Host}.yaml", [], false));

        var y = inner.Y;
        screen.Text(inner.X + 1, y++, Fit(status.SourceDisplay, inner.Width - 2), Tokens.Neutral500);
        var topLevel = entries.Count(e => !e.Child);
        var seen = 0;
        for (var i = 0; i < entries.Count && y < inner.Bottom; i++, y++)
        {
            var (name, items, child) = entries[i];
            var lastTop = !child && ++seen == topLevel;
            var lastChild = child && (i + 1 == entries.Count || !entries[i + 1].Child);
            var dotfilesLast = entries.FindLastIndex(e => !e.Child) is var lastIndex && entries[lastIndex].Name == "dotfiles/";
            var branch = child
                ? (dotfilesLast ? "   " : "│  ") + (lastChild ? "└─ " : "├─ ")
                : lastTop ? "└─ " : "├─ ";
            var highlight = selected is not null && (child ? items.Contains(selected) : !child && items.Contains(selected) && selected.Kind != ItemKind.Dotfile);
            var muted = child && items.Count == 0;
            var x = screen.Text(inner.X + 1, y, branch, Tokens.Neutral700);
            screen.Text(x, y, Fit(name, inner.Width - 4 - branch.Length), highlight ? Tokens.Accent200 : muted ? Tokens.Neutral600 : Tokens.Neutral400);
            if (Worst(items) is { } worst && !(name == "dotfiles/" && shown.Count > 0))
            {
                screen.Text(inner.Right - 2, y, worst.Glyph(), Tokens.Fg(worst));
            }

            if (highlight)
            {
                screen.Shade(inner.X, y, inner.Width, Tokens.Accent900);
            }
        }
    }

    /// <summary>The worst problem among <paramref name="items"/>: missing, then drifted, then can't check.</summary>
    private static DisplayGroup? Worst(IReadOnlyList<ItemViewModel> items) =>
        items.Any(i => i.Group == DisplayGroup.Missing) ? DisplayGroup.Missing
        : items.Any(i => i.Group == DisplayGroup.Drifted) ? DisplayGroup.Drifted
        : items.Any(i => i.Group == DisplayGroup.CantCheck) ? DisplayGroup.CantCheck
        : null;

    // ── [3] Items ────────────────────────────────────────────────────────────────────────────────────────

    private void ItemsPane(CellBuffer screen, ShellViewModel shell, Box box, int tick, bool wide)
    {
        var status = shell.Status;
        var focused = shell.Focus == Pane.Items;
        Box inner;
        if (wide)
        {
            screen.Frame(box.X, box.Y, box.Width, box.Height, focused,
                [Title($"[3] Items · {status.Items.Count}", focused)],
                status.Filter.IsEmpty
                    ? [new("list", Tokens.Accent200), new(" board v", Tokens.Neutral500)]
                    : [new("/ filter: ", Tokens.Accent300), new(Fit(status.Filter.Text, Math.Max(4, box.Width - 30)), Tokens.Neutral200)]);
            inner = box.Inner;
        }
        else
        {
            inner = box with { Y = box.Y + 1, Height = box.Height - 1 };
        }

        // Display lines: a blank before every group header but the first, then the header, then its items.
        var lines = new List<IStatusRow?>();
        foreach (var row in status.Rows)
        {
            if (row is GroupViewModel && lines.Count > 0)
            {
                lines.Add(null);
            }

            lines.Add(row);
        }

        if (lines.Count == 0)
        {
            var message = !status.Filter.IsEmpty ? "Nothing matches the filter. Esc clears it."
                : status.IsChecking ? $"{Spinner[tick % Spinner.Length]} Checking {status.Items.Count} items…"
                : status.Items.Count == 0 ? "The spec lists nothing yet. Add items to hermitcrab.yaml."
                : "Nothing checked yet. Press R to check.";
            screen.Text(inner.X + 1, inner.Y, Fit(message, inner.Width - 2), Tokens.Neutral500);
            return;
        }

        var selected = status.Selected is { } s ? lines.FindIndex(l => ReferenceEquals(l, s)) : -1;
        var height = inner.Height;
        if (selected >= 0)
        {
            // Keep the selection on screen, and its group's header too when there's room.
            if (selected < _listTop)
            {
                _listTop = selected > 0 && lines[selected - 1] is GroupViewModel ? selected - 1 : selected;
            }
            else if (selected >= _listTop + height)
            {
                _listTop = selected - height + 1;
            }
        }

        _listTop = Math.Clamp(_listTop, 0, Math.Max(0, lines.Count - height));

        var kindWidth = wide && inner.Width >= 44 ? 9 : 0;
        const int backendWidth = 9;
        for (var i = 0; i < height && _listTop + i < lines.Count; i++)
        {
            var y = inner.Y + i;
            var line = lines[_listTop + i];
            var isSelected = _listTop + i == selected;
            switch (line)
            {
                case GroupViewModel group:
                    var count = status.Filter.IsEmpty ? group.Header : $"{group.Group.Title()} ({status.Visible(group).Count} of {group.Count})";
                    var header = $"{(group.IsExpanded ? "▾" : "▸")} {count}";
                    var end = screen.Text(inner.X + 1, y, Fit(header, inner.Width - 2), Tokens.Fg(group.Group));
                    // Design 1b: over SSH, say why, but only when it's true of every item in the group (a winget
                    // package on a Mac can't be checked for another reason).
                    if (group.Group == DisplayGroup.CantCheck && status.Mode == "SSH"
                        && group.Items.All(i => i.Item.Item.Session == SessionRequirement.Local || i.Item.Native?.Session == SessionRequirement.Local))
                    {
                        screen.Text(end, y, " — needs local session", Tokens.Neutral600, max: inner.Right - end - 1);
                    }

                    break;
                case ItemViewModel item:
                    ItemRow(screen, item, inner, y, isSelected, kindWidth, backendWidth, tick);
                    break;
            }

            if (isSelected)
            {
                screen.Shade(inner.X, y, inner.Width, Tokens.Accent900);
            }
        }
    }

    private static void ItemRow(CellBuffer screen, ItemViewModel item, Box inner, int y, bool selected, int kindWidth, int backendWidth, int tick)
    {
        var cantCheck = item.Group == DisplayGroup.CantCheck;
        var glyph = item.IsBusy ? Spinner[tick % Spinner.Length].ToString() : item.Glyph;
        screen.Text(inner.X + 1, y, glyph, item.IsBusy ? Tokens.Neutral400 : Tokens.Fg(item.Group));

        var columns = backendWidth + 1 + (kindWidth > 0 ? kindWidth + 1 : 0);
        var idWidth = inner.Width - 4 - columns;
        var idFg = selected ? Tokens.Accent100 : cantCheck ? Tokens.Neutral500 : Tokens.Neutral200;
        var metaFg = selected ? Tokens.Accent300 : Tokens.Neutral500;
        screen.Text(inner.X + 3, y, Fit(item.Id, idWidth), idFg);
        var x = inner.Right - columns;
        if (kindWidth > 0)
        {
            screen.Text(x, y, Fit(item.KindLabel, kindWidth), metaFg);
            x += kindWidth + 1;
        }

        screen.Text(x, y, Fit(item.BackendLabel, backendWidth), metaFg);
    }

    // ── [4] Detail and [5] diff ──────────────────────────────────────────────────────────────────────────

    /// <summary>The wide detail pane: the facts, the note, what the check said and what a fix would do.</summary>
    private static List<List<Seg>> DetailLines(StatusViewModel status, int width)
    {
        var lines = new List<List<Seg>>();
        if (status.Selected is GroupViewModel group)
        {
            lines.Add([new($"{group.Group.Glyph()} {group.Header}", Tokens.Fg(group.Group))]);
            lines.Add([]);
            var fixable = group.Items.Count(i => i.IsFixable);
            var hint = group.Group switch
            {
                DisplayGroup.Drifted or DisplayGroup.Missing when fixable > 0 => $"F fixes all {fixable} with chezmoi apply.",
                DisplayGroup.Manual => "Steps only a person can do. ␣ ticks one off on this machine.",
                DisplayGroup.CantCheck => "These can't be checked from here; each says why.",
                _ => "Nothing to fix here.",
            };
            lines.AddRange(Wrap(hint, width).Select(l => new List<Seg> { new(l, Tokens.Neutral400) }));
            return lines;
        }

        if (status.SelectedItem is not { } item)
        {
            lines.Add([new("Nothing selected.", Tokens.Neutral600)]);
            return lines;
        }

        const int keyWidth = 10;
        foreach (var (key, value) in status.Detail.Facts)
        {
            var valueLines = Wrap(value, width - keyWidth);
            for (var i = 0; i < valueLines.Count; i++)
            {
                var fg = key == "state" ? Tokens.Fg(item.Group) : key == "got" ? Tokens.Fg(item.Group) : Tokens.Neutral400;
                var shown = key == "state" && i == 0 && item.Group is { } g ? $"{g.Glyph()} {valueLines[i]}" : valueLines[i];
                lines.Add([new((i == 0 ? key : "").PadRight(keyWidth), Tokens.Neutral600), new(shown, fg)]);
            }
        }

        if (item.Note is { Length: > 0 } note)
        {
            lines.Add([]);
            var noteLines = Wrap(note, width - 2);
            for (var i = 0; i < noteLines.Count; i++)
            {
                lines.Add([new(i == 0 ? "# " : "  ", Tokens.Neutral600), new(noteLines[i], Tokens.Neutral200)]);
            }
        }

        lines.Add([]);
        lines.AddRange(Wrap(item.Summary, width).Select(l => new List<Seg> { new(l, Tokens.Neutral400) }));
        if (status.Detail.FixPath is { } fix)
        {
            lines.Add([]);
            var fixLines = Wrap(fix, width - 5);
            for (var i = 0; i < fixLines.Count; i++)
            {
                lines.Add([new(i == 0 ? "fix: " : "     ", Tokens.Neutral600), new(fixLines[i], Tokens.Neutral400)]);
            }
        }

        return lines;
    }

    /// <summary>The diff pane: a unified diff, or a line saying why there isn't one.</summary>
    private static List<List<Seg>> DiffLines(StatusViewModel status, int width)
    {
        var detail = status.Detail;
        if (detail.IsLoadingDiff)
        {
            return [[new("Loading the diff…", Tokens.Neutral600)]];
        }

        if (detail.Diff is { Length: > 0 } diff)
        {
            return [.. diff.TrimEnd('\n').Split('\n').Select(l => new List<Seg> { DiffSeg(l, width) })];
        }

        var why = status.SelectedItem switch
        {
            null => "",
            { Kind: ItemKind.Dotfile, IsFixable: true } => "chezmoi shows no difference.",
            { Kind: ItemKind.Dotfile } => "In step with the source; no diff.",
            _ => "Only dotfiles have a chezmoi diff.",
        };
        return [[new(why, Tokens.Neutral600)]];
    }

    /// <summary>One diff line in the design's colors; added and removed lines are shaded the full width.</summary>
    private static Seg DiffSeg(string line, int width)
    {
        line = line.TrimEnd('\r').Replace("\t", "    ");
        return line switch
        {
            _ when line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal)
                || line.StartsWith("diff ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal) => new(line, Tokens.Neutral600),
            _ when line.StartsWith("@@", StringComparison.Ordinal) => new(line, Tokens.DiffHunk),
            _ when line.StartsWith('+') => new(Fit(line, width).PadRight(width), Tokens.DiffAddFg, Tokens.DiffAddBg),
            _ when line.StartsWith('-') => new(Fit(line, width).PadRight(width), Tokens.DiffDelFg, Tokens.DiffDelBg),
            _ => new(line, Tokens.Neutral500),
        };
    }

    /// <summary>The narrow layout's detail split (and the compact layout's full-screen detail): title, note,
    /// check, what it said, the fix, then the diff.</summary>
    private static List<List<Seg>> NarrowDetailLines(StatusViewModel status, int width)
    {
        if (status.SelectedItem is not { } item)
        {
            return DetailLines(status, width);
        }

        var lines = new List<List<Seg>>();
        var title = new List<Seg> { new(item.Id, Tokens.Neutral100) };
        if (item.Group is { } g)
        {
            title.Add(new Seg($" {g.Glyph()} {g.Label()}", Tokens.Fg(g)));
        }

        title.Add(new Seg($"  {item.KindLabel}{(item.BackendLabel.Length > 0 ? " · " + item.BackendLabel : "")}", Tokens.Neutral500));
        lines.Add(title);

        if (item.Note is { Length: > 0 } note)
        {
            var noteLines = Wrap(note, width - 2);
            for (var i = 0; i < noteLines.Count; i++)
            {
                lines.Add([new(i == 0 ? "# " : "  ", Tokens.Neutral600), new(noteLines[i], Tokens.Neutral200)]);
            }
        }

        if (item.Item.Item.Check is { Length: > 0 } check)
        {
            lines.Add([new(Fit(check, width), Tokens.Neutral600)]);
        }

        var said = status.Detail.CheckOutput ?? item.Summary;
        lines.AddRange(Wrap(said, width - 2).Select((l, i) => new List<Seg> { new((i == 0 ? $"{item.Glyph} " : "  ") + l, Tokens.Fg(item.Group)) }));

        if (status.Detail.FixPath is { } fix)
        {
            lines.AddRange(Wrap("fix: " + fix, width).Select(l => new List<Seg> { new(l, Tokens.Neutral400) }));
        }

        foreach (var (key, value) in status.Detail.Facts.Where(f => f.Key == "last local result"))
        {
            lines.Add([new($"{key}: ", Tokens.Neutral600), new(value, Tokens.Neutral400)]);
        }

        if (status.Detail.Diff is { Length: > 0 } diff)
        {
            // The split is short: git's own header lines say nothing the title line doesn't.
            lines.Add([]);
            lines.AddRange(diff.TrimEnd('\n').Split('\n')
                .Where(l => !l.StartsWith("diff ", StringComparison.Ordinal) && !l.StartsWith("index ", StringComparison.Ordinal))
                .Select(l => new List<Seg> { DiffSeg(l, width) }));
        }

        return lines;
    }

    // ── Log ──────────────────────────────────────────────────────────────────────────────────────────────

    private static void LogView(CellBuffer screen, StatusViewModel status, ShellViewModel shell, Box body)
    {
        var box = body with { Y = body.Y + 1, Height = body.Height - 1 };
        var log = status.Log.Lines;
        screen.Frame(box.X, box.Y, box.Width, box.Height, true,
            [Title(log.Count == 1 ? "Log · 1 line" : $"Log · {log.Count} lines", true)],
            [new("j/k scroll · G end · esc back", Tokens.Neutral500)]);
        var inner = box.Inner;
        if (log.Count == 0)
        {
            screen.Text(inner.X + 1, inner.Y, "Nothing yet. Fixes and dry runs print here.", Tokens.Neutral600);
            return;
        }

        shell.LogScroll = Math.Clamp(shell.LogScroll, 0, Math.Max(0, log.Count - inner.Height));
        var last = log.Count - shell.LogScroll;
        var first = Math.Max(0, last - inner.Height);
        for (var i = first; i < last; i++)
        {
            var line = log[i];
            var fg = line.StartsWith("──", StringComparison.Ordinal) ? Tokens.Neutral600
                : line.StartsWith("error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("warning", StringComparison.OrdinalIgnoreCase) ? Tokens.DriftedFg
                : Tokens.Neutral300;
            var seg = line.StartsWith('+') || line.StartsWith('-') || line.StartsWith("@@", StringComparison.Ordinal) ? DiffSeg(line, inner.Width - 2) : new Seg(line, fg);
            screen.Segs(inner.X + 1, inner.Y + (i - first), [seg], inner.Width - 2);
        }
    }

    // ── Shared ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A pane title: accent-300 when focused, neutral-400 otherwise.</summary>
    private static Seg Title(string text, bool focused) => new(text, focused ? Tokens.Accent300 : Tokens.Neutral400);

    /// <summary>A framed pane of lines, scrolled; returns the scroll clamped to what there is.</summary>
    private static int Scrolled(CellBuffer screen, Box box, bool focused, string title, List<List<Seg>> lines, int scroll)
    {
        if (box.Height < 3)
        {
            return 0;
        }

        var inner = box.Inner;
        var more = lines.Count > inner.Height;
        scroll = Math.Clamp(scroll, 0, Math.Max(0, lines.Count - inner.Height));
        screen.Frame(box.X, box.Y, box.Width, box.Height, focused, [Title(title, focused)],
            more ? [new($"{scroll + 1}–{Math.Min(lines.Count, scroll + inner.Height)}/{lines.Count}", Tokens.Neutral600)] : null);
        for (var i = 0; i < inner.Height && scroll + i < lines.Count; i++)
        {
            screen.Segs(inner.X + 1, inner.Y + i, lines[scroll + i], inner.Width - 2);
        }

        return scroll;
    }
}
