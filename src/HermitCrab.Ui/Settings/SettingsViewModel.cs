using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Backends;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Settings;

/// <summary>What a Settings row is.</summary>
public enum SettingKind
{
    /// <summary>A backend in the table: read-only, shown with its version and path.</summary>
    Backend,

    /// <summary>A checkbox: <c>␣</c> toggles it.</summary>
    Toggle,

    /// <summary>A text field: <c>↵</c> edits it.</summary>
    Text,
}

/// <summary>
/// One row of the Settings form. Observable, so a control can show it and change it: a check box binds
/// <see cref="IsOn"/> both ways, and a text box binds <see cref="Field"/>, which takes typing only while the row is
/// being edited (<see cref="Draft"/>).
/// </summary>
/// <param name="section">The Sections pane entry it belongs to.</param>
/// <param name="help">What the help pane says about it.</param>
public sealed partial class SettingRow(SettingKind kind, string section, string label, string help) : ObservableObject
{
    public SettingKind Kind { get; } = kind;

    public string Section { get; } = section;

    public string Label { get; } = label;

    public string Help { get; } = help;

    internal Func<bool>? Get { get; init; }

    internal Action<bool>? Set { get; init; }

    internal Func<string?>? GetText { get; init; }

    internal Action<string?>? SetText { get; init; }

    /// <summary>Called after <see cref="IsOn"/> changes the preferences: the owner applies what it can.</summary>
    internal Action? Changed { get; set; }

    public BackendStatus? Backend { get; init; }

    public bool IsBackend => Kind == SettingKind.Backend;

    public bool IsToggle => Kind == SettingKind.Toggle;

    public bool IsText => Kind == SettingKind.Text;

    /// <summary>A checkbox's value. Setting it saves the preference.</summary>
    public bool IsOn
    {
        get => Get?.Invoke() == true;
        set
        {
            if (Set is null || value == IsOn)
            {
                return;
            }

            Set(value);
            Changed?.Invoke();
            OnPropertyChanged();
        }
    }

    /// <summary>A text field's saved value; null when it's empty.</summary>
    public string? Text => GetText?.Invoke();

    /// <summary>The text being typed into the field, or null when it isn't being edited.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(Field))]
    private string? _draft;

    public bool IsEditing => Draft is not null;

    /// <summary>What the field shows: the draft while editing, else the saved value. Writes are typing, and are
    /// kept only while editing.</summary>
    public string? Field
    {
        get => Draft ?? Text;
        set
        {
            if (Draft is not null)
            {
                Draft = value ?? "";
            }
        }
    }

    internal void Refresh()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Field));
    }
}

