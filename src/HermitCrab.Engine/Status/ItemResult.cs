using HermitCrab.Engine.Catalog;

namespace HermitCrab.Engine.Status;

/// <summary>Where one item stands on this machine. The spec's five states plus <see cref="CheckFailed"/>: a
/// check that couldn't run (brew missing, a timeout, output nobody can read) is neither "not applicable here"
/// nor drift, and saying either would be dishonest.</summary>
public enum ItemState
{
    /// <summary>The machine matches the spec.</summary>
    Ok,

    /// <summary>Present, but different from the spec (a dotfile edited by hand, a setting changed back).</summary>
    Drifted,

    /// <summary>Should be there and isn't.</summary>
    Missing,

    /// <summary>Doesn't apply to this OS, or needs a session this isn't (a desktop, not SSH).</summary>
    CantCheckHere,

    /// <summary>A manual step or wish not yet ticked: only a person can do it.</summary>
    Manual,

    /// <summary>The check itself failed to produce an answer.</summary>
    CheckFailed,
}

public static class ItemStates
{
    /// <summary>The order a status list groups by: what needs fixing first, what's fine last.</summary>
    public static IReadOnlyList<ItemState> DisplayOrder { get; } =
    [
        ItemState.Drifted,
        ItemState.Missing,
        ItemState.CheckFailed,
        ItemState.Manual,
        ItemState.CantCheckHere,
        ItemState.Ok,
    ];

    /// <summary>How the state reads to a person.</summary>
    public static string Label(this ItemState state) => state switch
    {
        ItemState.Ok => "ok",
        ItemState.Drifted => "drifted",
        ItemState.Missing => "missing",
        ItemState.CantCheckHere => "can't check here",
        ItemState.Manual => "manual",
        ItemState.CheckFailed => "check failed",
        _ => state.ToString(),
    };

    /// <summary>The stable name a state is stored under in a fleet file.</summary>
    public static string Key(this ItemState state) => state switch
    {
        ItemState.CantCheckHere => "cant-check-here",
        ItemState.CheckFailed => "check-failed",
        _ => state.ToString().ToLowerInvariant(),
    };

    public static ItemState? FromKey(string key) =>
        Enum.GetValues<ItemState>().Cast<ItemState?>().FirstOrDefault(s => s!.Value.Key() == key);

    /// <summary>Whether a fix (<c>chezmoi apply</c>) could change this state.</summary>
    public static bool IsFixable(this ItemState state) => state is ItemState.Drifted or ItemState.Missing;
}

/// <summary>One item's verdict.</summary>
/// <param name="Item">The item.</param>
/// <param name="State">See <see cref="ItemState"/>.</param>
/// <param name="Summary">One line saying why — the tool's own words where it has them.</param>
public sealed record ItemResult(CatalogItem Item, ItemState State, string Summary)
{
    /// <summary>The longer story for a detail pane: a diff, the check's stderr. Null when there isn't one.</summary>
    public string? Detail { get; init; }

    public string Id => Item.Id;
}
