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
    /// <param name="spec">The parsed spec.</param>
    /// <param name="sources">The native files read, shared and profiles'.</param>
    /// <param name="profile">This machine's profile. Where several files list a package, its item is checked against
    /// this profile's file first, then the shared one.</param>
    public static ItemCatalogResult Build(MachineSpec spec, IReadOnlyList<NativeSource> sources, string? profile = null)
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
            var matching = relevant
                .SelectMany(s => s.Entries)
                .Where(entry => !claimed.Contains(entry) && Matches(item, entry))
                .ToList();
            var native = matching
                .Where(entry => ForItsProfiles(item, entry))
                .OrderBy(entry => Preference(entry, profile))
                .FirstOrDefault();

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

            // The item stands for the package in every file that lists it, so none of them becomes a second item with
            // the same id (two results for one id in the fleet file, the last one winning).
            claimed.UnionWith(matching);
            if (item.Profiles.Count > 0 && matching.FirstOrDefault(e => !ForItsProfiles(item, e)) is { } elsewhere)
            {
                diagnostics.Add(new SpecDiagnostic(
                    DiagnosticSeverity.Warning,
                    $"Item `{item.Id}` is for the {string.Join(" and ", item.Profiles)} profile{(item.Profiles.Count == 1 ? "" : "s")} in {SpecLoader.FileName}, but {elsewhere.File} lists it too; it's checked only where {SpecLoader.FileName} says.",
                    item.Location));
            }

            var merged = native.Session == SessionRequirement.Local ? item with { Session = SessionRequirement.Local } : item;
            if (merged.Os.Count == 0 && native.Os.Count > 0)
            {
                merged = merged with { Os = native.Os };
            }

            if (merged.Profiles.Count == 0 && ProfilesOf(matching) is { Count: > 0 } listedFor)
            {
                merged = merged with { Profiles = listedFor };
            }

            items.Add(new CatalogItem(merged, native) { InSpec = true });
        }

        // What only the native files list: one item per package, however many files list it. A package in the shared
        // file is everyone's; one only in profiles' files is theirs, checked against this machine's when it's one.
        var unclaimed = sources
            .SelectMany(source => source.Entries.Where(e => !claimed.Contains(e)).Select(entry => (source.Supplies, entry)))
            .GroupBy(x => (x.Supplies.Kind, x.Supplies.Backend, x.Supplies.Kind == ItemKind.Dotfile ? x.entry.Id : x.entry.Id.ToLowerInvariant()));
        foreach (var group in unclaimed)
        {
            var (kind, backend, _) = group.Key;
            var entries = group.Select(x => x.entry).ToList();
            var entry = entries.OrderBy(e => Preference(e, profile)).First();
            var item = kind == ItemKind.Dotfile
                ? new SpecItem(entry.Id, kind) { Path = "~/" + entry.Id, Session = entry.Session }
                : new SpecItem(entry.Id, kind) { Backend = backend, Session = entry.Session, Profiles = ProfilesOf(entries), Os = entry.Os };
            items.Add(new CatalogItem(item, entry));
        }

        return new ItemCatalogResult(items, diagnostics);
    }

    // This machine's profile's file first, then the shared one, then another profile's.
    private static int Preference(NativeEntry entry, string? profile) =>
        entry.Profile is null ? 1 : entry.Profile == profile ? 0 : 2;

    // The profiles that list a package; none when the shared file does, since that's every profile.
    private static IReadOnlyList<string> ProfilesOf(IEnumerable<NativeEntry> entries)
    {
        var all = entries.ToList();
        return all.Any(e => e.Profile is null) ? [] : [.. all.Select(e => e.Profile!).Distinct(StringComparer.Ordinal)];
    }

    // An item for some profiles is checked against the shared file or one of theirs, never another profile's.
    private static bool ForItsProfiles(SpecItem item, NativeEntry entry) =>
        entry.Profile is null || item.Profiles.Count == 0 || item.Profiles.Contains(entry.Profile, StringComparer.Ordinal);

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