/// <summary>
/// The Settings screen (design S1): the backends HermitCrab found, and the settings that change how the status
/// screen behaves. Changes are saved by the preferences service as they're made (it debounces the write), and
/// the ones the status screen can apply now are applied now.
///
/// <para><see cref="Rows"/> is one collection for the screen's life, so a list control keeps its containers and
/// selection: the backends are inserted above the general settings once they're found. The selection is
/// settable both by index (keys) and by row (<see cref="Selected"/>, which a list binds both ways).</para>
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly HermitCrabPreferences _prefs;
    private readonly StatusViewModel _status;
    private readonly Func<CancellationToken, Task<IReadOnlyList<BackendStatus>>> _probe;
    private readonly ObservableCollection<SettingRow> _rows;
    private bool _probed;

    /// <param name="prefs">The preferences being edited (the service's <c>Current</c>).</param>
    /// <param name="path">Where they're saved, for the screen's hint.</param>
    /// <param name="status">The status screen, which some settings apply to at once.</param>
    /// <param name="probe">Finds the backends; run when Settings first opens.</param>
    public SettingsViewModel(HermitCrabPreferences prefs, string path, StatusViewModel status,
        Func<CancellationToken, Task<IReadOnlyList<BackendStatus>>> probe)
    {
        _prefs = prefs;
        _status = status;
        _probe = probe;
        Path = path;
        _rows = new ObservableCollection<SettingRow>(GeneralRows());
        foreach (var row in _rows)
        {
            row.Changed = Apply;
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingRow.Draft) && ReferenceEquals(row, Selected))
                {
                    Editing = row.Draft;   // typed into the field's text box
                }
            };
        }

        Rows = new ReadOnlyObservableCollection<SettingRow>(_rows);
        Apply();
    }

    /// <summary>Where the settings are saved: <c>~/Library/Application Support/HermitCrab/preferences.json</c>.</summary>
    public string Path { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected), nameof(SelectedSection))]
    private int _selectedIndex;

    /// <summary>The text being typed into a field, or null when not editing.</summary>
    [ObservableProperty]
    private string? _editing;

    public IReadOnlyList<string> Sections { get; } = ["Backends", "General"];

    /// <summary>The highlighted row. A list sets it when the user picks a row; a null write (a list clearing its
    /// selection while its items change) is ignored. Picking another row while a field is being edited keeps the
    /// edit first, as ↵ does (settings are saved as you go), so the list, the view model and keyboard focus all
    /// move to the row picked.</summary>
    public SettingRow Selected
    {
        get => Rows[Math.Clamp(SelectedIndex, 0, Rows.Count - 1)];
        set
        {
            if (value is null || _rows.IndexOf(value) is not (>= 0 and var index) || index == SelectedIndex)
            {
                return;
            }

            if (Editing is not null)
            {
                Commit();
            }

            SelectedIndex = index;
        }
    }

    /// <summary>The Sections entry the highlighted row is in. Choosing one highlights its first row.</summary>
    public string? SelectedSection
    {
        get => Selected.Section;
        set
        {
            if (value is not null && value != Selected.Section && _rows.FirstOrDefault(r => r.Section == value) is { } first)
            {
                Selected = first;
            }
        }
    }

    public bool IsProbing => !_probed;

    /// <summary>Every row, top to bottom: the backends (once found), then the general settings.</summary>
    public ReadOnlyObservableCollection<SettingRow> Rows { get; }

    /// <summary>Find the backends (once): runs the tools' <c>--version</c>.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_probed)
        {
            return;
        }

        var found = await _probe(ct);
        if (_probed)
        {
            return;
        }

        var selected = Selected;
        _probed = true;
        for (var i = 0; i < found.Count; i++)
        {
            var backend = found[i];
            _rows.Insert(i, new SettingRow(SettingKind.Backend, "Backends", backend.Name, BackendHelp(backend)) { Backend = backend });
        }

        SelectedIndex = _rows.IndexOf(selected);
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsProbing));
    }

    public void Move(int delta) => SelectedIndex = Math.Clamp(SelectedIndex + delta, 0, Rows.Count - 1);

    /// <summary><c>␣</c> or <c>↵</c> on a row: flip a checkbox, or start editing a field.</summary>
    public void Activate()
    {
        switch (Selected)
        {
            case { Kind: SettingKind.Toggle } toggle:
                toggle.IsOn = !toggle.IsOn;
                break;
            case { Kind: SettingKind.Text } text:
                Editing = text.Text ?? "";
                break;
        }
    }

    public void Type(char c) => Editing += c;

    public void Backspace()
    {
        if (Editing is { Length: > 0 } text)
        {
            Editing = text[..^1];
        }
    }

    /// <summary><c>↵</c> while editing: keep the text.</summary>
    public void Commit()
    {
        var row = Selected;
        if (Editing is { } text && row.SetText is { } set)
        {
            set(text);
            _status.Message = "Saved. The spec repo takes effect the next time HermitCrab starts.";
        }

        Editing = null;
        row.Refresh();
    }

    public void CancelEdit() => Editing = null;

    // The field being edited shows the draft; ending the edit puts the saved value back.
    partial void OnEditingChanged(string? value)
    {
        if (Selected is { Kind: SettingKind.Text } row)
        {
            row.Draft = value;
        }
    }

    private IEnumerable<SettingRow> GeneralRows()
    {
        var status = _prefs.Status;
        yield return new SettingRow(SettingKind.Toggle, "General", "Run all checks on launch",
            "Check every item when HermitCrab opens. Off, the screen shows the last results from the fleet file until you press R.")
        { Get = () => status.CheckOnLaunch, Set = v => status.CheckOnLaunch = v };
        yield return new SettingRow(SettingKind.Toggle, "General", "Confirm before Fix all",
            "⇧A shows what chezmoi apply will do, and the dry-run diff, and waits for a yes. Off, it fixes at once.")
        { Get = () => status.ConfirmFixAll, Set = v => status.ConfirmFixAll = v };
        yield return new SettingRow(SettingKind.Toggle, "General", "Show ok items expanded",
            "Open the Ok group when the screen starts. It's usually the longest group and the least interesting.")
        { Get = () => status.ShowOkExpanded, Set = v => status.ShowOkExpanded = v };
        yield return new SettingRow(SettingKind.Text, "General", "Spec repo",
            "The chezmoi source with hermitcrab.yaml. Empty means wherever `chezmoi source-path` says. --source on the command line wins. Takes effect next launch.")
        { GetText = () => status.SpecRepo, SetText = v => status.SpecRepo = string.IsNullOrWhiteSpace(v) ? null : v.Trim() };
    }

    // What the status screen can use straight away.
    private void Apply()
    {
        var prefs = _prefs.Status;
        _status.Options = new StatusOptions(prefs.ConfirmFixAll, prefs.ShowOkExpanded);
        var ok = _status.Groups.First(g => g.Group == DisplayGroup.Ok);
        if (ok.IsExpanded != prefs.ShowOkExpanded)
        {
            ok.IsExpanded = prefs.ShowOkExpanded;
            _status.RefreshRows();
        }
    }

    private static string BackendHelp(BackendStatus backend) => backend switch
    {
        { Applies: false } => $"{backend.Name} isn't used on this OS; its items show as can't check here.",
        { Found: false } => $"{backend.Name} wasn't found, so its items can't be checked. Install it, or put it on PATH.",
        { Name: "chezmoi" } => "Every fix runs through chezmoi apply. Packages install through run_onchange_ scripts when the Brewfile or WinGet YAML changes.",
        { Name: "brew" } => "Checks packages with brew bundle check against the Brewfile. Never installs anything itself.",
        _ => "Checks packages with winget configure test against configuration.dsc.yaml. Never installs anything itself.",
    };
}
