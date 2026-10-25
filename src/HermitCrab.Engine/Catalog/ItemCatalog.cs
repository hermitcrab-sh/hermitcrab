using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Catalog;

/// <summary>One item the machine should have, wherever it is listed.</summary>
/// <param name="Item">The spec entry, or for something only a native file lists, an entry made up from it (no
/// note, no location).</param>
/// <param name="Native">Where a native file lists it; null for settings, manual steps and wishes, and for a
/// spec package or dotfile no native file lists.</param>
public sealed record CatalogItem(SpecItem Item, NativeEntry? Native)
{
    public string Id => Item.Id;

    public ItemKind Kind => Item.Kind;

    /// <summary>The spec mentions this item (it may also be in a native file).</summary>
    public bool InSpec { get; init; }
}

/// <summary>Every item, merged, plus what didn't line up.</summary>
public sealed record ItemCatalogResult(IReadOnlyList<CatalogItem> Items, IReadOnlyList<SpecDiagnostic> Diagnostics);

/// <summary>
/// Merges the spec with the native files. Packages and dotfiles live in their native files; a spec entry for
/// one only adds a note (and <c>os</c>/<c>session</c>) on top, so the catalog is the native list with spec
/// notes laid over it, plus the spec's own settings, manual steps and wishes.
/// </summary>
public static class ItemCatalog
{
    public static ItemCatalogResult Build(MachineSpec spec, IReadOnlyList<NativeSource> sources)
    {
        var items = new List<CatalogItem>();
        var diagnostics = new List<SpecDiagnostic>();
        var claimed = new HashSet<NativeEntry>(ReferenceEqualityComparer.Instance);

        foreach (var item in spec.Items)
        {
            if (item.Kind is not (ItemKind.Package or ItemKind.Dotfile))
            {
                items.Add(new CatalogItem(item, null) { InSpec = true });
                continue;
            }

            var relevant = sources.Where(s => s.Supplies == (item.Kind, item.Kind == ItemKind.Package ? item.Backend : null)).ToList();
            var native = relevant
                .SelectMany(s => s.Entries)
                .FirstOrDefault(entry => !claimed.Contains(entry) && Matches(item, entry));

            if (native is null)
            {
                // Only a source that was actually read can be missing something. The WinGet YAML isn't read on a
                // Mac, so a winget package there is "can't check here", not "not in the file".
                if (relevant.Count > 0)
                {
                    diagnostics.Add(new SpecDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Item `{item.Id}` is in {SpecLoader.FileName} but not in {string.Join(" or ", relevant.Select(s => s.Name))}, so nothing installs it.",
                        item.Location));
                }

                items.Add(new CatalogItem(item, null) { InSpec = true });
                continue;
            }

            claimed.Add(native);
            var merged = native.Session == SessionRequirement.Local ? item with { Session = SessionRequirement.Local } : item;
            items.Add(new CatalogItem(merged, native) { InSpec = true });
        }

        foreach (var source in sources)
        {
            var (kind, backend) = source.Supplies;
            foreach (var entry in source.Entries.Where(e => !claimed.Contains(e)))
            {
                var item = kind == ItemKind.Dotfile
                    ? new SpecItem(entry.Id, kind) { Path = "~/" + entry.Id, Session = entry.Session }
                    : new SpecItem(entry.Id, kind) { Backend = backend, Session = entry.Session };
                items.Add(new CatalogItem(item, entry));
            }
        }

        return new ItemCatalogResult(items, diagnostics);
    }

    private static bool Matches(SpecItem item, NativeEntry entry)
    {
        if (item.Kind == ItemKind.Dotfile)
        {
            return item.Path is { } path && DotfilePaths.Normalize(path) == entry.Id;
        }

        // Package names are case-insensitive in both Homebrew and WinGet. A Brewfile may name a tap's package in
        // full (homebrew/cask/ghostty) while the spec just says ghostty, and the other way round.
        return string.Equals(entry.Id, item.Id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(ShortName(entry.Id), ShortName(item.Id), StringComparison.OrdinalIgnoreCase)
               && (!entry.Id.Contains('/') || !item.Id.Contains('/'));
    }

    private static string ShortName(string id) => id[(id.LastIndexOf('/') + 1)..];
}
