using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Fleet;

/// <summary>A manual step or wish someone ticked on this machine.</summary>
/// <param name="On">When, if the file says; a hand-edited <c>done</c> has no date.</param>
public sealed record ManualTick(DateOnly? On);

/// <summary>
/// Where one machine stands: <c>fleet/&lt;hostname&gt;.yaml</c> beside the spec. The spec says what every
/// machine should have; this says which manual steps are done here and what the last check found. Immutable —
/// each change returns a new state for <see cref="FleetFile.SaveAsync"/>.
/// </summary>
/// <param name="Host">The machine's normalized name, as in the file name.</param>
public sealed record FleetState(string Host)
{
    public IReadOnlyDictionary<string, ManualTick> Manual { get; init; } = new Dictionary<string, ManualTick>();

    /// <summary>When <see cref="Results"/> were recorded.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>The last check's state per item id. States only: summaries carry volatile tool output that
    /// would make every check a noisy Git diff.</summary>
    public IReadOnlyDictionary<string, ItemState> Results { get; init; } = new Dictionary<string, ItemState>();

    public bool IsTicked(string id) => Manual.ContainsKey(id);

    public FleetState Tick(string id, DateOnly on) =>
        this with { Manual = new Dictionary<string, ManualTick>(Manual) { [id] = new ManualTick(on) } };

    public FleetState Untick(string id)
    {
        var manual = new Dictionary<string, ManualTick>(Manual);
        manual.Remove(id);
        return this with { Manual = manual };
    }

    /// <summary>Replace the recorded results with this check's. Items no longer checked drop out.</summary>
    public FleetState WithResults(IEnumerable<ItemResult> results, DateTimeOffset at) => this with
    {
        CheckedAt = at,
        Results = results.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.Last().State),
    };

    /// <summary>Whether recording <paramref name="other"/> would change anything but the timestamp — so a caller
    /// can skip rewriting (and re-committing) a file whose only change would be <see cref="CheckedAt"/>.</summary>
    public bool SameAs(FleetState other) =>
        Host == other.Host
        && Same(Manual, other.Manual)
        && Same(Results, other.Results);

    private static bool Same<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var v) && EqualityComparer<T>.Default.Equals(pair.Value, v));
}
