using System.Reflection;
using Avalloy.Preferences;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Consolonia;
using Consolonia.Themes;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;

namespace HermitCrab.Tui;

internal static class Program
{
    /// <summary>The spec repo named by <c>--source DIR</c>, or null to ask chezmoi.</summary>
    internal static string? Source { get; private set; }

    private static int Main(string[] args)
    {
        switch (args)
        {
            case []:
                break;
            case ["--source", var dir]:
                Source = dir;
                break;
            default:
                Console.Error.WriteLine("usage: hermitcrab-tui [--source DIR]");
                return 2;
        }

        AppBuilder.Configure<TuiApp>()
            .UseConsolonia()
            .UseAutoDetectedConsole()
            .LogToException()
            .StartWithConsoleLifetime(args);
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
        Styles.Add(new ModernTheme());
        ApplyTheme(this);
        lifetime.MainWindow = new TuiWindow(new LocalTransport(), Program.Source);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Load the theme preset with Avalloy's own machinery and cascade its tokens into the resources.</summary>
    internal static void ApplyTheme(Application app)
    {
        var catalog = PresetCatalog.Load(Assembly.GetExecutingAssembly(), "HermitCrab.Tui.Themes");
        var theme = catalog.GetTheme(ThemeName) ?? throw new InvalidOperationException($"Theme preset {ThemeName} isn't embedded.");
        var schema = new TokenSchema(theme.Tokens.Keys.ToDictionary(k => k, _ => TokenKind.Color));
        ResourceCascade.For(app.Resources, schema).ApplyTheme(theme);
    }
}
