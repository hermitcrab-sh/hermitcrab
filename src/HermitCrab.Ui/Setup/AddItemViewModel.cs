using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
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

/// <summary>The Add item screen: a manual step, wish or setting, without editing <c>hermitcrab.yaml</c> by hand.</summary>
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
        ];
        _kind = Kinds[0];
    }

    public IReadOnlyList<AddItemKind> Kinds { get; }

    /// <summary>The picker's list: the catalog's tweaks that match <see cref="Query"/>.</summary>
    public ObservableCollection<Tweak> Matches { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetting))]
    private AddItemKind _kind;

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

    public bool ShowsHint => !IsBusy && Problem is null;

    public bool IsTyping => Focus != AddItemField.Kind;

    public bool HasCatalog => _tweaks.Count > 0;

    public bool HasSelectedTweak => SelectedTweak is not null;

    public string? SelectedTested => SelectedTweak?.Tested is { } tested ? $"Last tested on {tested}" : null;

    public string Title => IsBrowsing ? "Browse tweaks" : "Add a step or setting";

    public string Hint => Focus == AddItemField.Kind && HasCatalog
        ? "/ browse tweaks · tab move · ←→ kind · ↵ add · esc cancel"
        : "tab move · ←→ kind · ↵ add to hermitcrab.yaml · esc cancel";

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

        if (Focus is AddItemField.Check or AddItemField.Set && !IsSetting)
        {
            Focus = AddItemField.Note;
        }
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
        AddItemField[] fields = IsSetting
            ? [AddItemField.Kind, AddItemField.Id, AddItemField.Note, AddItemField.Check, AddItemField.Set]
            : [AddItemField.Kind, AddItemField.Id, AddItemField.Note];
        Focus = fields[(Array.IndexOf(fields, Focus) + delta + fields.Length) % fields.Length];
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
            var result = await _actions.AddItemAsync(Kind.Kind, Id, Note, Check, Set);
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
