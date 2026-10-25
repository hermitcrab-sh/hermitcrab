using System.Text.Json;
using System.Text.RegularExpressions;

namespace HermitCrab.Engine.Backends;

/// <summary>Reads <c>winget configure test</c> output: one verdict per resource, keyed by the resource's id.
/// Real output is in tests/…/Fixtures/winget.</summary>
public static partial class WingetConfigureTest
{
    private const string InState = "System is in the described configuration state.";
    private const string NotInState = "System is not in the described configuration state.";

    // "WinGetPackage [git]" at the start of a line: a resource header. The output names each resource twice,
    // once with its details and once with its verdict; only the second is followed by a verdict line.
    [GeneratedRegex(@"^\S+ \[(?<id>[^\]]+)\]\s*$")]
    private static partial Regex Header();

    /// <summary>Resource id → whether the system is in that resource's described state.</summary>
    public static IReadOnlyDictionary<string, bool> Parse(string output)
    {
        var verdicts = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string? current = null;

        foreach (var raw in output.Split('\n'))
        {
            if (Header().Match(raw.TrimEnd('\r')) is { Success: true } header)
            {
                current = header.Groups["id"].Value;
                continue;
            }

            // The final summary line is the same text unindented, after the last resource. Only indented
            // verdicts belong to a resource.
            if (current is null || raw.Length == 0 || !char.IsWhiteSpace(raw[0]))
            {
                continue;
            }

            switch (raw.Trim())
            {
                case InState:
                    verdicts[current] = true;
                    break;
                case NotInState:
                    verdicts[current] = false;
                    break;
            }
        }

        return verdicts;
    }
}

/// <summary>Reads the JSON file <c>winget export --include-versions</c> writes: what's installed, at which version.
/// Versions are text, not always numbers ("&gt; 1.8.10").</summary>
public static class WingetExport
{
    /// <summary>Package id → installed version (empty when the export has none). Null when the JSON isn't an export.</summary>
    public static IReadOnlyDictionary<string, string>? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("Sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources.EnumerateArray())
            {
                if (!source.TryGetProperty("Packages", out var packages) || packages.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var package in packages.EnumerateArray())
                {
                    if (package.TryGetProperty("PackageIdentifier", out var id) && id.GetString() is { Length: > 0 } packageId)
                    {
                        installed[packageId] = package.TryGetProperty("Version", out var v) ? v.GetString() ?? "" : "";
                    }
                }
            }

            return installed;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
