using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Avalloy.Preferences;
using CommunityToolkit.Mvvm.ComponentModel;

namespace HermitCrab.Ui.Settings;

/// <summary>
/// HermitCrab's settings, kept by Avalloy's <see cref="PreferencesService{T}"/> in its <c>preferences.json</c>,
/// in Avalloy's place for the app (decided 2026-10-29), not the design's <c>~/.config/hermitcrab/config.yaml</c>.
/// Every setting here does something; the design's "group by kind/backend" and "commit ticks" wait until they do.
/// </summary>
public sealed class HermitCrabPreferences : IPreferencesModel
{
    public const string AppFolder = "HermitCrab";

    /// <summary>Names another folder for <c>preferences.json</c> than the platform's.</summary>
    public const string DirectoryVariable = "HERMITCRAB_PREFS_DIR";

    /// <summary>Metadata for <see cref="PreferencesService{T}"/>, generated at build time: no reflection, so the
    /// settings survive trimming and Native AOT. The file format is Avalloy's either way.</summary>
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

    /// <summary>The spec repo, when it isn't where chezmoi says (<c>chezmoi source-path</c>). <c>--source</c>
    /// still wins.</summary>
    [ObservableProperty]
    public partial string? SpecRepo { get; set; }
}
