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

/// <summary>One row of the Settings form.</summary>
/// <param name="Section">The Sections pane entry it belongs to.</param>
/// <param name="Help">What the right-hand pane says about it.</param>
public sealed record SettingRow(SettingKind Kind, string Section, string Label, string Help)
{
    internal Func<bool>? Get { get; init; }

    internal Action<bool>? Set { get; init; }

    internal Func<string?>? GetText { get; init; }

    internal Action<string?>? SetText { get; init; }

    public BackendStatus? Backend { get; init; }

    public bool IsOn => Get?.Invoke() == true;

    public string? Text => GetText?.Invoke();
}

/// <summary>
/// The Settings screen (design S1): the backends HermitCrab found, and the settings that change how the status
/// screen behaves. Changes are saved by the preferences service as they're made (it debounces the write), and
/// the ones the status screen can apply now are applied now.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly HermitCrabPreferences _prefs;
    private readonly StatusViewModel _status;
    private readonly Func<CancellationToken, Task<IReadOnlyList<BackendStatus>>> _probe;
    private IReadOnlyList<BackendStatus>? _backends;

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
        Apply();
    }

    /// <summary>Where the settings are saved: <c>~/Library/Application Support/HermitCrab/preferences.json</c>.</summary>
    public string Path { get; }

    [ObservableProperty]
    private int _selectedIndex;

    /// <summary>The text being typed into a field, or null when not editing.</summary>
    [ObservableProperty]
    private string? _editing;

    public IReadOnlyList<string> Sections { get; } = ["Backends", "General"];

    public SettingRow Selected => Rows[Math.Clamp(SelectedIndex, 0, Rows.Count - 1)];

    public bool IsProbing => _backends is null;

    /// <summary>Every row, top to bottom: the backends, then the general settings.</summary>
    public IReadOnlyList<SettingRow> Rows
    {
        get
        {
            var status = _prefs.Status;
            var rows = new List<SettingRow>();
            foreach (var backend in _backends ?? [])
            {
                rows.Add(new SettingRow(SettingKind.Backend, "Backends", backend.Name, BackendHelp(backend)) { Backend = backend });
            }

            rows.Add(new SettingRow(SettingKind.Toggle, "General", "Run all checks on launch",
                "Check every item when HermitCrab opens. Off, the screen shows the last results from the fleet file until you press R.")
            { Get = () => status.CheckOnLaunch, Set = v => status.CheckOnLaunch = v });
            rows.Add(new SettingRow(SettingKind.Toggle, "General", "Confirm before Fix all",
                "⇧A shows what chezmoi apply will do, and the dry-run diff, and waits for a yes. Off, it fixes at once.")
            { Get = () => status.ConfirmFixAll, Set = v => status.ConfirmFixAll = v });
            rows.Add(new SettingRow(SettingKind.Toggle, "General", "Show ok items expanded",
                "Open the Ok group when the screen starts. It's usually the longest group and the least interesting.")
            { Get = () => status.ShowOkExpanded, Set = v => status.ShowOkExpanded = v });
            rows.Add(new SettingRow(SettingKind.Text, "General", "Spec repo",
                "The chezmoi source with hermitcrab.yaml. Empty means wherever `chezmoi source-path` says. --source on the command line wins. Takes effect next launch.")
            { GetText = () => status.SpecRepo, SetText = v => status.SpecRepo = string.IsNullOrWhiteSpace(v) ? null : v.Trim() });
            return rows;
        }
    }

    /// <summary>Find the backends (once): runs the tools' <c>--version</c>.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_backends is not null)
        {
            return;
        }

        var found = await _probe(ct);
        var selected = Selected;
        _backends = found;
        SelectedIndex = Math.Max(0, Rows.ToList().FindIndex(r => r.Label == selected.Label));
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsProbing));
    }

    public void Move(int delta) => SelectedIndex = Math.Clamp(SelectedIndex + delta, 0, Rows.Count - 1);

    /// <summary><c>␣</c> or <c>↵</c> on a row: flip a checkbox, or start editing a field.</summary>
    public void Activate()
    {
        switch (Selected)
        {
            case { Kind: SettingKind.Toggle } toggle:
                toggle.Set!(!toggle.IsOn);
                Apply();
                OnPropertyChanged(nameof(Rows));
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
        if (Editing is { } text && Selected.SetText is { } set)
        {
            set(text);
            _status.Message = "Saved. The spec repo takes effect the next time HermitCrab starts.";
        }

        Editing = null;
        OnPropertyChanged(nameof(Rows));
    }

    public void CancelEdit() => Editing = null;

    partial void OnSelectedIndexChanged(int value) => OnPropertyChanged(nameof(Selected));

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
