using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Settings;

/// <summary>
/// HermitCrab's settings, kept by <see cref="PreferencesService{T}"/> (copied from Avalloy) in its
/// <c>preferences.json</c>, in Avalloy's place for the app (decided 2026-10-29), not the design's
/// <c>~/.config/hermitcrab/config.yaml</c>.
/// Every setting here does something.
/// </summary>
public sealed class HermitCrabPreferences : IPreferencesModel
{
    public const string AppFolder = "HermitCrab";

    /// <summary>Names another folder for <c>preferences.json</c> than the platform's.</summary>
    public const string DirectoryVariable = "HERMITCRAB_PREFS_DIR";

    /// <summary>Metadata for <see cref="PreferencesService{T}"/>, generated at build time: no reflection, so the
    /// settings survive trimming and Native AOT. The file format is the one Avalloy's service wrote either way.</summary>
    public static IJsonTypeInfoResolver JsonResolver => HermitCrabPreferencesJsonContext.Default;

    public StatusPreferences Status { get; set; } = new();

    public void RegisterMutationHandler(PropertyChangedEventHandler handler) => Status.PropertyChanged += handler;

    public void UnregisterMutationHandler(PropertyChangedEventHandler handler) => Status.PropertyChanged -= handler;
}

[JsonSerializable(typeof(HermitCrabPreferences))]
internal sealed partial class HermitCrabPreferencesJsonContext : JsonSerializerContext;

/// <summary>
/// The status screen's settings (design S1). Partial properties, not <c>[ObservableProperty]</c> fields: the JSON
/// source generator can't see properties another generator writes, so with fields it would save <c>{}</c>.
/// </summary>
public sealed partial class StatusPreferences : ObservableObject
{
    public StatusPreferences()
    {
        CheckOnLaunch = true;
        ConfirmFixAll = true;
        DisabledBackends = [];
    }

    /// <summary>"Run all checks on launch": otherwise the screen shows the fleet file's last results until R.</summary>
    [ObservableProperty]
    public partial bool CheckOnLaunch { get; set; }

    /// <summary>"Confirm before Fix all".</summary>
    [ObservableProperty]
    public partial bool ConfirmFixAll { get; set; }

    /// <summary>"Show ok items expanded".</summary>
    [ObservableProperty]
    public partial bool ShowOkExpanded { get; set; }

    /// <summary>"Group status by".</summary>
    [ObservableProperty]
    public partial GroupBy GroupBy { get; set; }

    /// <summary>"Commit manual ticks to fleet/&lt;host&gt;.yaml". Off unless asked for, unlike the design: it writes to the
    /// user's git history (decided 2026-11-08).</summary>
    [ObservableProperty]
    public partial bool CommitTicks { get; set; }

    /// <summary>The backends unticked in the Backends table, by name. Off rather than on, so a backend added later
    /// starts on. Replaced whole, so the change is seen and saved.</summary>
    [ObservableProperty]
    public partial string[] DisabledBackends { get; set; }

    /// <summary>The spec repo, when it isn't where chezmoi says (<c>chezmoi source-path</c>). <c>--source</c>
    /// still wins.</summary>
    [ObservableProperty]
    public partial string? SpecRepo { get; set; }
}
