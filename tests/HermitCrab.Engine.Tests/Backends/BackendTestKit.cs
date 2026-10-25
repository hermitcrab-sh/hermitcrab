using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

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
