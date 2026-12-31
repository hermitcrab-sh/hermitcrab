using System.Globalization;
using System.Text;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Shell;

public static class SettingFixPrompt
{
    internal static Question ForSetting(CatalogItem item, SettingFixReview fix, Func<Task> next)
    {
        if (item.Item.SetupWait)
        {
            return new Question("Change this setting by hand", ReviewText(item.Item.Note ?? item.Id), null, null)
            {
                Review = ["Check the setting again after making the change."],
            };
        }

        var commands = ReviewLines([$"Check and verify\n{fix.Check}",
            fix.Change is null ? "Administrator approval is separate." : $"Change with chezmoi\n{fix.Change}"]);
        if (fix.BuiltIn is not { } known)
        {
            return new Question("Review setting commands?", "Custom commands can make other changes. Run only code you trust.",
                "continue", next)
            {
                Review = ["The terminal asks before checking and again before applying.", .. commands],
            };
        }

        var step = fix.Direct ? "Check now, then confirm in the terminal before applying."
            : fix.Administrator ? $"Review the check in the terminal. Changing this for {MachineSetting.Who(item.Item)} needs administrator approval."
            : "The terminal asks before checking and again before applying.";
        var target = SettingDescription(known.Title, " → ");
        return new Question(target, Effect(known), fix.Direct ? "check" : "continue", next)
        {
            Review = [step],
            Details = commands,
        };
    }

    public static string Effect(Tweak known)
    {
        var effect = known.Id == "dock-autohide" ? "The Dock hides when you move the pointer away." : known.Description;
        if (known.Undo?.Restart is { } restart)
        {
            effect += restart == "Dock" ? " The Dock will restart briefly." : $" {restart} will restart.";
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
