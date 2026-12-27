using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Status;

/// <summary>Settings the status screen honours (Settings screen, S1).</summary>
/// <param name="ConfirmFixAll">"Confirm before Fix all": <see cref="StatusViewModel.FixAllAsync"/> asks first.</param>
/// <param name="ShowOkExpanded">"Show ok items expanded": the Ok group starts open.</param>
/// <param name="GroupBy">"Group status by": what the Items pane groups by.</param>
/// <param name="CommitTicks">"Commit manual ticks": <see cref="StatusViewModel.ToggleTickAsync"/> commits the fleet file.</param>
public sealed record StatusOptions(bool ConfirmFixAll = true, bool ShowOkExpanded = false, GroupBy GroupBy = GroupBy.State, bool CommitTicks = false);

/// <summary>A fix waiting for the user's yes: what will happen, and the dry-run diff.</summary>
public sealed record FixConfirmation(FixPlan Plan, string Preview, IReadOnlyList<ItemViewModel> Items)
{
    /// <summary>What's being confirmed, as the dialog and its cancel message name it: <c>Fix all</c>, <c>Fix drifted</c>.</summary>
    public string Title { get; init; } = "Fix all";
}

/// <summary>
/// The main status screen (design direction 2a) for one machine: every item grouped by state, selection and
/// keys, the detail panes, fixes and manual ticks. Views bind to it and turn keys into its methods; it never
/// touches a terminal, so all of it is tested without one.
///
/// <para>Updates reach bound collections through <see cref="IUiDispatcher"/>, because results stream in from
/// background checks. Time comes from <see cref="TimeProvider"/>, so "checked 12s ago" and tick dates are
/// testable.</para>
/// </summary>
public sealed partial class StatusViewModel : ObservableObject
{
    private readonly Workspace _workspace;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _clock;
    private readonly Dictionary<CatalogItem, ItemViewModel> _byItem = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CatalogItem, ItemResult> _latest = new(ReferenceEqualityComparer.Instance);
    private readonly Lock _latestGate = new();

    public StatusViewModel(Workspace workspace, IUiDispatcher ui, TimeProvider clock, StatusOptions? options = null)
    {
        _workspace = workspace;
        _ui = ui;
        _clock = clock;
        _options = options ?? new StatusOptions();

        Groups = [.. DisplayGroups.Order.Select(g => new GroupViewModel(g, g != DisplayGroup.Ok || _options.ShowOkExpanded))];
        Rows = new ReadOnlyObservableCollection<IStatusRow>(_rows);
        Items = [.. workspace.Items.Select(i => new ItemViewModel(i))];
        BackendColumnWidth = Items.Any(i => i.Item.Linked is not null) ? 13 : 9;
        StageColumnWidth = Items.Max(i => i.StageLabel?.Length) ?? 0;
        ShortStageColumnWidth = Items.Max(i => i.ShortStageLabel?.Length) ?? 0;
        foreach (var item in Items)
        {
            _byItem[item.Item] = item;
        }

        Detail = new DetailViewModel(workspace, ui, clock);
        Repo = new RepoTreeViewModel(this);
        if (WindowsAppCleanup.Supported(workspace))
        {
            Cleanup = new CleanupViewModel(this);
        }

        // Until the first check finishes, show what the fleet file last recorded, so the screen isn't empty.
        foreach (var item in Items)
        {
            if (workspace.LastResult(item.Id) is { } last)
            {
                Apply(new ItemResult(item.Item, last.State, $"Last checked {Ago(last.At)}."));
            }
        }

        SyncRows();
        SelectFirst();
    }

    /// <summary>The settings it honours; Settings replaces them as they change. A new grouping applies at once.</summary>
    public StatusOptions Options
    {
        get => _options;
        set
        {
            var regroup = value.GroupBy != _options.GroupBy;
            _options = value;
            if (regroup)
            {
                Regroup();
            }
        }
    }

    private StatusOptions _options;

    /// <summary>Bring <see cref="Rows"/> up to date after a group was opened or closed from outside (Settings'
    /// "show ok items expanded"). A selected item the closed group took off the list gives way to the group's
    /// header, as <c>h</c> does, so the detail and the commands never act on a row nobody can see.</summary>
    public void RefreshRows()
    {
        SyncRows();
        KeepSelectionOnTheList();
    }

