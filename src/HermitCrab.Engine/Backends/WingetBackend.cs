using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks WinGet packages against the WinGet configuration file in two steps, because the spike on a real box
/// showed neither is enough alone:
/// <list type="number">
/// <item><c>winget configure test</c> says, per resource, whether the system matches. It does NOT say why: a
/// missing package and a wrong version read the same.</item>
/// <item>Only if something doesn't match, <c>winget export --include-versions</c> says what's installed, which
/// splits "not in state" into <see cref="ItemState.Missing"/> (absent) and <see cref="ItemState.Drifted"/>
/// (present, at the wrong version).</item>
/// </list>
/// </summary>
public sealed class WingetBackend(string configurationName = "configuration.dsc.yaml") : IBackend
{
    /// <summary>The first <c>configure test</c> on a box downloads the WinGet DSC module from the PowerShell
    /// Gallery, which is slow.</summary>
    public static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan ExportTimeout = TimeSpan.FromMinutes(2);

    public string Name => "winget";

    public bool Handles(CatalogItem item) => item is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Winget };

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var path = BackendResults.Combine(context.SourceDirectory, configurationName, context.Target);
        var yaml = await context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (yaml is null)
        {
            return BackendResults.AllFailed(items, $"No {configurationName} in the spec repo.");
        }

        var configuration = WingetConfigurationParser.Parse(yaml);
        if (configuration.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } broken)
        {
            return BackendResults.AllFailed(items, $"{configurationName} can't be read: {broken}");
        }

        var results = new List<ItemResult>();
        var resources = new List<(CatalogItem Item, WingetPackageResource Resource)>();
        foreach (var item in items)
        {
            var resource = configuration.Packages.FirstOrDefault(p => string.Equals(p.PackageId, item.Id, StringComparison.OrdinalIgnoreCase));
            if (resource is null)
            {
                results.Add(new ItemResult(item, ItemState.CheckFailed,
                    $"Not in {configurationName}, so winget doesn't check it. Add a WinGetPackage resource for it."));
            }
            else if (resource.ResourceId is null)
            {
                results.Add(new ItemResult(item, ItemState.CheckFailed,
                    $"Its WinGetPackage resource in {configurationName} has no `id`, so its verdict can't be found."));
            }
            else
            {
                resources.Add((item, resource));
            }
        }

        if (resources.Count == 0)
        {
            return results;
        }

        var test = await context.Transport.RunAsync(new CommandRequest("winget",
            ["configure", "test", "-f", path, "--accept-configuration-agreements", "--disable-interactivity"])
        {
            WorkingDirectory = context.SourceDirectory,
            Timeout = TestTimeout,
        }, ct).ConfigureAwait(false);

        var verdicts = test.Failure is CliFailure.None or CliFailure.ExitCode
            ? WingetConfigureTest.Parse(test.Stdout + "\n" + test.Stderr)
            : new Dictionary<string, bool>();

        if (verdicts.Count == 0)
        {
            var why = test.Failure is CliFailure.None or CliFailure.ExitCode
                ? $"winget configure test gave no verdicts: {BackendResults.FirstLine(test.Message("no output"))}"
                : BackendResults.Why(test, "winget");
            results.AddRange(BackendResults.AllFailed(resources.Select(r => r.Item), why));
            return results;
        }

        var installed = verdicts.Values.Any(inState => !inState)
            ? await ExportAsync(context, ct).ConfigureAwait(false)
            : null;

        foreach (var (item, resource) in resources)
        {
            results.Add(Judge(item, resource, verdicts, installed));
        }

        return results;
    }

    internal static ItemResult Judge(
        CatalogItem item,
        WingetPackageResource resource,
        IReadOnlyDictionary<string, bool> verdicts,
        IReadOnlyDictionary<string, string>? installed)
    {
        if (!verdicts.TryGetValue(resource.ResourceId!, out var inState))
        {
            return new ItemResult(item, ItemState.CheckFailed, $"winget configure test said nothing about resource `{resource.ResourceId}`.");
        }

        if (inState)
        {
            return new ItemResult(item, ItemState.Ok, "Installed as configured.");
        }

        if (installed is null)
        {
            // configure test was clear that it doesn't match; only the reason is unknown.
            return new ItemResult(item, ItemState.Drifted,
                "Doesn't match the configuration (winget export failed, so missing and wrong-version can't be told apart).");
        }

        if (!installed.TryGetValue(resource.PackageId, out var version))
        {
            return new ItemResult(item, ItemState.Missing, "Not installed.");
        }

        return new ItemResult(item, ItemState.Drifted, resource.Version is { } wanted
            ? $"Installed at {version}; the configuration pins {wanted}."
            : $"Installed at {version}, but winget says it doesn't match the configuration.");
    }

    private static async Task<IReadOnlyDictionary<string, string>?> ExportAsync(CheckContext context, CancellationToken ct)
    {
        var file = BackendResults.Combine(context.Target.TempDirectory, $"hermitcrab-winget-{Guid.NewGuid():N}.json", context.Target);
        try
        {
            var export = await context.Transport.RunAsync(new CommandRequest("winget",
                ["export", "-o", file, "--include-versions", "--accept-source-agreements", "--disable-interactivity"])
            {
                Timeout = ExportTimeout,
            }, ct).ConfigureAwait(false);

            return export.Ok && await context.Transport.ReadFileAsync(file, ct).ConfigureAwait(false) is { } json
                ? WingetExport.Parse(json)
                : null;
        }
        finally
        {
            await context.Transport.DeleteFileAsync(file, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
