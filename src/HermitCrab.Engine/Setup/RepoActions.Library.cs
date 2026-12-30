using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    /// <summary>The library the repo's pins are read against: null for the one in use (<see cref="LibraryLoader.Current"/>);
    /// a test gives its own.</summary>
    public LibraryFile? Library { get; init; }

    /// <summary><see cref="NewerFor(CatalogItem, LibraryFile?)"/> against <see cref="Library"/>.</summary>
    public LibraryRef? Newer(CatalogItem item) => NewerFor(item, Library);

    /// <summary>The newer version the library in use has of what <paramref name="item"/> pins: its recipe's
    /// (<see cref="RecipeMatch.Newer"/>) or its setting's (<see cref="TweakCatalog.Newer"/>). Null for none.</summary>
    public static LibraryRef? NewerFor(CatalogItem item, LibraryFile? library = null) => item switch
    {
        { InSpec: true, Kind: ItemKind.Package } => RecipeMatch.Newer(item, library)?.Ref,
        { InSpec: true, Kind: ItemKind.Setting } => TweakCatalog.Newer(item.Item, library)?.Ref,
        _ => null,
    };
}