    private void KeepSelectionOnTheList()
    {
        if (_selected is { } selected && !Rows.Contains(selected))
        {
            Choose(selected is CleanupAppRow && Cleanup is not null && Rows.Contains(Cleanup) ? Cleanup
                : ListGroupOf(selected) is { } group && Rows.Contains(group) ? group : FirstRow());
        }
    }

    /// <summary>One group per state, always: the States pane, the board and the counts read these.</summary>
    public IReadOnlyList<GroupViewModel> Groups { get; }

    public IReadOnlyList<ItemViewModel> Items { get; }

    /// <summary>The list's source column, in characters: 9, or 13 when an item is linked to another OS's package, for
    /// its "winget + brew".</summary>
    public double BackendColumnWidth { get; }

    /// <summary>The list's stage column, in characters: its longest <c>stage 10</c>, or 0 when no item has a stage, so
    /// the column takes no room.</summary>
    public double StageColumnWidth { get; }

    /// <summary>The stage column where the list is narrow: its longest <c>s10</c>, or 0.</summary>
    public double ShortStageColumnWidth { get; }

    public CleanupViewModel? Cleanup { get; }

    public DetailViewModel Detail { get; }

    public LogViewModel Log { get; } = new();

    /// <summary>The <c>[2] Repo</c> tree, following the selection.</summary>
    public RepoTreeViewModel Repo { get; }

    /// <summary>The selected row: an item or a group header. A list control binds to it both ways, so what the
    /// control sets is the user's choice (it ends the "stay on the first row" auto-selection).</summary>
    public IStatusRow? Selected
    {
        get => _selected;
        set
        {
            // A list control clears or shifts its selection while the rows under it move (SyncRows). That isn't the
            // user's choice: refuse it, and SyncRows puts the selection back once the rows have settled. Nor is
            // nothing ever a choice: a list writes null when the selection isn't one of its rows (the board selects
            // an empty column's group, which the list doesn't show).
            if (_syncing || value is null)
            {
                _selectionBounced |= _syncing;
                return;
            }

            Choose(value);
        }
    }

