using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

/// <summary>Which part of the Add item form has the keys.</summary>
public enum AddItemField
{
    Kind,
    Id,
    Note,
    Check,
    Set,
    Runtime,
    Installer,
    Version,
    FnmDefault,
}

/// <summary>One radio button of the form's kinds. A radio button writes false to the one it replaces, which only
/// choosing another kind should change.</summary>
public sealed partial class AddItemKind(AddItemViewModel owner, ItemKind kind, string help) : ObservableObject
{
    public ItemKind Kind { get; } = kind;

    public string Label => Kind.ToString();

    public string Help { get; } = help;

    public bool IsSelected
    {
        get => owner.Kind == this;
        set
        {
            if (value)
            {
                owner.Kind = this;
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>One radio button of a toolchain's runtime or installer row: a choice from the runtime catalog.</summary>
public sealed partial class AddItemOption(Func<AddItemOption, bool> isSelected, Action<AddItemOption> select, string label, object value, string? help = null)
    : ObservableObject
{
    public string Label { get; } = label;

    /// <summary>The runtime's id, or the <see cref="RuntimeInstall"/> chosen.</summary>
    public object Value { get; } = value;

    public string? Help { get; } = help;

    public bool IsSelected
    {
        get => isSelected(this);
        set
        {
            if (value)
            {
                select(this);
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>The Add item screen: a manual step, wish, setting or toolchain, without editing <c>hermitcrab.yaml</c> by hand.</summary>
public sealed partial class AddItemViewModel : ObservableObject
{
    private readonly RepoActions _actions;
    private readonly Action<string?> _finished;
    private readonly IReadOnlyList<Tweak> _tweaks;

    /// <param name="actions">What writes the item.</param>
    /// <param name="finished">The form is over; takes what to tell the user, or null when it was cancelled.</param>
    public AddItemViewModel(RepoActions actions, Action<string?> finished)
    {
        _actions = actions;
        _finished = finished;
        _tweaks = TweakCatalog.For(actions.TargetOs);
        Kinds =
        [
            new(this, ItemKind.Manual, "A step only you can do, ticked off per machine."),
            new(this, ItemKind.Wish, "Something you'd like set up some day."),
            new(this, ItemKind.Setting, $"{OsName} only. Set becomes a chezmoi script: f runs it, and so does chezmoi apply."),
            new(this, ItemKind.Toolchain, "A runtime and who installs it. The rest of the repo is written to match; f installs it."),
        ];
        _kind = Kinds[0];
        Runtimes = [.. RuntimeCatalog.All
            .Where(r => r.Offered(actions.TargetOs).Count > 0)
            .Select(r => new AddItemOption(o => ReferenceEquals(o, Runtime), o => Runtime = o, r.Name, r.Id))];
        _runtime = Runtimes[0];
        Offer();
    }

    public IReadOnlyList<AddItemKind> Kinds { get; }

    /// <summary>The runtimes this OS can have a toolchain for.</summary>
    public IReadOnlyList<AddItemOption> Runtimes { get; }

    /// <summary>Who can install <see cref="Runtime"/> on this OS.</summary>
    public ObservableCollection<AddItemOption> Installers { get; } = [];

    /// <summary>The picker's list: the catalog's tweaks that match <see cref="Query"/>.</summary>
    public ObservableCollection<Tweak> Matches { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetting), nameof(IsToolchain), nameof(Title), nameof(IdPlaceholder))]
    private AddItemKind _kind;

    [ObservableProperty]
    private AddItemOption _runtime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallerHelp), nameof(VersionLabel), nameof(IsFnm))]
    private AddItemOption? _installer;

    /// <summary>Through fnm: this toolchain is the one fnm defaults to, where a machine has several.</summary>
    [ObservableProperty]
    private bool _fnmDefault;

    [ObservableProperty]
    private string _version = "";

    /// <summary>The picker is showing in place of the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private bool _isBrowsing;

    [ObservableProperty]
    private string _query = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTweak), nameof(SelectedTested))]
    private Tweak? _selectedTweak;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTyping), nameof(Hint))]
    private AddItemField _focus;

    [ObservableProperty]
    private string _id = "";

    [ObservableProperty]
    private string _note = "";

    [ObservableProperty]
    private string _check = "";

    [ObservableProperty]
    private string _set = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private string? _problem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private bool _isBusy;

    public bool IsSetting => Kind.Kind == ItemKind.Setting;

    public bool IsToolchain => Kind.Kind == ItemKind.Toolchain;

    /// <summary>What the chosen installer does here, and what the shell needs for it.</summary>
    public string? InstallerHelp => ChosenInstall is { } install
        ? install.Shell is { } shell ? $"{install.Description} Shell: {shell}" : install.Description
        : null;

    public string VersionLabel => $"Version: {string.Join(", ", Versions)}{(ChosenInstall is { Versions.Count: > 0 } ? "" : ", or another")}";

    public string IdPlaceholder => IsToolchain ? (string)Runtime.Value : "1password-signin";

    private Runtime ChosenRuntime => RuntimeCatalog.Find((string)Runtime.Value)!;

    private RuntimeInstall? ChosenInstall => Installer?.Value as RuntimeInstall;

    public bool IsFnm => ChosenInstall?.Via == RuntimeCatalog.ViaName(ToolchainInstaller.Fnm);

    private IReadOnlyList<string> Versions => ChosenInstall is { Versions.Count: > 0 } install ? install.Versions : ChosenRuntime.Versions;

    public bool ShowsHint => !IsBusy && Problem is null;

    public bool IsTyping => Focus is not (AddItemField.Kind or AddItemField.Runtime or AddItemField.Installer or AddItemField.FnmDefault);

    public bool HasCatalog => _tweaks.Count > 0;

    public bool HasSelectedTweak => SelectedTweak is not null;

    public string? SelectedTested => SelectedTweak?.Tested is { } tested ? $"Last tested on {tested}" : null;

    public string Title => IsBrowsing ? "Browse tweaks" : IsToolchain ? "Add a toolchain" : "Add a step or setting";

    public string Hint => Focus switch
    {
        AddItemField.Kind when HasCatalog => "/ browse tweaks · tab move · ←→ kind · ↵ add · esc cancel",
        AddItemField.Runtime or AddItemField.Installer => "←→ choose · tab move · ↵ add to hermitcrab.yaml · esc cancel",
        AddItemField.FnmDefault => "space or ←→ tick · tab move · ↵ add to hermitcrab.yaml · esc cancel",
        _ => "tab move · ←→ kind · ↵ add to hermitcrab.yaml · esc cancel",
    };

    private bool OnWindows => _actions.TargetOs == TargetOs.Windows;

    private string OsName => _actions.TargetOs switch
    {
        TargetOs.Windows => "Windows",
        TargetOs.MacOS => "macOS",
        _ => "Linux",
    };

    private string Shell => OnWindows ? "PowerShell" : "sh";

    public string CheckLabel => $"Check: a {Shell} command that exits 0 when it's set";

    public string SetLabel => $"Set: optional, the {Shell} command that sets it";

    public string CheckPlaceholder => OnWindows
        ? "exit [int]((Get-ItemProperty 'HKCU:\\Control Panel\\Desktop').AutoColorization -ne 1)"
        : "defaults read com.apple.dock autohide | grep -q 1";

    public string SetPlaceholder => OnWindows
        ? "Set-ItemProperty 'HKCU:\\Control Panel\\Desktop' AutoColorization 1"
        : "defaults write com.apple.dock autohide -bool true";

    partial void OnKindChanged(AddItemKind value)
    {
        foreach (var kind in Kinds)
        {
            kind.Refresh();
        }

        if (Focus is AddItemField.Check or AddItemField.Set && !IsSetting
            || Focus is AddItemField.Runtime or AddItemField.Installer or AddItemField.Version or AddItemField.FnmDefault && !IsToolchain)
        {
            Focus = AddItemField.Note;
        }

        if (IsToolchain && Id.Length == 0)
        {
            Id = (string)Runtime.Value;
        }
    }

    // A new runtime: its installers here, the same installer as before when it has one, and its id when the id was the
    // last runtime's.
    partial void OnRuntimeChanged(AddItemOption? oldValue, AddItemOption newValue)
    {
        foreach (var runtime in Runtimes)
        {
            runtime.Refresh();
        }

        if (oldValue is not null && Id == (string)oldValue.Value)
        {
            Id = (string)newValue.Value;
        }

        Offer();
        OnPropertyChanged(nameof(IdPlaceholder));
    }

    // A new installer: its first version, unless the one typed is one it takes.
    partial void OnInstallerChanged(AddItemOption? value)
    {
        if (Focus == AddItemField.FnmDefault && !IsFnm)
        {
            Focus = AddItemField.Installer;
        }

        foreach (var installer in Installers)
        {
            installer.Refresh();
        }

        if (ChosenInstall is { } install && (Version.Length == 0 || !install.Takes(Version) || !Versions.Contains(Version, StringComparer.Ordinal)))
        {
            Version = Versions.FirstOrDefault() ?? "";
        }
    }

    private static ToolchainInstaller Via(RuntimeInstall install) => Enum.Parse<ToolchainInstaller>(install.Via!, ignoreCase: true);

    private void Offer()
    {
        // An OS's default for an installer is named for it; another of its installers carries its own name too.
        var before = ChosenInstall;
        var os = _actions.TargetOs;
        Installers.Clear();
        foreach (var install in ChosenRuntime.Choices(os))
        {
            var isDefault = ReferenceEquals(install, ChosenRuntime.Installer(Via(install), os));
            Installers.Add(new AddItemOption(o => ReferenceEquals(o, Installer), o => Installer = o,
                isDefault ? install.Via! : $"{install.Via} · {install.Variant}", install, install.Description));
        }

        Installer = Installers.FirstOrDefault(i => i.Value is RuntimeInstall r && r.Via == before?.Via && r.Variant == before?.Variant)
            ?? Installers.FirstOrDefault(i => i.Value is RuntimeInstall r && r.Via == before?.Via)
            ?? Installers.FirstOrDefault();
    }

    partial void OnQueryChanged(string value) => Filter();

    /// <summary>Open the picker over the whole catalog. Does nothing on an OS without one.</summary>
    public void Browse()
    {
        if (HasCatalog)
        {
            Query = "";
            Filter();
            IsBrowsing = true;
        }
    }

    public void CloseBrowser() => IsBrowsing = false;

    /// <summary>↑↓ and PgUp/PgDn on the picker's list.</summary>
    public void MoveMatch(int delta)
    {
        if (Matches.Count > 0)
        {
            var at = SelectedTweak is null ? -1 : Matches.IndexOf(SelectedTweak);
            SelectedTweak = Matches[Math.Clamp(at + delta, 0, Matches.Count - 1)];
        }
    }

    /// <summary>↵ on the picker: fill in the form from the highlighted tweak. Nothing is written until the form's own
    /// ↵, so the commands can be read and changed first.</summary>
    public void UseSelected()
    {
        if (SelectedTweak is not { } tweak)
        {
            return;
        }

        Kind = Kinds.Single(k => k.Kind == ItemKind.Setting);
        Id = tweak.Id;
        Note = tweak.Description;
        Check = tweak.Check;
        Set = tweak.Set;
        Problem = null;
        IsBrowsing = false;
        Focus = AddItemField.Id;
    }

    private void Filter()
    {
        Matches.Clear();
        foreach (var tweak in _tweaks.Where(t => TweakCatalog.Matches(t, Query)))
        {
            Matches.Add(tweak);
        }

        SelectedTweak = Matches.FirstOrDefault();
    }

    /// <summary>Tab and ↑↓: to the next part of the form, wrapping round.</summary>
    public void Move(int delta)
    {
        AddItemField[] fields = IsSetting ? [AddItemField.Kind, AddItemField.Id, AddItemField.Note, AddItemField.Check, AddItemField.Set]
            : IsToolchain && IsFnm ? [AddItemField.Kind, AddItemField.Runtime, AddItemField.Installer, AddItemField.FnmDefault, AddItemField.Version, AddItemField.Id, AddItemField.Note]
            : IsToolchain ? [AddItemField.Kind, AddItemField.Runtime, AddItemField.Installer, AddItemField.Version, AddItemField.Id, AddItemField.Note]
            : [AddItemField.Kind, AddItemField.Id, AddItemField.Note];
        Focus = fields[(Array.IndexOf(fields, Focus) + delta + fields.Length) % fields.Length];
    }

    /// <summary>←→ on whichever row of choices has the keys: the kinds, the runtimes or the installers.</summary>
    public void MoveChoice(int delta)
    {
        switch (Focus)
        {
            case AddItemField.Runtime:
                Runtime = Runtimes[Math.Clamp(Runtimes.ToList().IndexOf(Runtime) + delta, 0, Runtimes.Count - 1)];
                break;
            case AddItemField.Installer when Installers.Count > 0:
                Installer = Installers[Math.Clamp(Installers.IndexOf(Installer!) + delta, 0, Installers.Count - 1)];
                break;
            case AddItemField.FnmDefault:
                FnmDefault = !FnmDefault;
                break;
            default:
                MoveKind(delta);
                break;
        }
    }

    /// <summary>←→ on the kinds.</summary>
    public void MoveKind(int delta)
    {
        var at = Kinds.ToList().IndexOf(Kind);
        Kind = Kinds[Math.Clamp(at + delta, 0, Kinds.Count - 1)];
    }

    public async Task AddAsync()
    {
        if (IsBusy)
        {
            return;
        }

        Problem = null;
        IsBusy = true;
        try
        {
            var result = IsToolchain && ChosenInstall is { } install
                ? await _actions.AddToolchainAsync((string)Runtime.Value, Via(install), Version, Id, Note, install.Variant, IsFnm && FnmDefault)
                : await _actions.AddItemAsync(Kind.Kind, Id, Note, Check, Set);
            if (result.Ok)
            {
                _finished(result.Summary);
            }
            else
            {
                Problem = result.Problem;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Cancel()
    {
        if (!IsBusy)
        {
            _finished(null);
        }
    }
}
