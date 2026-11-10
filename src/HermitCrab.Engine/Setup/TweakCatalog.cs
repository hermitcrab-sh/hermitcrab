using System.Text.Json;
using System.Text.Json.Serialization;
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
public sealed record Tweak(string Id, string Os, string Category, string Title, string Description, string? Tested, string Check, string Set);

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

    /// <summary>Every word of <paramref name="query"/> appears in the tweak's category, title or description.</summary>
    public static bool Matches(Tweak tweak, string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            tweak.Category.Contains(word, StringComparison.OrdinalIgnoreCase)
            || tweak.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
            || tweak.Description.Contains(word, StringComparison.OrdinalIgnoreCase));
}
