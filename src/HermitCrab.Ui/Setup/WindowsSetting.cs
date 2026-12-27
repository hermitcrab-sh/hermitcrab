using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Setup;

/// <summary>Picker copy for a Windows preference. Its usual Windows 11 default is separate from
/// WinUtil's rollback value. Choices share the same slot even when search hides one of them.</summary>
internal sealed record WindowsSetting(string Category, string Name, string Default, string On, string? Off, string Advice)
{
    internal static readonly string[] Sections =
    [
        "Desktop & appearance", "Start & taskbar", "File Explorer", "Privacy & tracking", "AI & Copilot",
        "Ads & recommendations", "Apps & defaults", "System & performance", "Updates & security", "Input & accessibility",
    ];

    internal static string Section(Tweak tweak)
    {
        if (Sections.Contains(tweak.Category, StringComparer.OrdinalIgnoreCase))
        {
            return Sections.First(s => s.Equals(tweak.Category, StringComparison.OrdinalIgnoreCase));
        }

        return tweak.Slot switch
        {
            "windows-login-blur" => Sections[0],
            "windows-widgets" => Sections[1],
            "windows-settings-home-page" => Sections[6],
            "windows-clipboard-sync" or "windows-clipboard-history" => Sections[3],
            _ => tweak.Category switch
            {
                "Appearance" or "Multitasking" or "Desktop" => Sections[0],
                "Taskbar" or "Start" or "Search" => Sections[1],
                "Office" or "Apps" or "Settings" => Sections[6],
                "Mouse" or "Accessibility" or "Input" => Sections[9],
                _ => Sections[7],
            },
        };
    }

    internal static string Aliases(Tweak tweak, string category)
    {
        var keywords = category == Sections[3] ? "spyware telemetry diagnostics tracking"
            : category == Sections[5] ? "ads advertising promotions suggestions" : "";
        if (tweak.Slot.Contains("advertising") || tweak.Slot.Contains("tailored"))
        {
            keywords += " ads advertising";
        }

        if (tweak.Slot is "windows-bing-search" or "windows-search-suggestions" or "windows-cortana" or "windows-cortana-consent")
        {
            keywords += " bing web search";
        }

        return tweak.MachineSlot is null ? keywords : keywords + " administrator policy";
    }

    public static Tweak Describe(Tweak tweak)
    {
        if (tweak.Choice is not null || For(tweak) is not { } setting)
        {
            return tweak;
        }

        var choice = tweak.Id.EndsWith("-off", StringComparison.Ordinal) ? setting.Off ?? "Off" : setting.On;
        return tweak with
        {
            Category = setting.Category,
            Title = $"{setting.Name} · {choice}",
            Choice = choice,
            DefaultChoice = setting.Default,
            // Retain WinUtil's wording for searches such as "task view off".
            Description = $"{tweak.Title} {tweak.Description}",
        };
    }

    public static WindowsSetting? For(Tweak tweak) => tweak.Undo?.Slot switch
    {
        "windows-game-mode" => new("Gaming", "Game Mode", "On", "On", "Off",
            "Turn on to prioritize games. Try off if other apps stutter while you play."),
        "windows-mouse-acceleration" => new("Mouse", "Mouse acceleration", "Accelerated", "Accelerated", "Constant",
            "Acceleration moves farther on fast swipes. Constant speed gives repeatable movement."),
        "windows-scrollbars" => new("Accessibility", "Scrollbars", "Auto-hide", "Always visible", "Auto-hide",
            "Keep scrollbars visible to see your position at a glance. Auto-hide reduces clutter."),
        "windows-bing-search" => new("Search", "Bing in Start search", "Varies", "On", "Off",
            "Choose on for web results or off for local searches. Newer builds may ignore this preference."),
        "windows-sticky-keys" => new("Accessibility", "Sticky Keys", "Off", "Off with feedback", "Off without feedback",
            "Both disable the Shift shortcut. Feedback also allows modifier locking if you later enable Sticky Keys."),
        "windows-battery-percentage" => new("Taskbar", "Battery percentage", "Hidden", "Shown", null,
            "Show the remaining charge as a number on supported laptops without hovering over the icon."),
        "windows-taskbar-search" => new("Taskbar", "Search", "Search box", "Icon only", "Hidden",
            "Keep the icon for mouse access. Hide it to save space if you use Win+S."),
        "windows-task-view" => new("Taskbar", "Task View button", "Shown", "Shown", "Hidden",
            "Show the button to switch desktops with the mouse. Hide it if you use Win+Tab."),
        "windows-window-snapping" => new("Multitasking", "Window snapping", "On", "On", "Off",
            "Turn on to tile windows at screen edges. Turn off for free placement near the edges."),
        "windows-end-task-on-taskbar" => new("Taskbar", "End task on right-click", "Hidden", "Shown", null,
            "Show a shortcut to force quit frozen apps. Ending a task can discard unsaved work."),
        _ => null,
    };
}
