using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Setup;

/// <summary>The Add item screen's Package kind: a search across this machine's package managers, in place of the form
/// as the tweak picker is, then the form with what the picked package writes and where.</summary>
public sealed partial class AddItemViewModel
{
    private PackageSearch? _search;
    private CancellationTokenSource? _searching;
    private readonly Dictionary<string, SourceResult> _answers = [];

    /// <summary>How long typing has to pause before a search starts, so each key doesn't start one. Tests set it to zero.</summary>
    public TimeSpan SearchDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The search panel is showing in place of the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsForm))]
    private bool _isSearchingPackages;

    [ObservableProperty]
    private string _packageQuery = "";

    /// <summary>What the search found, each source's results together, in the order the sources are searched.</summary>
    public ObservableCollection<PackageHit> PackageResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedResult), nameof(SelectedTitle), nameof(SelectedDetail))]
    private PackageHit? _selectedResult;

    /// <summary>One line on where each source stands: searching, how many it found, or why it found nothing.</summary>
    [ObservableProperty]
    private string _searchStatus = "";

    /// <summary>What a source had to say beside its results: a stale index, a missing tool, a failure.</summary>
    [ObservableProperty]
    private string? _searchNote;

    /// <summary>The package picked from the search, which ↵ on the form adds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackage), nameof(PackageSummary), nameof(PackageDescription), nameof(PackageWrites), nameof(ShowsVersion),
        nameof(VersionLabel), nameof(Hint))]
    private PackageHit? _package;

    /// <summary>Where <see cref="Package"/> can go: this machine's profile's file and the shared one, or just one.</summary>
    public ObservableCollection<AddItemOption> Destinations { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PackageWrites), nameof(Hint))]
    private AddItemOption? _destination;

    public bool IsPackage => Kind.Kind == ItemKind.Package;

    public bool HasPackage => Package is not null;

    public bool HasSelectedResult => SelectedResult is not null;

    /// <summary>The For row shows only when there's a choice.</summary>
    public bool ShowsDestinations => IsPackage && Destinations.Count > 1;

    /// <summary>The version box: a toolchain's, or a mise package's.</summary>
    public bool ShowsVersion => IsToolchain || IsPackage && Package?.Ref.Kind == PackageSourceKind.Mise;

    public string SearchSources => _search is null ? "" : string.Join(", ", _search.Sources.Select(s => s.Name));

    public string PackageSummary => Package is { } hit
        ? string.Join(" · ", new[] { Named(hit), hit.Ref.SourceLabel, hit.Version, Popularity(hit.Installs), hit.State }.OfType<string>())
        : $"none yet: ↵ or / searches {SearchSourcesOrDefault}";

    public string? PackageDescription => Package?.Description;

    /// <summary>What ↵ will write, and where.</summary>
    public string? PackageWrites => Package is { } hit && Destination?.Value is PackageDestination where
        ? $"Writes {RepoActions.PackageEntry(hit.Ref, Version)} to {where.File}{(Note.Trim().Length > 0 ? $", and its note to {SpecLoader.FileName}" : "")}."
        : null;

    public string? SelectedTitle => SelectedResult is { } hit
        ? string.Join(" · ", new[] { Named(hit), hit.Ref.SourceLabel, Popularity(hit.Installs) }.OfType<string>())
        : null;

    /// <summary>The highlighted result's description, homepage and whatever else is worth knowing before picking it.</summary>
    public string? SelectedDetail => SelectedResult is { } hit
        ? string.Join("  ", new[]
        {
            hit.Description,
            hit.Homepage,
            hit.Deprecated ? "Deprecated: it still installs, but may stop." : null,
            hit.ListedIn is { } file ? $"Already in {file}." : null,
            RepoActions.WingetRefusal(hit.Ref),
        }.OfType<string>())
        : null;

    private string SearchSourcesOrDefault => SearchSources is { Length: > 0 } names ? names : "this machine's package managers";

    private static string Named(PackageHit hit) => hit.Name.Equals(hit.Id, StringComparison.OrdinalIgnoreCase) ? hit.Id : $"{hit.Name} ({hit.Id})";

    /// <summary>Homebrew's installs in the last 30 days, compactly: "777 installs/30d", "1.5k", "65k", "1.2M"; null
    /// when the source has no count or nobody installed it.</summary>
    internal static string? Popularity(long? installs) => installs switch
    {
        null or <= 0 => null,
        1 => "1 install/30d",
        < 1_000 => $"{installs} installs/30d",
        < 10_000 => $"{Shorten(installs.Value / 1_000d)}k installs/30d",
        < 999_500 => $"{Math.Round(installs.Value / 1_000d, MidpointRounding.AwayFromZero):0}k installs/30d",
        < 9_950_000 => $"{Shorten(installs.Value / 1_000_000d)}M installs/30d",
        _ => $"{Math.Round(installs.Value / 1_000_000d, MidpointRounding.AwayFromZero):0}M installs/30d",
    };

    // One decimal, dropped when it's 0: 1.5, 2.
    private static string Shorten(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);

    partial void OnPackageQueryChanged(string value) => _ = SearchAsync(value);

    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(PackageWrites));

    partial void OnVersionChanged(string value) => OnPropertyChanged(nameof(PackageWrites));

    /// <summary>Open the search, starting it with <paramref name="typed"/> when a key opened it. The search's sources
    /// start getting ready (an index to load, what's installed) the first time.</summary>
    public void SearchPackages(string? typed = null)
    {
        if (_search is null)
        {
            _search = _newSearch();
            _search.Warm();
            OnPropertyChanged(nameof(SearchSources));
            OnPropertyChanged(nameof(PackageSummary));
        }

        Kind = Kinds.Single(k => k.Kind == ItemKind.Package);
        Problem = null;
        IsSearchingPackages = true;
        if (typed is not null)
        {
            PackageQuery += typed;
        }
        else if (PackageQuery.Length == 0)
        {
            SearchStatus = $"Type a name or what it does: {SearchSourcesOrDefault} are searched.";
        }
    }

    public void CloseSearch()
    {
        _searching?.Cancel();
        IsSearchingPackages = false;
    }

    /// <summary>↑↓ and PgUp/PgDn on the results.</summary>
    public void MoveResult(int delta)
    {
        if (PackageResults.Count > 0)
        {
            var at = SelectedResult is null ? -1 : PackageResults.IndexOf(SelectedResult);
            SelectedResult = PackageResults[Math.Clamp(at + delta, 0, PackageResults.Count - 1)];
        }
    }

    /// <summary>↵ on the results: the highlighted one goes on the form with where it can be written. Nothing is
    /// written until the form's own ↵, so the file and the note can be chosen first.</summary>
    public async Task UseResultAsync()
    {
        if (SelectedResult is not { } hit)
        {
            return;
        }

        var destinations = await _actions.PackageDestinationsAsync(hit.Ref);
        Destinations.Clear();
        foreach (var where in destinations)
        {
            Destinations.Add(new AddItemOption(o => ReferenceEquals(o, Destination), o => Destination = o,
                where.Profile is { } profile ? $"{profile} machines ({where.File})" : destinations.Count > 1 ? $"every machine ({where.File})" : where.File, where));
        }

        Destination = Destinations[0];
        Version = hit.Ref.Kind == PackageSourceKind.Mise ? "latest" : "";
        Package = hit;
        Problem = hit.ListedIn is { } file ? $"{hit.Id} is already in {file}." : RepoActions.WingetRefusal(hit.Ref);
        IsSearchingPackages = false;
        OnPropertyChanged(nameof(ShowsDestinations));
        Focus = AddItemField.Note;
    }

    partial void OnDestinationChanged(AddItemOption? value)
    {
        foreach (var destination in Destinations)
        {
            destination.Refresh();
        }
    }

    private async Task<SetupResult?> AddPackageAsync()
    {
        if (Package is not { } hit || Destination?.Value is not PackageDestination where)
        {
            SearchPackages();
            return null;
        }

        return await _actions.AddPackageAsync(hit, where, Note, Version);
    }

    /// <summary>Search for <paramref name="query"/> once typing pauses, replacing what an earlier query found. Each
    /// source's results go up as they arrive; one that's missing or slow says so and holds up nothing.</summary>
    internal async Task SearchAsync(string query)
    {
        _searching?.Cancel();
        var mine = _searching = new CancellationTokenSource();
        _answers.Clear();
        PackageResults.Clear();
        SelectedResult = null;
        SearchNote = null;
        if (_search is not { } search)
        {
            return;
        }

        if (query.Trim().Length < PackageSearch.MinimumQuery)
        {
            SearchStatus = query.Trim().Length == 0 ? "" : $"Type at least {PackageSearch.MinimumQuery} letters.";
            return;
        }

        try
        {
            ShowStatus(search);
            if (SearchDelay > TimeSpan.Zero)
            {
                await Task.Delay(SearchDelay, mine.Token);
            }

            await foreach (var answer in search.SearchAsync(query, mine.Token))
            {
                _answers[answer.Source] = answer;
                Show(search);
            }
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            // A newer query took over.
        }
    }

    // Every source's results in the sources' order, so one arriving late doesn't reorder the others, with the highlight
    // kept on the same package.
    private void Show(PackageSearch search)
    {
        var selected = SelectedResult;
        PackageResults.Clear();
        foreach (var hit in search.Sources.SelectMany(s => _answers.GetValueOrDefault(s.Name)?.Hits ?? []))
        {
            PackageResults.Add(hit);
        }

        SelectedResult = PackageResults.FirstOrDefault(h => selected is not null && h.Ref == selected.Ref) ?? PackageResults.FirstOrDefault();
        ShowStatus(search);
        var notes = search.Sources.Select(s => _answers.GetValueOrDefault(s.Name)?.Message).OfType<string>().ToList();
        SearchNote = notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    private void ShowStatus(PackageSearch search) =>
        SearchStatus = string.Join(" · ", search.Sources.Select(s => _answers.GetValueOrDefault(s.Name) is { } answer
            ? answer.Outcome switch
            {
                SearchOutcome.Answered => $"{s.Name} {answer.Hits.Count}",
                SearchOutcome.Unavailable => $"{s.Name}: not here",
                SearchOutcome.TimedOut => $"{s.Name}: timed out",
                _ => $"{s.Name}: failed",
            }
            : $"{s.Name}…"));
}
