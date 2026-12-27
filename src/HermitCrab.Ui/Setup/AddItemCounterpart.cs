using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Setup;

/// <summary>
/// The Add item screen opened for another OS's package (<see cref="Counterparts"/>): pairing looks for this OS's package
/// for it, and what it finds is on the form, picked, with why it matched, for the same machines' file. Nothing is written
/// until the form's ↵. When it finds none, or couldn't look, the search opens with the package's plain name typed in, and
/// <c>^n</c> there marks it as having no version for this OS. <c>/</c> on the form searches the same way.
/// </summary>
public sealed partial class AddItemViewModel
{
    private CancellationTokenSource? _looking;

    // What the search says above its results while it's looking for an original's counterpart.
    private string? _searchLead;

    /// <summary>The other OS's package this form finds this OS's for; null for an ordinary add.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsCounterpart), nameof(CounterpartFor), nameof(CanMarkNone), nameof(SearchHint))]
    private ForeignPackage? _original;

    /// <summary>What pairing matched for <see cref="Original"/>; null until it answers, when it found none, and once the
    /// person picks another from the search.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CounterpartDetail), nameof(CounterpartWhy))]
    private PackagePair? _counterpart;

    /// <summary>Pairing is still looking: the form says so where the package goes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PackageSummary))]
    private bool _isLookingForCounterpart;

    /// <summary>The last lookup <see cref="FindCounterpartAsync"/> started and what it opened, for the tests to wait on.</summary>
    internal Task Looking { get; private set; } = Task.CompletedTask;

    private string ThisOs => Counterparts.OsName(_actions.TargetOs);

    /// <summary>The form's counterpart lines show: a package is on the form for an original.</summary>
    public bool ShowsCounterpart => IsPackage && Original is not null && Package is not null;

    /// <summary><c>Beside cask "firefox" in Brewfile, which stays as it is</c>: the title says which OS's it is.</summary>
    public string? CounterpartFor => Original is { } original ? $"Beside {original.Entry} in {original.Where.File}, which stays as it is" : null;

    /// <summary>Who publishes the match and its homepage; null for one picked from the search, and when pairing has
    /// neither.</summary>
    public string? CounterpartDetail => Counterpart is { } pair && Package?.Ref == pair.Package ? new PairOffer(pair, ThisOs, null, null).Detail : null;

    /// <summary>Why it matched, or that the person picked it.</summary>
    public string? CounterpartWhy => Counterpart is { } pair && Package?.Ref == pair.Package ? pair.Why : Package is null ? null : "picked from the search";

    /// <summary><c>^n</c> marks <see cref="Original"/> as having no version for this OS: not when it's marked already.</summary>
    public bool CanMarkNone => Original is { } original && !Counterparts.IsMarked(original.Item, _actions.TargetOs);

    /// <summary>
    /// Open for <paramref name="original"/>, another OS's package: look for this OS's (<see cref="IPackagePairs.LookUpAsync"/>)
    /// and put what it finds on the form, for the same machines' file (<see cref="RepoActions.CounterpartDestination"/>),
    /// saying which file has it when the repo lists it already. A match that doesn't install here isn't one. With none, or
    /// when it couldn't look, the search opens with <see cref="ForeignPackage.PlainName"/> typed in and says which. What
    /// the person does meanwhile wins: a search they opened or a package they picked isn't replaced.
    /// </summary>
    public Task FindCounterpartAsync(ForeignPackage original)
    {
        StartSearch();
        Kind = Kinds.Single(k => k.Kind == ItemKind.Package);
        Original = original;
        Counterpart = null;
        _searchLead = null;
        _looking?.Cancel();
        var mine = _looking = new CancellationTokenSource();
        return Looking = LookAsync(original, mine);
    }

    private async Task LookAsync(ForeignPackage original, CancellationTokenSource mine)
    {
        IsLookingForCounterpart = true;
        PairLookup lookup;
        try
        {
            lookup = _pairs is { } pairs ? await pairs.LookUpAsync(original.Package, mine.Token) : PairLookup.CouldNotLook;
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException)
        {
            lookup = PairLookup.CouldNotLook;
        }
        finally
        {
            if (ReferenceEquals(_looking, mine))
            {
                IsLookingForCounterpart = false;
            }
        }

        if (mine.IsCancellationRequested || !ReferenceEquals(Original, original) || Package is not null || IsSearchingPackages || List is not null)
        {
            return;   // the person moved on while it looked
        }

        if (lookup.Pair is { } pair && _actions.OtherOs(pair.Package) is null)
        {
            Counterpart = pair;
            await UseAsync(pair.ToHit());
            return;
        }

        var mark = CanMarkNone ? $", or ^n marks it as having no {ThisOs} version" : "";
        _searchLead = lookup.Looked
            ? $"No {ThisOs} package is clearly the same app as {original.Entry}: pick one below{mark}."
            : $"Couldn't look for {original.Entry}'s {ThisOs} package (offline?): search below{mark}.";
        SearchPackages();
        if (PackageQuery == original.PlainName)
        {
            await SearchAsync(PackageQuery);
        }
        else
        {
            PackageQuery = original.PlainName;
        }
    }

    /// <summary>
    /// Open on every one of the repo's packages for another OS at once (<see cref="PackageListViewModel.FindCounterpartsAsync"/>):
    /// the review shows at once, with each row's lookup answering as it comes. esc there closes the Add screen.
    /// </summary>
    public Task FindAllCounterpartsAsync()
    {
        StartSearch();
        Kind = Kinds.Single(k => k.Kind == ItemKind.Package);
        _searching?.Cancel();
        IsSearchingPackages = false;
        Problem = null;
        List?.Close();
        var list = List = new PackageListViewModel(_actions, _search!, "", summary => _finished(summary), Cancel, _pairs);
        return Looking = list.FindCounterpartsAsync();
    }

    /// <summary><c>^n</c> in the search: mark <see cref="Original"/> as having no version for this OS
    /// (<see cref="RepoActions.MarkNoCounterpartAsync"/>), so it isn't looked for again, and close. Only
    /// <c>hermitcrab.yaml</c> changes, uncommitted until the person saves it.</summary>
    public async Task MarkNoneAsync()
    {
        if (!CanMarkNone || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _actions.MarkNoCounterpartAsync([Original!]);
            if (result.Ok)
            {
                _looking?.Cancel();
                _searching?.Cancel();
                _finished(result.Summary);
            }
            else
            {
                SearchNote = Problem = result.Problem;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SearchNote = Problem = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
