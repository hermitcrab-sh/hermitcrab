using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Render;

/// <summary>The Settings screen (design S1, screenshot 06): sections on the left, the form in the middle, help
/// for the highlighted rowon the right.</summary>
public sealed partial class ScreenRenderer
{
    private static void SettingsView(CellBuffer screen, ShellViewModel shell, Box body)
    {
        if (shell.Settings is not { } settings)
        {
            return;
        }

        var wide = shell.Layout == LayoutMode.Wide;
        var rightWidth = wide ? RightWidthFor(body.Width) : 0;
        var left = wide ? body with { Width = LeftWidth } : body with { Width = 0 };
        var right = body with { X = body.Right - rightWidth, Width = rightWidth };
        var helpHeight = wide ? 0 : Math.Min(7, body.Height / 3);
        var form = wide
            ? new Box(left.Right + 1, body.Y, right.X - left.Right - 2, body.Height)
            : body with { Height = body.Height - helpHeight };

        if (wide)
        {
            Sections(screen, settings, left);
        }

        Form(screen, settings, form);
        Help(screen, settings, wide ? right : body with { Y = form.Bottom, Height = helpHeight });
    }

    private static void Sections(CellBuffer screen, SettingsViewModel settings, Box box)
    {
        screen.Frame(box.X, box.Y, box.Width, box.Height, false, [Title("Sections", false)]);
        var inner = box.Inner;
        for (var i = 0; i < settings.Sections.Count && i < inner.Height; i++)
        {
            var current = settings.Selected.Section == settings.Sections[i];
            screen.Text(inner.X + 1, inner.Y + i, (current ? "› " : "  ") + settings.Sections[i], current ? Tokens.Accent200 : Tokens.Neutral400);
            if (current)
            {
                screen.Shade(inner.X, inner.Y + i, inner.Width, Tokens.Accent900);
            }
        }
    }

    private static void Form(CellBuffer screen, SettingsViewModel settings, Box box)
    {
        screen.Frame(box.X, box.Y, box.Width, box.Height, true, [Title(settings.Selected.Section, true)],
            [new($"writes {Fit(Home(settings.Path), Math.Max(10, box.Width - 30))}", Tokens.Neutral600)]);
        var inner = box.Inner;
        var x = inner.X + 1;
        var width = inner.Width - 2;
        var y = inner.Y;
        var rows = settings.Rows;

        if (settings.IsProbing)
        {
            screen.Text(x, y, "Looking for chezmoi, brew and winget…", Tokens.Neutral500);
            y += 2;
        }
        else
        {
            screen.Text(x + 4, y, "NAME", Tokens.Neutral500);
            screen.Text(x + 15, y, "VERSION", Tokens.Neutral500);
            screen.Text(x + 27, y, "PATH", Tokens.Neutral500);
            y++;
        }

        string? lastSection = null;
        for (var i = 0; i < rows.Count && y < inner.Bottom; i++)
        {
            var row = rows[i];
            if (lastSection is not null && row.Section != lastSection)
            {
                y++;   // a blank row between the backends and the general settings
            }

            lastSection = row.Section;
            var selected = i == settings.SelectedIndex;
            switch (row.Kind)
            {
                case SettingKind.Backend when row.Backend is { } backend:
                    var (mark, markFg) = !backend.Applies ? ("–", Tokens.Neutral600) : backend.Found ? ("✓", Tokens.OkFg) : ("✗", Tokens.MissingFg);
                    screen.Text(x + 1, y, mark, markFg);
                    screen.Text(x + 4, y, Fit(backend.Name, 10), selected ? Tokens.Accent100 : Tokens.Neutral200);
                    screen.Text(x + 15, y, backend.Version ?? "—", Tokens.Neutral400);
                    screen.Text(x + 27, y, Fit(backend.Path, width - 27), backend.Applies ? Tokens.Neutral400 : Tokens.Neutral600);
                    y++;
                    break;
                case SettingKind.Toggle:
                    screen.Text(x, y, row.IsOn ? "[x]" : "[ ]", row.IsOn ? Tokens.OkFg : Tokens.Neutral500);
                    screen.Text(x + 4, y, Fit(row.Label, width - 4), selected ? Tokens.Accent100 : Tokens.Neutral200);
                    y++;
                    break;
                case SettingKind.Text:
                    y++;
                    screen.Text(x, y++, row.Label, Tokens.Neutral500);
                    var editing = selected && settings.Editing is not null;
                    var boxWidth = Math.Min(width, 70);
                    screen.Frame(x, y, boxWidth, 3, editing || selected, []);
                    var value = editing ? settings.Editing! : row.Text;
                    var end = screen.Text(x + 2, y + 1, Fit(value ?? "", boxWidth - 5),
                        value is null ? Tokens.Neutral600 : selected ? Tokens.Accent100 : Tokens.Neutral200);
                    if (value is null && !editing)
                    {
                        screen.Text(x + 2, y + 1, "where `chezmoi source-path` says", Tokens.Neutral600);
                    }

                    if (editing)
                    {
                        screen.Text(end, y + 1, " ", Tokens.Bg, Tokens.Accent300);
                    }

                    y += 3;
                    continue;
            }

            if (selected)
            {
                screen.Shade(inner.X, y - 1, inner.Width, Tokens.Accent900);
            }
        }
    }

    private static void Help(CellBuffer screen, SettingsViewModel settings, Box box)
    {
        if (box.Width < 10 || box.Height < 3)
        {
            return;
        }

        var row = settings.Selected;
        screen.Frame(box.X, box.Y, box.Width, box.Height, false, [Title(row.Label, false)]);
        var inner = box.Inner;
        var lines = Wrap(row.Help, inner.Width - 2).Select(l => new List<Seg> { new(l, Tokens.Neutral200) }).ToList();
        if (row.Backend is { Found: true } backend)
        {
            lines.Add([]);
            lines.Add([new("version  ", Tokens.Neutral600), new(backend.Version!, Tokens.Neutral300)]);
            lines.Add([new("path     ", Tokens.Neutral600), new(Fit(backend.Path, inner.Width - 11), Tokens.Neutral300)]);
        }

        for (var i = 0; i < lines.Count && i < inner.Height; i++)
        {
            screen.Segs(inner.X + 1, inner.Y + i, lines[i], inner.Width - 2);
        }
    }

    internal static string Home(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 0 && path.StartsWith(home, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }
}
