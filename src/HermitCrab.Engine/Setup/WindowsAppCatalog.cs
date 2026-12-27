using System.Text.Json;
using System.Text.Json.Serialization;

namespace HermitCrab.Engine.Setup;

internal sealed record WindowsApp(string Category, string Title, string[] Names, string? Warning = null, bool Manual = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WindowsApp[]))]
internal sealed partial class WindowsAppJsonContext : JsonSerializerContext;

internal static class WindowsAppCatalog
{
    internal static readonly IReadOnlyList<WindowsApp> Apps = Load();

    private static WindowsApp[] Load()
    {
        using var stream = typeof(WindowsAppCatalog).Assembly.GetManifestResourceStream("HermitCrab.Engine.Setup.windows-apps.json")!;
        return JsonSerializer.Deserialize(stream, WindowsAppJsonContext.Default.WindowsAppArray)!;
    }

    private static readonly Dictionary<string, WindowsApp> ByName = Apps
        .SelectMany(app => app.Names.Select(name => (name, app)))
        .ToDictionary(pair => pair.name, pair => pair.app, StringComparer.OrdinalIgnoreCase);

    // Upstream has some partial names. Match a complete package name only, never a substring or wildcard.
    // Keep the publisher in the saved identity even for apps with several editions.
    internal static WindowsApp? Find(string family)
    {
        var split = family.IndexOf('_');
        if (split <= 0 || !family[..split].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')
            || family.Length != split + 14 || !family[(split + 1)..].All(char.IsAsciiLetterOrDigit)
            || !ByName.TryGetValue(family[..split], out var app))
        {
            return null;
        }

        var name = family[..split];
        var publisher = family[(split + 1)..];
        if (name.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase))
        {
            return publisher.Equals("cw5n1h2txyewy", StringComparison.OrdinalIgnoreCase) ? app : null;
        }

        if (name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || name.Equals("MSTeams", StringComparison.OrdinalIgnoreCase))
        {
            return publisher.Equals("8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase) ? app : null;
        }

        if (name.Equals("Clipchamp.Clipchamp", StringComparison.OrdinalIgnoreCase)
            && !publisher.Equals("yxz26nhyzhsrt", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return app;
    }
}