    private void Choose(IStatusRow? value)
    {
        if (ReferenceEquals(_selected, value))
        {
            return;
        }

        var old = _selected;
        _selected = value;
        if (value is CleanupAppRow app)
        {
            Cleanup!.Current = app;
        }

        old?.IsSelected = false;
        value?.IsSelected = true;
        _autoSelected = _choosing;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(SelectedGroup));
        OnPropertyChanged(nameof(SelectedListGroup));
        OnPropertyChanged(nameof(SelectedStateLine));
        OnPropertyChanged(nameof(SelectedNotInSetup));
        _ = Detail.ShowAsync(value as ItemViewModel);
    }

    private IStatusRow? _selected;

    public ItemViewModel? SelectedItem => Selected as ItemViewModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllClear))]
    private bool _isChecking;

    /// <summary>A one-line message for the user: what a fix did, what it refused and why.</summary>
    [ObservableProperty]
    private string? _message;

    /// <summary>How <see cref="Message"/> reads: plain, unless <see cref="Say"/> said it went well or failed. Setting the
    /// message any other way makes it plain again, so a tone never outlives the message it was for.</summary>
    [ObservableProperty]
    private MessageTone _messageTone;

    partial void OnMessageChanged(string? value) => MessageTone = MessageTone.Plain;

    /// <summary>Say <paramref name="message"/> in <paramref name="tone"/>: the terminal pane's command running, done or
    /// failed.</summary>
    public void Say(string message, MessageTone tone)
    {
        Message = message;
        MessageTone = tone;
    }

    /// <summary>A fix waiting for a yes (<see cref="ConfirmFixAsync"/>) or a no (<see cref="CancelFix"/>).</summary>
    [ObservableProperty]
    private FixConfirmation? _pendingFix;

    /// <summary>The machine and spec repo this screen shows, for the views that read the repo's files themselves (Spec).</summary>
    public Workspace Workspace => _workspace;

    // ── Status bar ───────────────────────────────────────────────────────────────────────────────────────

    public string Host => _workspace.Context.Target.Hostname;

    public string OsName => _workspace.Context.Target.OsName;

    /// <summary>This machine's OS, which decides how a package or toolchain is uninstalled and what the questions call it.</summary>
    public TargetOs Os => _workspace.Context.Target.Os;

    /// <summary>This machine's profile, from chezmoi's data: <c>standard profile</c>, <c>no profile</c> when the repo has
    /// profiles and this machine hasn't chosen one, or null when the repo has none.</summary>
    public string? ProfileLabel => !_workspace.HasProfiles ? null : _workspace.Profile is { } profile ? $"{Profiles.Printable(profile)} profile" : "no profile";

    /// <summary>This machine's profile; null when it has none.</summary>
    public string? Profile => _workspace.Profile;

    /// <summary>The repo has profiles, so the status bar and Settings say which this machine is.</summary>
    public bool HasProfiles => _workspace.HasProfiles;

    /// <summary>The repo's profiles, as its chezmoi config template offers them.</summary>
    public IReadOnlyList<string> RepoProfiles => _workspace.RepoProfiles;

    /// <summary>The status bar's badge: <c>SSH</c> in an SSH session, else <c>LOCAL</c>.</summary>
    public string Mode => _workspace.Context.Target.Session == SessionKind.Ssh ? "SSH" : "LOCAL";

    /// <summary>The spec repo, with the home directory written <c>~</c>: <c>~/.local/share/chezmoi</c>.</summary>
    public string SourceDisplay
    {
        get
        {
            var source = _workspace.Context.SourceDirectory;
            var home = _workspace.Context.Target.HomeDirectory.TrimEnd('/', '\\');
            return home.Length > 0 && source.StartsWith(home, StringComparison.OrdinalIgnoreCase)
                ? "~" + source[home.Length..].Replace('\\', '/')
                : source;
        }
    }

    /// <summary>Warnings from loading the spec repo, shown once in the Log.</summary>
    public IReadOnlyList<string> LoadWarnings => [.. _workspace.Diagnostics.Select(d => d.ToString())];

    /// <summary><c>main@4f2a1c</c>, or null outside git.</summary>
    public string? Revision => _workspace.Revision?.ToString();

    /// <summary><c>checked 12s ago</c>. The view calls <see cref="RefreshClock"/> every second or so.</summary>
    public string CheckedAgo => _workspace.Context.Fleet.CheckedAt is null ? "never checked" : $"checked {Ago(_workspace.Context.Fleet.CheckedAt)}";

    public void RefreshClock() => OnPropertyChanged(nameof(CheckedAgo));

    public int CountOf(DisplayGroup group) => Groups.First(g => g.Group == group).Count;

    // ── Rows and keys ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What the Items pane shows, top to bottom: each group with items that pass the filter, its header,
    /// then those items if it's expanded. One collection for the screen's life, updated in place
    /// (<see cref="SyncRows"/>), so a list control bound to it keeps its containers, focus and selection.</summary>
    public ReadOnlyObservableCollection<IStatusRow> Rows { get; }

    private readonly ObservableCollection<IStatusRow> _rows = [];
    private bool _syncing;
    private bool _selectionBounced;

    private List<IStatusRow> WantedRows()
    {
        List<IStatusRow> rows = [.. ListGroups.Select(g => (Group: g, Items: Visible(g)))
            .Where(x => x.Items.Count > 0)
            .SelectMany(x => x.Group.IsExpanded ? [x.Group, .. x.Items] : new IStatusRow[] { x.Group }), .. NotInSetupRows()];

        // Cleanup is navigable, but never a catalog item, a fleet result or a target of Fix all.
        if (Filter.IsEmpty && Cleanup is { } cleanup)
        {
            rows.Add(cleanup);
            if (cleanup.IsExpanded && cleanup.Error is null)
            {
                rows.AddRange(cleanup.Apps);
            }
        }

        return rows;
    }

    /// <summary>Make <see cref="Rows"/> what the groups, their expansion and the filter say, with the fewest
    /// removes, moves and inserts. Then raise <c>Rows</c> changed, for views that rebuild from the whole list (the
    /// board, the repo tree); the collection itself is the same one.</summary>
    private void SyncRows()
    {
        var wanted = WantedRows();
        var keep = new HashSet<IStatusRow>(wanted, ReferenceEqualityComparer.Instance);
        _syncing = true;
        try
        {
            for (var i = _rows.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(_rows[i]))
                {
                    _rows.RemoveAt(i);
                }
            }

            for (var i = 0; i < wanted.Count; i++)
            {
                if (i < _rows.Count && ReferenceEquals(_rows[i], wanted[i]))
                {
                    continue;
                }

                var from = IndexOf(_rows, wanted[i]);
                if (from > i)
                {
                    _rows.Move(from, i);
                }
                else
                {
                    _rows.Insert(i, wanted[i]);
                }
            }
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsAllClear));
        if (_selectionBounced)
        {
            _selectionBounced = false;
            if (_selected is null || _rows.Contains(_selected))
            {
                OnPropertyChanged(nameof(Selected));   // the control re-selects it
            }
        }
    }

    /// <summary>The group's items that pass the filter.</summary>
    public IReadOnlyList<ItemViewModel> Visible(GroupViewModel group) =>
        Filter.IsEmpty ? group.Items : [.. group.Items.Where(Filter.Matches)];

    /// <summary>Nothing needs fixing: no check is running, and nothing is drifted or missing.</summary>
    public bool IsAllClear => !IsChecking && CountOf(DisplayGroup.Drifted) == 0 && CountOf(DisplayGroup.Missing) == 0;

    /// <summary>The <c>/</c> filter; <see cref="ItemFilter.None"/> shows everything.</summary>
    public ItemFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                SyncRows();
                var rows = Rows;
                if (Selected is null || !rows.Contains(Selected))
                {
                    SelectFirst();
                }
            }
        }
    }

    private ItemFilter _filter = ItemFilter.None;

    /// <summary><c>j</c>/<c>k</c> and the arrows: move the selection, staying within the list.</summary>
    public void MoveSelection(int delta)
    {
        var rows = Rows;
        if (rows.Count == 0)
        {
            return;
        }

        var at = Selected is null ? -1 : IndexOf(rows, Selected);
        Selected = rows[Math.Clamp(at + delta, 0, rows.Count - 1)];
    }

    /// <summary><c>h</c>: collapse the selected group (or the selected item's), selecting its header.</summary>
    public void Collapse()
    {
        if (FoldNotInSetup(open: false))
        {
            return;
        }

        if (Selected is CleanupViewModel or CleanupAppRow)
        {
            Cleanup!.IsExpanded = false;
            Selected = Cleanup;
            SyncRows();
        }
        else if (ListGroupOf(Selected) is { } group)
        {
            group.IsExpanded = false;
            Selected = group;
            SyncRows();
        }
    }

    /// <summary><c>l</c>: expand the selected group.</summary>
    public void Expand()
    {
        if (FoldNotInSetup(open: true))
        {
            return;
        }

        if (Selected is CleanupViewModel cleanup)
        {
            cleanup.IsExpanded = true;
            SyncRows();
        }
        else if (Selected is GroupViewModel group)
        {
            group.IsExpanded = true;
            SyncRows();
        }
    }

    /// <summary>Select <paramref name="item"/>, opening its group if it's collapsed (the command line's
    /// <c>:fix ghostty</c> can name an item that isn't on screen).</summary>
    public void Select(ItemViewModel item)
    {
        if (!Filter.Matches(item))
        {
            Filter = ItemFilter.None;   // otherwise the selection would be hidden
        }

        if (ListGroupOf(item) is { IsExpanded: false } group)
        {
            group.IsExpanded = true;
            SyncRows();
        }

        Selected = item;
    }

    /// <summary>The state of the selection: the selected state group, or the selected item's. The States list sets
    /// it: choosing another state selects that group's header (the selection already in that group stays), or its
    /// first item when the list isn't grouped by state, and an empty one is refused.</summary>
    public GroupViewModel? SelectedGroup
    {
        get => StateGroupOf(Selected);
        set
        {
            if (value is null || ReferenceEquals(value, SelectedGroup))
            {
                return;
            }

            if (Visible(value).Count == 0)
            {
                OnPropertyChanged();   // the control goes back to the group that is selected
                return;
            }

            if (Options.GroupBy == GroupBy.State)
            {
                Selected = value;
            }
            else
            {
                Select(Visible(value)[0]);
            }
        }
    }

    /// <summary>The Items list's group the selection is in: what <c>F</c> fixes, whatever the list is grouped by.</summary>
    public GroupViewModel? SelectedListGroup => ListGroupOf(Selected);

    /// <summary>The item with this id (case-insensitive), or null.</summary>
    public ItemViewModel? Find(string id) =>
        Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    // True while the selection is one the screen picked itself (the first row), not one the user moved to. Until
    // the user moves, the selection stays on the first row as results stream in and reorder the list; otherwise
    // whichever result came back first (an instant "can't check here") would keep the selection.
    private bool _autoSelected;
    private bool _choosing;

    private void SelectFirst()
    {
        _choosing = true;
        try
        {
            Choose(FirstRow());
        }
        finally
        {
            _choosing = false;
        }
    }

    // ── Checks ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>R</c> (all) or <c>r</c> (the selected item): check, streaming each result into its group as it
    /// arrives, then record every item's latest result in the fleet file.</summary>
    public async Task CheckAsync(IReadOnlyList<ItemViewModel>? which = null, CancellationToken ct = default)
    {
        var cleanup = which is null ? Cleanup?.RefreshAsync(ct: ct) : null;
        var targets = which ?? Items;
        _ui.Post(() =>
        {
            IsChecking = true;
            foreach (var item in targets)
            {
                item.IsBusy = true;
            }
        });

        try
        {
            await foreach (var result in _workspace.CheckAsync(targets.Select(i => i.Item), ct).ConfigureAwait(false))
            {
                lock (_latestGate)
                {
                    _latest[result.Item] = result;
                }

                _ui.Post(() =>
                {
                    Apply(result);
                    _byItem[result.Item].IsBusy = false;
                });
            }

            // A partial recheck still records every item's latest result: the fleet file is a whole snapshot,
            // and recording only the rechecked items would drop the rest.
            List<ItemResult> snapshot;
            lock (_latestGate)
            {
                snapshot = [.. _latest.Values];
            }

            await _workspace.RecordAsync(snapshot, _clock.GetUtcNow(), ct).ConfigureAwait(false);
            if (cleanup is not null)
            {
                await cleanup.ConfigureAwait(false);
            }
        }
        finally
        {
            _ui.Post(() =>
            {
                IsChecking = false;
                foreach (var item in targets)
                {
                    item.IsBusy = false;
                }

                OnPropertyChanged(nameof(CheckedAgo));
            });
        }

        AfterCheckNotInSetup(which);
    }

    public Task RecheckSelectedAsync() =>
        Selected is CleanupViewModel or CleanupAppRow ? Cleanup!.RefreshAsync()
        : SelectedItem is { } item ? CheckAsync([item]) : Task.CompletedTask;

    // ── Manual ticks ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>␣</c>: tick or untick the selected manual step or wish, save it, and recheck it, so it moves
    /// to Ok (or back) at once.</summary>
    public async Task ToggleTickAsync()
    {
        if (SelectedItem is not { IsTickable: true } item)
        {
            return;
        }

        var untick = _workspace.Context.Fleet.IsTicked(item.Id);
        if (untick)
        {
            await _workspace.UntickAsync(item.Id).ConfigureAwait(false);
        }
        else
        {
            await _workspace.TickAsync(item.Id, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)).ConfigureAwait(false);
        }

        await CheckAsync([item]).ConfigureAwait(false);

        // After the recheck, which writes the item's new state to the same file: one commit holds both.
        if (Options.CommitTicks)
        {
            var message = $"{(untick ? "Untick" : "Tick")} {item.Id} on {Host}";
            var commit = await _workspace.CommitFleetAsync(message).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (commit.Problem is { } problem)
                {
                    Message = $"Saved, but not committed: {problem}";
                }
                else if (commit.Committed)
                {
                    Log.Append($"committed: {message}");
                }
            });
        }
    }

    // ── Pages ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>o</c> and <c>i</c>: open one of the selected package's or toolchain's pages (<see cref="DetailViewModel.Pages"/>)
    /// in the default browser; over SSH, say it instead.</summary>
    public async Task OpenPageAsync(string? url)
    {
        if (url is null || UrlOpener.For(url, Os) is null)
        {
            return;
        }

        var said = await UrlOpener.OpenAsync(_workspace.Context.Transport, _workspace.Context.Target, url).ConfigureAwait(false);
        _ui.Post(() => Message = said);
    }

    // ── Backends ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Settings › Backends: turn these tools off, and check again the items that changes, so they move to
    /// (or back from) "can't check" at once.</summary>
    public async Task SetDisabledBackendsAsync(IReadOnlyCollection<string> names, CancellationToken ct = default)
    {
        var before = _workspace.Context.DisabledBackends;
        await _workspace.SetDisabledBackendsAsync(names, ct).ConfigureAwait(false);
        var after = _workspace.Context.DisabledBackends;
        var changed = Items.Where(i => BackendSwitches.NameFor(i.Item) is { } name && before.Contains(name) != after.Contains(name)).ToList();
        if (changed.Count > 0)
        {
            await CheckAsync(changed, ct).ConfigureAwait(false);
        }
    }

    // ── Fixes ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>f</c>: fix the selected item now.</summary>
    public Task FixSelectedAsync() =>
        SelectedItem is { } item ? FixAsync([item]) : Task.CompletedTask;

    /// <summary><c>F</c>: fix every item in <paramref name="group"/> (the Items list's selected group when null).</summary>
    /// <remarks>A drifted dotfile has edits on disk that the fix overwrites, so a group holding one asks first,
    /// whatever "Confirm before Fix all" says: that setting is about <c>⇧A</c>. Creating a missing file or re-running a
    /// script loses nothing, and stays instant.</remarks>
    public Task FixGroupAsync(GroupViewModel? group = null)
    {
        group ??= SelectedListGroup;
        if (group is null)
        {
            return Task.CompletedTask;
        }

        List<ItemViewModel> items = [.. group.Items];
        return items.Any(i => i is { Kind: ItemKind.Dotfile, Result.State: ItemState.Drifted })
            ? ConfirmAsync([.. items.Where(i => i.IsFixable)], $"Fix {group.Label}")
            : FixAsync(items);
    }

    /// <summary>Fix these items now (the command line's <c>:fix id…</c>), without asking.</summary>
    public Task FixItemsAsync(IEnumerable<ItemViewModel> items) => FixAsync([.. items]);

    /// <summary><c>⇧A</c>: fix everything fixable, after a yes when "Confirm before Fix all" is on.</summary>
    public async Task FixAllAsync()
    {
        var fixable = Items.Where(i => i.IsFixable).ToList();
        if (!Options.ConfirmFixAll)
        {
            await FixAsync(fixable).ConfigureAwait(false);
            return;
        }

        await ConfirmAsync(fixable, "Fix all").ConfigureAwait(false);
    }

    // Work out the plan and the dry run, and wait for a yes.
    private async Task ConfirmAsync(IReadOnlyList<ItemViewModel> items, string title)
    {
        var plan = await PlanAsync(items).ConfigureAwait(false);
        if (plan.IsEmpty)
        {
            return;
        }

        var preview = await new Fixer().PreviewAsync(plan, _workspace.Context).ConfigureAwait(false);
        _ui.Post(() => PendingFix = new FixConfirmation(plan, ToolText.Printable(preview), items) { Title = title });
    }

    public async Task ConfirmFixAsync()
    {
        if (PendingFix is not { } pending)
        {
            return;
        }

        _ui.Post(() => PendingFix = null);
        await ApplyAsync(pending.Plan).ConfigureAwait(false);
    }

    public void CancelFix() => PendingFix = null;

    /// <summary><c>d</c>: what fixing the selected item (or group) would do, written to the Log; changes nothing.</summary>
    public Task DryRunAsync() =>
        DryRunItemsAsync(SelectedItem is { } item ? [item] : SelectedListGroup?.Items.ToList() ?? []);

    /// <summary>What fixing <paramref name="items"/> would do, written to the Log; changes nothing.</summary>
    public async Task DryRunItemsAsync(IReadOnlyList<ItemViewModel> items)
    {
        var plan = await PlanAsync(items).ConfigureAwait(false);
        if (plan.IsEmpty)
        {
            return;
        }

        var preview = await new Fixer().PreviewAsync(plan, _workspace.Context).ConfigureAwait(false);
        _ui.Post(() =>
        {
            Log.Append("── dry run: chezmoi apply would ──");
            foreach (var action in plan.Actions)
            {
                Log.Append($"  {action.Description}");
            }

            foreach (var line in preview.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                Log.AppendPreview(line);
            }

            Message = $"Dry run: {plan.Actions.Count} change(s), nothing applied. See the Log.";
        });
    }

    private async Task FixAsync(IReadOnlyList<ItemViewModel> items)
    {
        var plan = await PlanAsync(items).ConfigureAwait(false);
        if (!plan.IsEmpty)
        {
            await ApplyAsync(plan).ConfigureAwait(false);
        }
    }

    private async Task<FixPlan> PlanAsync(IReadOnlyList<ItemViewModel> items)
    {
        var results = items.Where(i => i.IsFixable).Select(i => i.Result!).ToList();
        if (results.Count == 0)
        {
            _ui.Post(() => Message = "Nothing to fix there.");
            return new FixPlan([], []);
        }

        var plan = await new Fixer().PlanAsync(results, _workspace.Context).ConfigureAwait(false);
        if (plan.Refused.Count > 0)
        {
            _ui.Post(() =>
            {
                foreach (var refused in plan.Refused)
                {
                    Log.Append($"{refused.Id}: {refused.Summary}");
                }

                Message = plan.IsEmpty
                    ? plan.Refused[0].Summary
                    : $"{plan.Refused.Count} item(s) can't be fixed; see the Log.";
            });
        }

        return plan;
    }

    private async Task ApplyAsync(FixPlan plan)
    {
        var fixing = plan.Actions.SelectMany(a => a.Items).Distinct().Select(i => _byItem[i]).ToList();
        _ui.Post(() =>
        {
            foreach (var item in fixing)
            {
                item.IsBusy = true;
            }

            Log.Append($"── chezmoi apply: {string.Join(", ", fixing.Select(i => i.Id))} ──");
        });

        var outcome = await _workspace.ApplyFixAsync(plan, line => _ui.Post(() => Log.Append(line))).ConfigureAwait(false);
        _ui.Post(() => Message = outcome.Summary);

        // chezmoi succeeding isn't the machine matching: check the fixed items again.
        await CheckAsync(fixing).ConfigureAwait(false);
    }

    // ── Moving items between groups ──────────────────────────────────────────────────────────────────────

    private void Apply(ItemResult result)
    {
        var item = _byItem[result.Item];
        var from = item.Group;
        item.Result = result;
        var to = item.Group;
        var selected = ReferenceEquals(Selected, item);
        if (selected)
        {
            // A new result can change everything the detail shows: the facts, the fix, and the diff (gone, once
            // a fix has worked).
            _ = Detail.ShowAsync(item);
        }

        if (from == to)
        {
            return;
        }

        var was = selected ? IndexOf(Rows, item) : -1;

        if (from is { } old)
        {
            Groups.First(g => g.Group == old).Items.Remove(item);
        }

        if (to is { } now)
        {
            Groups.First(g => g.Group == now).Insert(item);
        }

        if (Options.GroupBy != GroupBy.State && to is not null)
        {
            var listed = ListGroupFor(item);
            listed.Items.Remove(item);   // its state decides its place
            listed.Insert(item);
        }

        SyncRows();
        if (selected && ListGroupOf(item) is { IsExpanded: true })
        {
            OnPropertyChanged(nameof(Selected));   // same item, new place: the view re-finds it
        }
        else if (selected)
        {
            // Fixed, it went into Ok, which is closed: the selection would vanish from the list. Select whatever
            // took its place instead, which is usually the next thing to fix.
            var rows = Rows;
            Choose(rows.Count == 0 ? null : rows[Math.Clamp(was, 0, rows.Count - 1)]);
        }
        else if (Selected is null || (_autoSelected && !ReferenceEquals(Selected, FirstRow())))
        {
            // A first run has no fleet file, so the list starts empty and nothing is selected; the first result
            // to arrive gives the screen a selected row (and the detail pane something to show), and it stays the
            // first row until the user moves.
            SelectFirst();
        }
    }

    /// <summary>Where the selection starts: the first item, not its group's header.</summary>
    private IStatusRow? FirstRow() => Rows.OfType<ItemViewModel>().FirstOrDefault() ?? Rows.FirstOrDefault();

    private GroupViewModel? StateGroupOf(IStatusRow? row) => row switch
    {
        GroupViewModel { Group: not null } group => group,
        ItemViewModel { Group: { } g } => Groups.First(x => x.Group == g),
        _ => null,
    };

    private GroupViewModel? ListGroupOf(IStatusRow? row) => row switch
    {
        GroupViewModel group => group,
        ItemViewModel { Group: not null } item when Options.GroupBy != GroupBy.State => ListGroupFor(item),
        _ => StateGroupOf(row),
    };

    // ── Grouping the list by kind, backend or stage ──────────────────────────────────────────────────────

    private readonly Dictionary<(GroupBy By, string Key), GroupViewModel> _otherGroups = [];
    private readonly List<(int Order, GroupViewModel Group)> _listed = [];

    /// <summary>The groups the Items pane shows, top to bottom.</summary>
    private IEnumerable<GroupViewModel> ListGroups =>
        Options.GroupBy == GroupBy.State ? Groups : _listed.Select(x => x.Group);

    // The group is kept when the grouping changes, so one the user closed stays closed if they come back to it.
    private GroupViewModel ListGroupFor(ItemViewModel item)
    {
        var (order, title, label) = Options.GroupBy switch
        {
            GroupBy.Kind => KindGroup(item.Kind),
            GroupBy.Stage => StageGroup(item.Stage),
            _ => BackendGroup(item.BackendName),
        };
        var key = (Options.GroupBy, title);
        if (!_otherGroups.TryGetValue(key, out var group))
        {
            _otherGroups[key] = group = new GroupViewModel(title, label, isExpanded: true);
        }

        if (!_listed.Exists(x => ReferenceEquals(x.Group, group)))
        {
            var at = _listed.FindIndex(x => x.Order > order || (x.Order == order && string.CompareOrdinal(x.Group.Title, title) > 0));
            _listed.Insert(at < 0 ? _listed.Count : at, (order, group));
        }

        return group;
    }

    private static (int Order, string Title, string Label) KindGroup(ItemKind kind) => kind switch
    {
        ItemKind.Dotfile => (0, "Dotfiles", "dotfiles"),
        ItemKind.Package => (1, "Packages", "packages"),
        ItemKind.Toolchain => (2, "Toolchains", "toolchains"),
        ItemKind.Setting => (3, "Settings", "settings"),
        ItemKind.Folder => (4, "Folders", "folders"),
        ItemKind.Manual => (5, "Manual", "manual"),
        _ => (6, "Wishes", "wishes"),
    };

    // Alphabetical, with the things only a person can do last, as Manual is on the state list.
    private static (int Order, string Title, string Label) BackendGroup(string backend) => backend switch
    {
        "" => (1, "other", "other"),
        "you" => (2, "you", "you"),
        _ => (0, backend, backend),
    };

    // In the order setup runs them, with everything it doesn't stage last.
    private static (int Order, string Title, string Label) StageGroup(int? stage) => stage is { } number
        ? (number, $"Stage {number}", $"stage {number}")
        : (int.MaxValue, "No stage", "items with no stage");

    private void Regroup()
    {
        foreach (var group in _otherGroups.Values)
        {
            group.Items.Clear();
        }

        _listed.Clear();
        if (Options.GroupBy != GroupBy.State)
        {
            foreach (var item in Items.Where(i => i.Group is not null))
            {
                ListGroupFor(item).Insert(item);
            }
        }

        SyncRows();
        if (_autoSelected)
        {
            SelectFirst();
        }
        else
        {
            KeepSelectionOnTheList();
            OnPropertyChanged(nameof(Selected));   // same row, new place: the view re-finds it
            OnPropertyChanged(nameof(SelectedListGroup));
        }
    }

    private static int IndexOf(IReadOnlyList<IStatusRow> rows, IStatusRow row)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (ReferenceEquals(rows[i], row))
            {
                return i;
            }
        }

        return -1;
    }

    private string Ago(DateTimeOffset? at)
    {
        if (at is not { } then)
        {
            return "never";
        }

        var span = _clock.GetUtcNow() - then;
        return span.TotalSeconds < 60 ? $"{Math.Max(0, (int)span.TotalSeconds)}s ago"
            : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes}m ago"
            : span.TotalHours < 24 ? $"{(int)span.TotalHours}h ago"
            : $"{(int)span.TotalDays}d ago";
    }
}

/// <summary>How the status line's message reads: plain, or the outcome of a command (the terminal pane's) that went well
/// or failed.</summary>
public enum MessageTone
{
    Plain,
    Ok,
    Failed,
}
