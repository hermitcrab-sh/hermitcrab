using System.ComponentModel;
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

    public StatusPreferences Status { get; set; } = new();

    public void RegisterMutationHandler(PropertyChangedEventHandler handler) => Status.PropertyChanged += handler;

    public void UnregisterMutationHandler(PropertyChangedEventHandler handler) => Status.PropertyChanged -= handler;
}

/// <summary>The status screen's settings (design S1).</summary>
public sealed partial class StatusPreferences : ObservableObject
{
    /// <summary>"Run all checks on launch": otherwise the screen shows the fleet file's last results until R.</summary>
    [ObservableProperty]
    private bool _checkOnLaunch = true;

    /// <summary>"Confirm before Fix all".</summary>
    [ObservableProperty]
    private bool _confirmFixAll = true;

    /// <summary>"Show ok items expanded".</summary>
    [ObservableProperty]
    private bool _showOkExpanded;

    /// <summary>The spec repo, when it isn't where chezmoi says (<c>chezmoi source-path</c>). <c>--source</c>
    /// still wins.</summary>
    [ObservableProperty]
    private string? _specRepo;
}
