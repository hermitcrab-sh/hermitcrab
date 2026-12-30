using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

/// <summary>Find packages listed for another OS and check for known counterparts.</summary>
public sealed partial class RepoActions
{
    /// <summary>The repo's packages for another OS's package manager, which can't install here, in the order the
    /// status list has its items.</summary>
    public IReadOnlyList<ForeignPackage> ForeignPackages => [.. workspace.Items.Select(i => Counterparts.Of(i, TargetOs)).OfType<ForeignPackage>()];

    /// <summary>What remembers the counterparts found here (<see cref="CounterpartCache"/>).</summary>
    public CounterpartCache CounterpartCache => new(Context.Transport, Context.Target);

    /// <summary>How many of <see cref="ForeignPackages"/> are still to look for: not marked as having no version for this
    /// OS, and with no counterpart the repo lists already, as far as this machine has found one
    /// (<see cref="CounterpartCache"/>). Nothing is looked up.</summary>
    public async Task<int> CounterpartsLeftAsync(CancellationToken ct = default)
    {
        var foreign = ForeignPackages.Where(f => !Counterparts.IsMarked(f.Item, TargetOs)).ToList();
        if (foreign.Count == 0)
        {
            return 0;
        }

        var known = await CounterpartCache.LoadAsync(ct).ConfigureAwait(false);
        return foreign.Count(f => !(known.GetValueOrDefault(f.Key) is { } counterpart && CounterpartListed(f, new PackageHit(counterpart, counterpart.Id)) is not null));
    }

    /// <summary>Why <paramref name="counterpart"/> needn't be added for <paramref name="original"/>, saying which file has
    /// it already; null when the repo doesn't list it for those machines.</summary>
    public string? CounterpartListed(ForeignPackage original, PackageHit counterpart)
    {
        var shared = new PackageDestination(counterpart.Ref.Backend switch
        {
            PackageBackend.Brew => Workspace.BrewfileName,
            PackageBackend.Winget => Workspace.WingetConfigurationName,
            _ => MiseConfigName,
        }, original.Where.Profile);
        return AlreadyListed(counterpart, shared);
    }
}
