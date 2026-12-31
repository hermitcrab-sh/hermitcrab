using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using Text = HermitCrab.Engine.Library.LibraryText;

namespace HermitCrab.Ui.Setup;

public sealed partial class AddItemViewModel
{
    private CatalogItem? _profileItem;
    private ProfileField? _originalToolchain;

    private bool IsComposition => _actions.IsComposition;

    private bool ProfileToolchain => IsComposition && IsToolchain;

    private string CompositionDestination => _actions.EditGroup is { } group
        ? $"{SpecLoader.FileName} · group {group}" : SpecLoader.FileName;

    // Returning from the custom fields can reopen the same entry. Only _tweak is saved.
    private Tweak? _lastSettingChoice;

    public bool UsesSettingPicker => IsComposition && ShowsLibrary && !OnWindows;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(HasSettingAlternatives))]
    private IReadOnlyList<AddItemOption> _settingOptions = [];

    public bool HasSettingAlternatives => SettingOptions.Count > 1;

    [ObservableProperty]
    private IReadOnlyList<LibraryLine> _settingDetails = [];

    // A search may have hidden siblings. Offer the whole slot in catalog order, without
    // touching the custom draft or using the browser's transient highlight to save.
    private void OfferSetting(Tweak selected)
    {
        SettingOptions = [.. _tweaks.Where(t => t.Slot == selected.Slot).Select(t =>
            new AddItemOption(_ => _tweak == t, _ => ChooseSetting(t), Text.Line(t.Choice ?? t.Title), t))];
        ChooseSetting(selected);
    }

    private void ChooseSetting(Tweak choice)
    {
        _lastSettingChoice = _tweak = choice;
        foreach (var option in SettingOptions)
        {
            option.Refresh();
        }

        MachineTitle = Text.Line(choice.Title);
        MachineText = $"Save this choice in {CompositionDestination}. No scripts run or get pinned.";
        var details = new List<LibraryLine>
        {
            new("Effect", Text.Line(choice.Description)),
            new("Library", Text.Line(choice.Ref.ToString())),
        };
        if (choice.DefaultChoice is { } fallback)
        {
            details.Add(new("Default", Text.Line(fallback)));
        }

        details.Add(new("Check", Text.Plain(choice.Check)));
        details.Add(new("Apply", Text.Plain(choice.Set)));
        SettingDetails = details;
        Problem = null;
        Focus = AddItemField.SettingChoice;
    }

    /// <summary>Edit the source declaration. The catalog row may combine several groups'
    /// versions and supply an implicit default, so neither value comes from the row.</summary>
    public static AddItemViewModel ForProfileToolchain(RepoActions actions, CatalogItem item, Action<ItemEdited?> edited)
    {
        var form = new AddItemViewModel(actions, _ => edited(null)) { _profileItem = item, _edited = edited };
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Toolchain);
        form.Focus = AddItemField.Installer;
        var runtime = form.Runtimes.FirstOrDefault(r => (string)r.Value == item.Item.Runtime);
        if (runtime is null || actions.ProfileToolchain((string)runtime.Value) is not { } field)
        {
            form.EditBlocked = $"Can't identify a single declaration for {item.Id} in {form.CompositionDestination}. Check the source before editing.";
            return form;
        }

        form.Runtime = runtime;
        if (form.Installers.FirstOrDefault(i => i.Label == field.Via) is not { } installer)
        {
            form.EditBlocked = $"The installer {field.Via} isn't available on this OS. Edit {SpecLoader.FileName} directly.";
            return form;
        }

        form.Installer = installer;
        form.Version = field.Value;
        form.PreferredVersion = field.Default;
        form._originalToolchain = field;
        form.UpdateToolchainChanges();
        return form;
    }

    public bool ShowsFnmDefault => !IsComposition && IsFnm;

    public bool ShowsVersionPicker => ProfileToolchain && ChosenInstall?.Via is "fnm" or "mise";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDefaultHint))]
    private IReadOnlyList<AddItemOption> _defaultOptions = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDefaultHint))]
    private string? _preferredVersion;

    public bool ShowsDefaultHint => DefaultOptions.Count > 2 && SelectedDefault is null;

    private void RefreshDefaultOptions()
    {
        if (!ShowsVersionPicker)
        {
            DefaultOptions = [];
            return;
        }

        var versions = Version.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal);
        DefaultOptions = [Option(null), .. versions.Select(Option)];

        AddItemOption Option(string? version) => new(_ => SelectedDefault == version,
            _ => PreferredVersion = version, version ?? "Not set here", version ?? "");
    }

    // Keep the choice while the user retypes the list or compares installers. Only save a listed version.
    private string? SelectedDefault => ShowsVersionPicker && DefaultOptions.Any(o => (string)o.Value == PreferredVersion)
        ? PreferredVersion : null;

    partial void OnPreferredVersionChanged(string? value)
    {
        foreach (var option in DefaultOptions)
        {
            option.Refresh();
        }

        UpdateToolchainChanges();
    }

    private void MoveDefault(int delta)
    {
        var at = DefaultOptions.ToList().FindIndex(o => o.IsSelected);
        DefaultOptions[Math.Clamp(at + delta, 0, DefaultOptions.Count - 1)].IsSelected = true;
    }

    private bool ToolchainUnchanged => _originalToolchain is { } original && original.Id == (string)Runtime.Value && original.Via == ChosenInstall?.Via
        && original.Versions.SequenceEqual(Version.Split(',', StringSplitOptions.TrimEntries)) && original.Default == SelectedDefault;

    private void UpdateToolchainChanges()
    {
        if (_originalToolchain is { } field)
        {
            EditChanges = ToolchainUnchanged ? "Nothing changed yet."
                : $"↵ saves {field.Key} in {CompositionDestination}."
                    + (field.Default is not null && SelectedDefault is null ? $" Removes the explicit default {field.Default}." : "");
        }
    }

    private async Task<SetupResult?> SaveToolchainDeclarationAsync()
    {
        if (EditBlocked is not null || ChosenInstall is not { } install)
        {
            return null;
        }

        if (ToolchainUnchanged)
        {
            _edited!(new ItemEdited("Nothing changed.", _profileItem!.Id, Wrote: false));
            return null;
        }

        SetupResult result = await _actions.SaveProfileToolchainAsync((string)Runtime.Value, Via(install), Version,
            SelectedDefault, _originalToolchain?.Id);
        if (!result.Ok)
        {
            if (ShowsDefaultHint && result.Problem?.Contains("default", StringComparison.OrdinalIgnoreCase) == true)
            {
                Focus = AddItemField.DefaultVersion;
            }

            return result;
        }

        if (_profileItem is { } item)
        {
            _edited!(new ItemEdited(result.Summary!, item.Id, Wrote: true));
            return null;
        }

        return result;
    }
}
