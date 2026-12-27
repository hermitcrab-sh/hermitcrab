using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A machine preference is always selected from this fixed list. Neither repository text nor
/// an Undo file can name a program, a key or a value name to run as administrator.</summary>
public sealed class MachineSetting
{
    private MachineSetting(string slug, string title, string key, string name, int on, bool defaultOn, string advice,
        bool permission = false)
    {
        Slot = "windows-" + slug;
        Key = key;
        Name = name;
        Title = title;
        var positive = permission ? "Allowed" : "On";
        var negative = permission ? "Blocked" : "Off";
        if (permission)
        {
            PolicyRead = $"[Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\\{key}', '{name}', $null)";
        }

        Choices = new Dictionary<int, Tweak>
        {
            [1 - on] = Choice(1 - on),
            [on] = Choice(on),
        };

        Tweak Choice(int value)
        {
            var label = value == on ? positive : negative;
            var check = permission
                ? $"exit [int](-not [object]::Equals({PolicyRead}, {value}))"
                : $"exit [int](-not ((Get-ItemProperty 'HKLM:\\{key}' -ErrorAction SilentlyContinue).'{name}' -eq {value}))";
            return new Tweak($"{Slot}-{label.ToLowerInvariant()}", "windows", "Administrator", $"{title} · {label}",
                advice, null, check, "", Choice: label, DefaultChoice: defaultOn ? positive : negative, MachineSlot: Slot);
        }
    }

    // The blur policy uses an inverted flag. Device permissions allow the user to choose.
    private static readonly MachineSetting[] Settings =
    [
        new("long-paths", "Long paths", @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 1, false,
            "Enable long paths for compatible apps working with deep folders. You may need to restart Windows."),
        new("verbose-logon", "Detailed startup and shutdown messages",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "VerboseStatus", 1, false,
            "Turn on to see startup and shutdown progress in detail. Turn off for the usual short messages."),
        new("login-blur", "Sign-in screen blur", @"SOFTWARE\Policies\Microsoft\Windows\System", "DisableAcrylicBackgroundOnLogon", 0, true,
            "Turn off for a clear sign-in background or on to blur it. Organization policies may override this."),
        new("widgets", "Widgets", @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 1, true,
            "Windows 11 Pro or higher. Allow users to choose Widgets or block the board and taskbar entry for everyone.", permission: true),
        new("clipboard-history", "Clipboard history", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowClipboardHistory", 1, true,
            "Windows Pro or higher. Allow users to opt into Win+V history or block it on shared PCs. Ordinary paste still works.", permission: true),
        new("clipboard-sync", "Cross-device clipboard sync", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowCrossDeviceClipboard", 1, true,
            "Windows Pro or higher. Allow users to opt into syncing copied text or block sync to keep it on this PC.", permission: true),
    ];

    internal string Slot { get; }
    internal string Key { get; }
    internal string Name { get; }
    private string Title { get; }
    private string? PolicyRead { get; }
    private Dictionary<int, Tweak> Choices { get; }

    internal static IEnumerable<Tweak> Library => Settings.SelectMany(s => s.Choices.Values);

    // Report an absent policy by its slot alone. A failed read must not look like an unconfigured policy.
    internal static IEnumerable<string> UnconfiguredChecks => Settings.Where(s => s.PolicyRead is not null)
        .Select(s => $"try {{ if ($null -eq {s.PolicyRead}) {{ '{s.Slot}' }} }} catch {{ }}");

    public static bool Matches(SpecItem item, TargetOs os) =>
        os == TargetOs.Windows && item is { Kind: ItemKind.Setting, Apply: null, Stage: null, SetupWait: false, SetupLaunch: null }
        && IsChoice(item.Tweak, item.Check);

    internal static bool IsChoice(string? id, string? check) =>
        id is not null && Library.Any(t => t.Id == id && t.Check == check?.Trim());

    internal string[] Arguments(int? value) => value switch
    {
        null => ["delete", @"HKLM\" + Key, "/v", Name, "/f", "/reg:64"],
        0 or 1 => ["add", @"HKLM\" + Key, "/v", Name, "/t", "REG_DWORD", "/d", value == 1 ? "1" : "0", "/f", "/reg:64"],
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static Task<MachineSettingPlan> PlanAsync(ITransport transport, TargetInfo target, SpecItem item, bool undo) =>
        transport is LocalTransport && OperatingSystem.IsWindows()
            ? PlanAsync(transport, target, item, undo, new WindowsMachineRegistry())
            : Task.FromResult(new MachineSettingPlan("Open HermitCrab on the local Windows desktop."));

    internal static async Task<MachineSettingPlan> PlanAsync(ITransport transport, TargetInfo target, SpecItem item, bool undo, IMachineRegistry registry)
    {
        if (!target.HasDesktopSession || !Matches(item, target.Os))
        {
            return new("This action requires an unchanged built-in setting and a local Windows desktop.");
        }

        var setting = Settings.Single(s => s.Choices.Values.Any(t => t.Id == item.Tweak));
        var (value, choice) = setting.Choices.Single(pair => pair.Value.Id == item.Tweak);
        var file = BackendResults.Combine(SettingUndo.Folder(target), setting.Slot + ".machine", target);
        var saved = await transport.ReadFileAsync(file).ConfigureAwait(false);
        if (saved is not (null or "0" or "1" or "absent"))
        {
            return new($"Can't read the saved value for {setting.Title}. Nothing changed.");
        }

        if (undo && saved is null)
        {
            return new($"No value was saved for {setting.Title} on this PC.");
        }

        var before = registry.Read(setting);
        if (before is not (null or 0 or 1))
        {
            return new($"Unexpected value for {setting.Title}. Nothing changed.");
        }

        int? desired = undo ? saved switch { "1" => 1, "0" => 0, _ => null }
            : value;
        if (desired == before)
        {
            return new($"{setting.Title} is already in that state.");
        }

        var what = !undo ? choice.Title : desired is null ? $"Remove the {setting.Title} override"
            : $"Restore {setting.Choices[desired.Value].Title}";
        return new(what, "reg.exe " + string.Join(' ', setting.Arguments(desired)), async () =>
        {
            if (registry.Read(setting) != before || await transport.ReadFileAsync(file).ConfigureAwait(false) != saved)
            {
                return new("The setting changed. Review it again.");
            }

            if (saved is null)
            {
                await transport.WriteFileAsync(file, before switch { 0 => "0", 1 => "1", _ => "absent" }).ConfigureAwait(false);
            }

            var outcome = await registry.WriteAsync(setting, desired).ConfigureAwait(false);
            if (!outcome.Ok || registry.Read(setting) != desired)
            {
                if (saved is null && registry.Read(setting) == before)
                {
                    await transport.DeleteFileAsync(file).ConfigureAwait(false);
                }

                return new(outcome.Problem ?? "Windows did not keep the requested change. Check policy and try again.");
            }

            if (undo)
            {
                await transport.DeleteFileAsync(file).ConfigureAwait(false);
            }

            return new(null, $"{setting.Title} was {(undo ? "restored" : "applied")} for all users.");
        });
    }
}

public sealed record MachineSettingPlan(string What, string? Command = null, Func<Task<SetupResult>>? Execute = null);
