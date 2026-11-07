using System.Reflection;
using Avalloy.Preferences;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Consolonia;
using Consolonia.Themes;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Tui;

/// <summary>Opens the TUI. <c>hermitcrab</c> with no command calls this.</summary>
public static class TuiHost
{
    /// <summary>The spec repo named by <c>--source DIR</c>, or null to ask chezmoi.</summary>
    internal static string? Source { get; private set; }

    /// <summary>Run the TUI in this terminal until the user quits. Returns the exit code.</summary>
    public static int Run(string? source)
    {
        Source = source;

        // Claim the UI thread before Consolonia starts. A GUI terminal settles its size while we start, and
        // Consolonia's resize handler posts to Dispatcher.UIThread from a background thread. If that gets there
        // first, the background thread owns the dispatcher, and creating the window on this one throws.
        // Seen in Ghostty, 2026-11-01; tests/e2e/tui-answering-terminal.py reproduces it.
        _ = Dispatcher.UIThread;

        AppBuilder.Configure<TuiApp>()
            .UseConsolonia()
            .UseAutoDetectedConsole()
            .LogToException()
            .StartWithConsoleLifetime([]);
        return 0;
    }
}

internal sealed class TuiApp : Application
{
    /// <summary>The theme preset every color comes from.</summary>
    public const string ThemeName = "hermitcrab-nocturne";

    public override void OnFrameworkInitializationCompleted()
    {
        var lifetime = (ConsoloniaLifetime)ApplicationLifetime!;
        ApplyLook(this);
        // Avalloy's place for an app's settings: the platform's config folder, unless HERMITCRAB_PREFS_DIR names
        // another (the test scripts use it, since that folder doesn't follow a throwaway HOME).
        var prefs = new PreferencesService<HermitCrabPreferences>(
            PreferencesLocation.Resolve([], HermitCrabPreferences.AppFolder, HermitCrabPreferences.DirectoryVariable),
            HermitCrabPreferences.JsonResolver);
        prefs.Initialize();
        // HERMITCRAB_TUI=xaml opens the screens rebuilt as Consolonia XAML (Views/); the cell renderer stays the
        // default until the cut-over.
        lifetime.MainWindow = Environment.GetEnvironmentVariable("HERMITCRAB_TUI") == "xaml"
            ? new Views.Shell.ShellWindow(new LocalTransport(), TuiHost.Source, prefs)
            : new TuiWindow(new LocalTransport(), TuiHost.Source, prefs);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Consolonia's theme, HermitCrab's shared styles (Styles/HermitCrab.axaml) and the theme preset.</summary>
    internal static void ApplyLook(Application app)
    {
        app.Styles.Add(new ModernTheme());
        app.Styles.Add(new Styles.HermitCrabStyles());
        ApplyTheme(app);
    }

    /// <summary>Load the theme preset with Avalloy's own machinery and cascade its tokens into the resources.</summary>
    internal static void ApplyTheme(Application app)
    {
        var catalog = PresetCatalog.Load(Assembly.GetExecutingAssembly(), "HermitCrab.Tui.Themes");
        var theme = catalog.GetTheme(ThemeName) ?? throw new InvalidOperationException($"Theme preset {ThemeName} isn't embedded.");
        var schema = new TokenSchema(theme.Tokens.Keys.ToDictionary(k => k, _ => TokenKind.Color));
        ResourceCascade.For(app.Resources, schema).ApplyTheme(theme);

        // Consolonia's controls colour themselves from a palette of its own (ThemeChooserBackgroundBrush and the
        // rest, in Modern's ThemeDictionaries). The application's resources are looked up before the theme's, so
        // naming each of them after a token here makes every Consolonia control HermitCrab's colours, including
        // the ones Styles/Controls.axaml doesn't restyle (scroll bars, check boxes, menus).
        foreach (var (consolonia, token) in ConsoloniaPalette)
        {
            app.Resources[consolonia] = app.Resources[token];
        }
    }

    /// <summary>Consolonia's palette keys and the token each one becomes. The shade brushes are left as
    /// Consolonia's: they're translucent, and no token is.</summary>
    internal static IReadOnlyList<(string Consolonia, string Token)> ConsoloniaPalette { get; } =
    [
        ("ThemeForegroundBrush", "Hc.Text"),
        ("ThemeBackgroundBrush", "Hc.Bg"),
        ("ThemeAlternativeBackgroundBrush", "Hc.Surface"),
        ("ThemeBorderBrush", "Hc.Neutral800"),
        ("ThemeChooserBackgroundBrush", "Hc.Accent900"),
        ("ThemeChooserForegroundBrush", "Hc.Accent100"),
        ("ThemeActionBackgroundBrush", "Hc.Accent800"),
        ("ThemeSelectionBackgroundBrush", "Hc.Neutral900"),
        ("ThemeSelectionForegroundBrush", "Hc.Neutral200"),
        ("ThemeHighlightForegroundBrush", "Hc.Accent300"),
        ("ThemeHighlightForegroundBrush2", "Hc.Accent200"),
        ("ThemeNoDisturbBrush", "Hc.Neutral600"),
        ("ThemeErrorBrush", "Hc.MissingFg"),
    ];
}
