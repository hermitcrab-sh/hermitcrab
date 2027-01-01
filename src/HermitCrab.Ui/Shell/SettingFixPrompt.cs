using System.Globalization;
using System.Text;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Shell;

public sealed record SettingSection(string Heading, string Text);

public sealed record SettingReview(IReadOnlyList<SettingSection> Summary, IReadOnlyList<SettingSection> Details,
    IReadOnlyList<SettingSection> Commands);

public static class SettingFixPrompt
{
    internal static Question AutomaticSetting(SettingFixReview fix, Func<Task> apply)
    {
        var known = fix.BuiltIn!;
        var effect = new SettingSection("If needed", Effect(known, "\n"));
        var check = new SettingSection("Before the change", "HermitCrab checks first and skips the change if already set.");
        var after = new SettingSection("After the change", "HermitCrab checks again." +
            (known.Undo is null ? "" : " Undo restores the first saved value."));
        return new Question(ActionTitle(known), effect.Text, "fix", apply)
        {
            Setting = new([effect], [check, effect, after], TechnicalReview(fix)),
        };
    }

    internal static Question UndoSetting(SavedSettingReview saved, Func<Task> restore, string? notice)
    {
        var plan = saved.Plan;
        var name = SettingDescription(saved.Setting.BuiltIn!.Title).Split(" · ", 2)[0];
        var restart = plan.Restart is { } command ? $"\n{command.Arguments[0]} will restart." : "";
        var effect = new SettingSection("Restore on this machine", ReviewText(plan.What) + restart +
            (notice is null ? "" : $"\n{notice}"));
        var after = new SettingSection("After Undo", "The profile stays unchanged. This row may show drift again.");
        var commands = new SettingSection("Restore", ReviewText(string.Join('\n', plan.Shown.Select(c => c.Display))));
        return new Question($"Undo {name}?", effect.Text, "undo", restore)
        {
            Setting = new([effect], [effect, after], [commands, new("Check against profile", ReviewText(saved.Setting.Check))]),
        };
    }

    internal static Question ForSetting(CatalogItem item, SettingFixReview fix, Func<Task> next)
    {
        if (item.Item.SetupWait)
        {
            return new Question("Change this setting by hand", ReviewText(item.Item.Note ?? item.Id), null, null)
            {
                Review = ["Check the setting again after making the change."],
            };
        }

        if (fix.BuiltIn is not { } known)
        {
            var commands = ReviewLines([$"Check and verify\n{fix.Check}",
                fix.Change is null ? "Administrator approval is separate." : $"Change with chezmoi\n{fix.Change}"]);
            return new Question("Review setting commands?", "Custom commands can make other changes. Run only code you trust.",
                "continue", next)
            {
                Review = ["The terminal asks before checking and again before applying.", .. commands],
            };
        }

        var step = "The terminal asks before checking and again before applying.";
        if (fix.Administrator)
        {
            step += $"\nChanging this for {MachineSetting.Who(item.Item)} needs administrator approval.";
        }
        var check = new SettingSection("Review in the terminal", step);
        var effect = new SettingSection("Only if you confirm", Effect(known, "\n"));
        var after = new SettingSection("After the change", "HermitCrab checks again." +
            (known.Undo is not null || fix.Administrator ? " Undo restores the first saved value." : ""));
        return new Question(SettingDescription(known.Title, " → "), effect.Text, "review", next)
        {
            Setting = new([check, effect], [check, effect, after], TechnicalReview(fix)),
        };
    }

    private static List<SettingSection> TechnicalReview(SettingFixReview fix)
    {
        var sections = new List<SettingSection> { new("Check and verify", ReviewText(fix.Check)) };
        if (fix.ExpectedOutput is { } expected)
        {
            sections.Add(new("Expected output", ReviewText(expected)));
        }
        sections.Add(fix.Change is { } change ? new("Change script · chezmoi", ReviewText(change))
            : new("Administrator approval", "The terminal shows the command before asking for approval."));
        return sections;
    }

    public static string Effect(Tweak known, string separator = " ")
    {
        var effect = known.Id == "dock-autohide" ? "The Dock hides when you move the pointer away." : known.Description;
        if (known.Undo?.Restart is { } restart)
        {
            effect += separator + (restart == "Dock" ? "The Dock will restart briefly." : $"{restart} will restart.");
        }
        return effect;
    }

    public static string ActionTitle(Tweak setting)
    {
        var parts = SettingDescription(setting.Title).Split(" · ", 2);
        return parts switch
        {
            [var name, "On"] => $"Turn on {name}?",
            [var name, "Off"] => $"Turn off {name}?",
            [var name, var value] => $"Set {name} to {value}?",
            _ => $"Apply {setting.Title}?",
        };
    }

    public static string[] ReviewLines(IEnumerable<string> lines) =>
        [.. lines.SelectMany(line => ReviewText(line).Split('\n'))];

    // Normalize ordinary whitespace only. Stripping an escape sequence can swallow later lines of a script.
    public static string ReviewText(string text)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\t", "    ", StringComparison.Ordinal);
        var visible = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value != '\n' && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                visible.Append($"<U+{rune.Value:X4}>");
            }
            else
            {
                visible.Append(rune);
            }
        }
        return visible.ToString();
    }

    // Use the reviewed title, including the value from that version of the definition.
    internal static string SettingDescription(string title, string separator = " · ")
    {
        var parts = title.Split([" · ", ": "], 2, StringSplitOptions.None);
        if (parts.Length != 2)
        {
            return title;
        }
        var name = parts[0] switch
        {
            "Delay until repeat" => "Keyboard repeat delay",
            "Autohide" => "Dock auto-hide",
            _ => parts[0],
        };
        var value = parts[1] switch { "true" => "On", "false" => "Off", _ => parts[1] };
        return $"{name}{separator}{value}";
    }
}
