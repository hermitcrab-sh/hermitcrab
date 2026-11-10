using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Backends;

internal static class BackendTestKit
{
    public const string Repo = "/repo";

    public static CheckContext Context(FakeTransport transport, FleetState? fleet = null) =>
        new(transport, transport.Target, Repo, fleet ?? new FleetState(transport.Target.Hostname));

    public static CatalogItem Item(SpecItem item, NativeEntry? native = null) => new(item, native) { InSpec = true };

    public static IReadOnlyList<CatalogItem> BuildCatalog(string specYaml, params NativeSource[] sources) =>
        ItemCatalog.Build(SpecLoader.Parse(specYaml).Spec ?? throw new AssertFailedException("spec didn't parse"), sources).Items;

    public static Dictionary<string, (ItemState State, string Summary)> ById(IEnumerable<ItemResult> results) =>
        results.ToDictionary(r => r.Id, r => (r.State, r.Summary));
}

/// <summary>A <see cref="FakeTransport"/> whose commands matching <c>hang</c> never answer until they're cancelled, for
/// checking that a backend neither waits on nor abandons an optional command.</summary>
internal sealed class HangingTransport(FakeTransport inner, Func<CommandRequest, bool> hang) : ITransport
{
    /// <summary>A hanging command's token was cancelled: whoever started it stopped it.</summary>
    public bool HungCommandCancelled { get; private set; }

    public Task<TargetInfo> DescribeAsync(CancellationToken ct = default) => inner.DescribeAsync(ct);

    public async Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default)
    {
        if (!hang(request))
        {
            return await inner.RunAsync(request, ct);
        }

        // Set by the cancellation itself, not after the delay unwinds: a backend's awaited CancelAsync waits for its
        // callbacks, so the flag is true by the time the backend returns. A catch could run after the assertion.
        using var _ = ct.Register(() => HungCommandCancelled = true);
        await Task.Delay(Timeout.Infinite, ct);
        return default;
    }

    /// <summary>Make file reads fail as a permission error does, except the spec repo's own files.</summary>
    public bool ReadThrows { get; init; }

    public Task<string?> ReadFileAsync(string path, CancellationToken ct = default) =>
        ReadThrows && !path.StartsWith(BackendTestKit.Repo, StringComparison.Ordinal)
            ? throw new UnauthorizedAccessException($"Access to {path} is denied.")
            : inner.ReadFileAsync(path, ct);

    public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

    public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
}
