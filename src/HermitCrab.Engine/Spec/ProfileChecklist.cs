using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

public sealed record ProfileChecklistItem(ProfileEntry Entry, ManualTick? Tick)
{
    public bool Done => Tick is not null;

    public string Origin => string.Join(" · ", new[]
    {
        Entry.Groups.Count > 1 ? $"Shared by {string.Join(", ", Entry.Groups)}" : null,
        Entry.Override is null ? null : $"Override · {Entry.Override}",
    }.OfType<string>());
}

public sealed record ProfileChecklistGroup(string Name, IReadOnlyList<ProfileChecklistItem> Items)
{
    public int Completed => Items.Count(i => i.Done);
}

/// <summary>One saved profile on one machine. Shared tasks contribute to every group but only once overall.</summary>
public sealed partial class ProfileChecklist
{
    private readonly ITransport _transport;
    private readonly string _source;
    private readonly string? _fleetText;
    private readonly FleetState _fleet;

    private ProfileChecklist(ITransport transport, string source, TargetInfo target, string? active,
        ProfilePreview preview, FleetState fleet, string? fleetText, string? problem)
    {
        _transport = transport;
        _source = source;
        _fleet = fleet;
        _fleetText = fleetText;
        Target = target;
        ActiveProfile = active;
        Preview = preview;
        Problem = problem;

        Items = [.. preview.Items.Where(e => e.Kind is ItemKind.Manual or ItemKind.Wish)
            .Select(e => new ProfileChecklistItem(e, fleet.Manual.GetValueOrDefault(e.Key)))];
        var groups = new List<ProfileChecklistGroup>();
        if (preview.SelectedProfile is { } profile && preview.Profiles.TryGetValue(profile, out var included))
        {
            foreach (var group in included.Distinct(StringComparer.Ordinal))
            {
                groups.Add(new(group, [.. Items.Where(i => i.Entry.Groups.Contains(group, StringComparer.Ordinal))]));
            }
        }

        var extra = Items.Where(i => i.Entry.Groups.Count == 0).ToArray();
        if (extra.Length > 0)
        {
            groups.Add(new("Profile overrides", extra));
        }

        Groups = groups;
    }

    public TargetInfo Target { get; }
    public string? ActiveProfile { get; }
    public ProfilePreview Preview { get; }
    public string? Problem { get; }
    public bool HasErrors => Preview.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
    public bool CanEdit => Problem is null && !HasErrors && ActiveProfile is not null && ActiveProfile == Preview.SelectedProfile;
    public IReadOnlyList<ProfileChecklistItem> Items { get; }
    public IReadOnlyList<ProfileChecklistGroup> Groups { get; }
    public int Completed => Items.Count(i => i.Done);
}
