using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A known OS setting: what to run to see whether it's in place, and to put it there.</summary>
/// <param name="Id">A name for it in the spec.</param>
/// <param name="Os"><c>macos</c> or <c>windows</c>.</param>
/// <param name="Category">The heading it's listed under.</param>
/// <param name="Title">What it is, with the value it sets.</param>
/// <param name="Description">What it does, in its source's words.</param>
/// <param name="Tested">The newest OS version its source says it was tested on, when it says.</param>
/// <param name="Check">A command that exits 0 when it's in place.</param>
/// <param name="Set">A command that puts it in place.</param>
/// <param name="Undo">What it writes, as data, for saving the value before it's set and putting it back (<see cref="SettingUndo"/>).</param>
/// <param name="Choice">The value named by this choice in a local setting's choices (Windows or macOS).</param>
/// <param name="DefaultChoice">The choice that is the OS's usual default (Windows 11's, or macOS's), the same for each of the setting's choices.</param>
/// <param name="MachineSlot">Only for built-in administrator actions. No editable set script.</param>
public sealed record Tweak(string Id, string Os, string Category, string Title, string Description, string? Tested, string Check, string Set,
    TweakUndo? Undo = null, string? Choice = null, string? DefaultChoice = null, string? MachineSlot = null)
{
    public string Slot => MachineSlot ?? Undo?.Slot ?? Id;
}

/// <summary>What a tweak writes, so the value before it can be saved and put back.</summary>
/// <param name="Slot">The name the previous value is saved under: tweaks that write the same thing share it.</param>
/// <param name="Domain">macOS: the <c>defaults</c> domain.</param>
/// <param name="Key">macOS: the key in it.</param>
/// <param name="CurrentHost">macOS: written with <c>-currentHost</c>.</param>
/// <param name="Restart">macOS: the app its <c>set</c> restarts (<c>killall Finder</c>) so the value takes effect, best effort: with
/// nobody logged in it isn't running, which fails neither the set nor the undo. Null for none.</param>
/// <param name="Registry">Windows: each registry value it writes.</param>
public sealed record TweakUndo(string Slot, string? Domain = null, string? Key = null, bool CurrentHost = false, string? Restart = null, IReadOnlyList<RegistryValue>? Registry = null);

/// <summary>One registry value a Windows tweak writes.</summary>
/// <param name="Path">The key, as PowerShell names it: <c>HKCU:\Software\…</c>.</param>
/// <param name="Name">The value's name.</param>
/// <param name="Type"><c>DWord</c> or <c>String</c>.</param>
/// <param name="Original">Fallback for Undo without a snapshot. The local default or WinUtil's original value, null for removal.</param>
public sealed record RegistryValue(string Path, string Name, string Type, string? Original);

internal sealed record TweakFile(IReadOnlyList<Tweak> Tweaks);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TweakFile))]
internal sealed partial class TweakJsonContext : JsonSerializerContext;

/// <summary>The tweaks that ship with HermitCrab (<c>tools/update-tweaks.py</c> generates the file).</summary>
public static class TweakCatalog
{
    private static readonly Lazy<IReadOnlyList<Tweak>> All = new(() =>
    {
        using var stream = typeof(TweakCatalog).Assembly.GetManifestResourceStream("HermitCrab.Engine.Setup.tweaks.json")!;
        return JsonSerializer.Deserialize(stream, TweakJsonContext.Default.TweakFile)!.Tweaks;
    });

    /// <summary>The tweaks for <paramref name="os"/>; none yet for Linux.</summary>
    public static IReadOnlyList<Tweak> For(TargetOs os)
    {
        var name = os.ToString().ToLowerInvariant();
        return [.. All.Value.Where(t => t.Os == name)];
    }

    /// <summary>The picker adds administrator actions to the ordinary script-backed catalog on Windows.</summary>
    public static IReadOnlyList<Tweak> LibraryFor(TargetOs os) =>
        os == TargetOs.Windows ? [.. For(os), .. MachineSetting.Library] : For(os);

    /// <summary>The tweak <paramref name="setting"/> was added from: the add screen records its id (<c>tweak:</c>) when it
    /// adds one from the library. Null for a setting written by hand, even one that reuses a library check, and for one
    /// whose check no longer is that tweak's, since then it may not be the same setting any more.</summary>
    public static Tweak? ForSetting(SpecItem setting, TargetOs os) =>
        setting.Kind == ItemKind.Setting && setting.Tweak is { Length: > 0 } id
        && LibraryFor(os).FirstOrDefault(t => t.Id == id) is { } tweak
        && string.Equals(tweak.Check, setting.Check?.Trim(), StringComparison.Ordinal)
            ? tweak
            : null;

    /// <summary>Every word of <paramref name="query"/> appears in the tweak's category, title or description.</summary>
    public static bool Matches(Tweak tweak, string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            tweak.Category.Contains(word, StringComparison.OrdinalIgnoreCase)
            || tweak.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
            || tweak.Description.Contains(word, StringComparison.OrdinalIgnoreCase));
}
