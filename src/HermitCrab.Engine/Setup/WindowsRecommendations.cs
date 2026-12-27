namespace HermitCrab.Engine.Setup;

/// <summary>HermitCrab's reversible subset of Raphire/Win11Debloat's DefaultSettings.json.
/// Resolve these unversioned ids against the latest choices in TweakCatalog.LibraryFor when adding.</summary>
public static class WindowsRecommendations
{
    public const string Revision = "3d9cf0438b3a9e09cf2d86bd78e9cc974913a1d3";

    public static IReadOnlyList<string> TweakIds { get; } =
    [
        // DisableTelemetry
        "windows-advertising-id-off", "windows-tailored-experiences-off", "windows-online-speech-off",
        "windows-input-diagnostics-off", "windows-input-personalization-off", "windows-app-tracking-off",
        "windows-feedback-frequency-never", "windows-language-sharing-off", "windows-diagnostic-data-minimum",
        "windows-publish-activities-off", "windows-upload-activities-off", "windows-feedback-prompts-off",
        "windows-application-telemetry-off", "windows-edge-personalization-off", "windows-edge-diagnostics-off",

        // DisableSuggestions
        "windows-welcome-off", "windows-start-suggestions-off", "windows-tips-off",
        "windows-settings-suggestions-off", "windows-settings-notifications-off", "windows-finish-setup-off",
        "windows-sync-provider-ads-off", "windows-promoted-apps-off", "windows-suggestion-toasts-off",
        "windows-mobility-off", "windows-start-account-notifications-off", "windows-backup-reminders-off",
        "windows-share-promotions-off", "windows-copilot-pin-prompt-off", "windows-get-started-off",
        "windows-personalized-sites-off",

        // DisableEdgeAds
        "windows-edge-new-tab-feed-off", "windows-edge-top-sites-off", "windows-edge-shopping-off",
        "windows-edge-tab-services-off", "windows-edge-error-pages-off", "windows-edge-feedback-off",
        "windows-edge-recommendations-off", "windows-edge-donations-off", "windows-edge-first-run-off",
        "windows-edge-rewards-off", "windows-edge-default-browser-off", "windows-edge-default-campaign-off",
        "windows-edge-spotlight-off", "windows-edge-acrobat-off",

        // DisableLockscreenTips, DisableBing, DisableStoreSearchSuggestions
        "windows-lock-screen-tips-off", "windows-search-suggestions-off", "windows-bing-search-off", "windows-cortana-off",
        "windows-cortana-consent-off", "windows-store-suggestions-off",

        // DisableCopilot, DisableRecall, DisableAISvcAutoStart
        "windows-copilot-off", "windows-copilot-user-off", "windows-copilot-device-off", "windows-recall-pin-hidden",
        "windows-click-to-do-off",
        "windows-click-to-do-device-off", "windows-ai-service-manual",

        // DisableWidgets, HideChat, ShowKnownFileExt, Hide3dObjects, DisableModernStandbyNetworking
        "windows-widgets-blocked", "windows-chat-hidden", "windows-meet-now-hidden", "windows-file-extensions-shown", "windows-3d-objects-hidden",
        "windows-standby-ac-disconnected", "windows-standby-dc-disconnected",
    ];

    public static IReadOnlyList<string> Notes { get; } =
    [
        "For a one-time restore point, open Create a restore point in Windows and choose Create before applying changes. HermitCrab won't create one.",
        "Device settings and account policies need individual administrator approval. Windows may ignore policies depending on edition, build or hardware. Some changes need a restart.",
        "This limits diagnostics and suggestions, including online speech, app tracking and backup reminders. Telemetry services and scheduled tasks stay unchanged.",
        "Widgets uses a blocking policy. No apps are removed, and Copilot's shell extension and Store database permissions stay unchanged.",
        "Recall pinning and Click to Do are turned off. Snapshot policies are skipped because Windows can delete existing snapshots.",
        "Chat and hiding 3D Objects target older builds. AI service startup requires an existing automatic service. Standby network policies only affect PCs with Modern Standby.",
    ];
}
