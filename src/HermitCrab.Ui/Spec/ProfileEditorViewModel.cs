using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Spec;

/// <summary>The save callback owns both YAML and outputs and must reject a stale plan. Null blocks the write.</summary>
public sealed record ProfileOutputReview(IReadOnlyList<string> Lines, Func<Task>? SaveAsync);

public sealed partial class ProfilePreviewViewModel
{
    private ProfileEditor? _draft;
    private readonly Stack<ProfileEditor> _undo = [];
    private string? _startingProfile;
    private Action<string>? _submit;
    private Action<int>? _choose;
    private Func<Task>? _save;
    private char _saveKey;
    private bool _entries;
    private bool _exceptions;
    private int _index;

    public Func<ITransport, string, string?, string, Task<ProfileOutputReview>>? ReviewOutputs { get; set; }
    public Func<string, Task>? Saved { get; set; }
    public bool Converting { get; private set; }
    public bool Fresh { get; private set; }

    private void StartConversion(string yaml)
    {
        Converting = true;
        Input("New profile name", "personal", profile =>
            Input("Group name (leave empty for profile only)", "", group =>
            {
                var draft = new ProfileEditor(yaml).GroupAs(group.Length == 0 ? null : group, profile);
                _draft = draft;
                ClosePanel();
                LoadDraft(profile);
                _ = RunEditorAsync(() => ReviewAsync(draft, generate: false));
            }));
    }

    public bool Editing => _draft is not null;
    public bool CanOpenPanel => !Converting && !Fresh && !Editing && (View is ShellView.Settings or ShellView.Status ||
        View == ShellView.Spec && Section != SpecSection.Files);
    public bool Busy { get; private set; }
    public bool Typing => _submit is not null;
    public string FormText { get; set; } = "";
    public string? PanelTitle { get; private set; }
    public IReadOnlyList<string> Choices { get; private set; } = [];
    public int ChoiceIndex => _index;
    public IReadOnlyList<PreviewLine>? ReviewLines { get; private set; }

    [ObservableProperty]
    private string _notice = "";

    public string EditorHints => Busy ? "Please wait…"
        : ReviewLines is not null ? _save is null ? "Save blocked · Esc back" :
            PanelTitle == "Review asset" ? "s Save asset · Esc cancel" :
            _saveKey == 's' ? "s Save YAML only · Esc back" : "G Save YAML + generated files · Esc back"
        : Typing ? "Enter accept · Esc cancel field"
        : _toggle is not null ? "Space select · Enter add selected · Esc cancel"
        : _entries ? "a Add · Enter edit · d Delete" + (_exceptions ? " · x Exclude / restore" : "") + " · Esc back"
        : PanelTitle is not null ? "↑↓ choose · Enter accept · Esc back"
        : Converting ? "Esc cancel"
        : Fresh && !Editing ? "b Blank · s Sample · q quit"
        : Section == SpecSection.Files && View == ShellView.Spec ? Editing ? "e edit · i insert · d delete · v review · p profiles" :
            "Read only · E edit line / source · q quit" + (FileOutputs is null ? "" : " · P planned outputs")
        : !Editing ? "e Edit · a Assignment · t Tasks · [ ] tabs · Esc return to shell · q quit"
        : "v Review · Esc cancel · u Undo" + (ReviewOutputs is null ? "" : " · V Review generated files");

    private bool? EditorKey(KeyPress key)
    {
        if (Busy)
        {
            return true;
        }

        if (ReviewLines is not null)
        {
            if (key.Key == KeyName.Escape)
            {
                ClosePanel();
                RefreshEditor();
                return true;
            }

            if (key.Char == _saveKey && _save is { } save)
            {
                _ = RunEditorAsync(save);
                return true;
            }

            return false;
        }

        if (PanelTitle is not null)
        {
            if (key.Key == KeyName.Escape)
            {
                ClosePanel();
                RefreshEditor();
                return true;
            }

            if (_submit is { } submit)
            {
                if (key.Key != KeyName.Enter)
                {
                    return false;
                }

                if (!ToolText.IsPrintable(FormText.Replace('\t', ' ')) || FormText.Contains('\n'))
                {
                    throw new InvalidOperationException("Remove control characters before submitting.");
                }

                submit(_lineInput ? FormText : FormText.Trim());
                return true;
            }

            if (_toggle is not null && key.Char == ' ' && Choices.Count > 0)
            {
                _toggle(_index);
                return true;
            }

            if (_entries && key.Char is 'a' or 'd' or 'x')
            {
                EntryAction(key.Char.Value);
                return true;
            }

            if (key.Key == KeyName.Enter && Choices.Count > 0)
            {
                _choose?.Invoke(_index);
                return true;
            }

            var step = key.Key switch
            {
                KeyName.Up => -1, KeyName.Down => 1, KeyName.PageUp => -8, KeyName.PageDown => 8,
                KeyName.Home => -Choices.Count, KeyName.End => Choices.Count,
                _ => key.Char switch { 'j' => 1, 'k' => -1, _ => 0 },
            };
            _index = Math.Clamp(_index + step, 0, Math.Max(0, Choices.Count - 1));
            RefreshEditor();
            return true;
        }

        if (Section == SpecSection.Files && View == ShellView.Spec && FileKey(key))
        {
            return true;
        }

        if (_draft is not { } draft)
        {
            if (Fresh && key.Char is not ('b' or 's'))
            {
                return true;
            }

            if (!Fresh && (key.Char != 'e' || View != ShellView.Spec || Section == SpecSection.Files))
            {
                return null;
            }

            _startingProfile = Preview.SelectedProfile;
            _draft = new(Fresh && key.Char == 's' ? ProfileEditor.Sample : _yaml);
            Notice = "";
            Open(Fresh ? SpecSection.Profiles : Section);
            LoadDraft(Preview.SelectedProfile);
            return true;
        }

        if (key.Key == KeyName.Escape && Section != SpecSection.Files && !InDetails)
        {
            _draft = null;
            _undo.Clear();
            Open(SpecSection.Profiles);
            LoadDraft(_startingProfile);
            Notice = "Draft discarded";
            return true;
        }

        if (Section == SpecSection.Files)
        {
            return key.Char is '[' or ']' or ',' or 'L' ? true : null;
        }

        var profile = Section == SpecSection.Profiles;
        var name = profile ? Preview.SelectedProfile : Group;
        switch (key)
        {
            case { Char: 'n' } or { Char: 'r' } when name is not null || key.Char == 'n':
                var rename = key.Char == 'r';
                Input($"{(rename ? "Rename" : "New")} {(profile ? "profile" : "group")}", rename ? name! : "", value =>
                {
                    Stage(rename ? draft.Rename(name!, value, profile) : draft.Create(value, profile),
                        profile ? value : Preview.SelectedProfile, profile ? Group : value);
                });
                break;
            case { Char: 'd' } when name is not null:
                Pick($"Remove {name}?", ["Keep", profile ? "Remove profile" : "Remove group and all its includes"], i =>
                {
                    if (i == 1)
                    {
                        Stage(draft.Rename(name, null, profile), profile ? null : Preview.SelectedProfile);
                    }
                    else
                    {
                        ClosePanel();
                        RefreshEditor();
                    }
                });
                break;
            case { Char: ' ' } when Group is not null:
                Stage(draft.Toggle(Preview.SelectedProfile!, Group), Preview.SelectedProfile, Group);
                break;
            case { Char: 'x' }: ShowEntries(true); break;
            case { Char: 'a' } when Group is not null: AddField(false); break;
            case { Key: KeyName.Enter } when Group is not null:
                Open(SpecSection.Groups);
                ShowEntries(false);
                break;
            case { Char: 'u' }:
                if (_undo.TryPop(out var last))
                {
                    _draft = last;
                    LoadDraft(Preview.SelectedProfile);
                }
                break;
            case { Char: 'v' or 'V' }:
                _ = RunEditorAsync(() => ReviewAsync(draft, key.Char == 'V'));
                break;
            case { Char: '[' or ']' or ',' or 'L' }: Notice = "Save or cancel the draft first."; break;
            default: return null;
        }

        return true;
    }

    private void Stage(ProfileEditor draft, string? profile, string? group = null)
    {
        _undo.Push(_draft!);
        _draft = draft;
        ClosePanel();
        LoadDraft(profile);
        if (group is not null)
        {
            GroupIndex = Math.Max(0, Preview.Groups.ToList().IndexOf(group));
        }
    }

    private void LoadDraft(string? profile)
    {
        var yaml = _draft?.Yaml ?? _yaml;
        Spec = new(ToolText.Printable(_source), yaml);
        OnPropertyChanged(nameof(Spec));
        Compose(profile, Os);
        if (Preview.SelectedProfile is null)
        {
            Compose(null, Os);
        }

        GroupIndex = Math.Clamp(GroupIndex, 0, Math.Max(0, Preview.Groups.Count - 1));
        RefreshEditor();
    }

    private void RefreshEditor() => OnPropertyChanged(nameof(PanelTitle));

    private void ClosePanel()
    {
        _entries = false;
        _toggle = null;
        _lineInput = false;
        _choose = null;
        _submit = null;
        PanelTitle = null;
        ReviewLines = null;
        _save = null;
        Choices = [];
        Notice = "";
    }

    private void Input(string title, string text, Action<string> submit)
    {
        if (!ToolText.IsPrintable(text.Replace('\t', ' ')))
        {
            throw new InvalidOperationException("Remove control characters from this value before editing.");
        }

        ClosePanel();
        PanelTitle = title;
        FormText = text;
        _submit = submit;
        OnPropertyChanged(nameof(FormText));
        RefreshEditor();
    }

    private void Pick(string title, IReadOnlyList<string> choices, Action<int> choose, int index = 0)
    {
        ClosePanel();
        PanelTitle = title;
        Choices = choices;
        _choose = choose;
        _index = Math.Clamp(index, 0, Math.Max(0, choices.Count - 1));
        RefreshEditor();
    }

    private async Task RunEditorAsync(Func<Task> action)
    {
        Busy = true;
        Notice = "";
        RefreshEditor();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _save = null;
            Notice = ToolText.Line(ex.Message);
        }
        finally
        {
            Busy = false;
            RefreshEditor();
        }
    }

    private async Task ReviewAsync(ProfileEditor draft, bool generate)
    {
        var original = Fresh ? null : _yaml;
        var review = draft.Review(original);
        var lines = new List<PreviewLine>
        {
            new("Affected profiles · " + (Converting ? Preview.SelectedProfile : review.Affected.Count == 0 ? "none" : string.Join(", ", review.Affected)), true),
            new(generate ? "Review YAML and generated files. No apply." : "YAML only · Generated files may be stale until regenerated. No apply.", true),
            new("Setup, administrator approvals, folder moves and script execution require separate review."),
        };
        lines.AddRange(review.Errors.Select(error => new PreviewLine(error, Diagnostic: true)));
        if (Converting)
        {
            lines.Add(new($"Create profile {Preview.SelectedProfile} · " +
                (Preview.Groups.Count == 0 ? "profile only" : $"group {Preview.Groups[0]}"), true));
            lines.AddRange(Preview.Items.Select(item => new PreviewLine($"{item.Key} · {item.Value}")));
        }
        else
        {
            lines.AddRange(review.Changes.Select(change => new PreviewLine(change)));
        }
        lines.AddRange(SettingReview(draft, Preview));
        Func<Task>? save = null;
        if (review.Errors.Count == 0 && _transport is not null)
        {
            await draft.VerifySourceAsync(_transport, _source, original);
            if (generate)
            {
                if (ReviewOutputs is null)
                {
                    throw new InvalidOperationException("Generation unavailable. Use v for YAML only.");
                }

                var outputs = await ReviewOutputs(_transport, _source, original, draft.Yaml);
                lines.AddRange(outputs.Lines.SelectMany(text => text.Split('\n'))
                    .Select(line => new PreviewLine(line.TrimEnd('\r'), Diagnostic: line.StartsWith('-'))));
                save = outputs.SaveAsync;
            }
            else
            {
                save = () => draft.SaveAsync(_transport, _source, original);
            }
        }

        if (draft.Yaml != original)
        {
            lines.Add(new("Before · hermitcrab.yaml", true));
            lines.AddRange((original ?? "(new file)").Split('\n').Select(line => new PreviewLine("- " + line.TrimEnd('\r'))));
            lines.Add(new("After · hermitcrab.yaml", true));
            lines.AddRange(draft.Yaml.Split('\n').Select(line => new PreviewLine("+ " + line.TrimEnd('\r'))));
        }
        else
        {
            lines.Add(new("No YAML changes."));
        }

        ClosePanel();
        PanelTitle = "Review changes";
        ReviewLines = lines;
        _saveKey = generate ? 'G' : 's';
        if (save is not null)
        {
            _save = async () =>
            {
                if (generate)
                {
                    await draft.VerifySourceAsync(_transport!, _source, original);
                }

                await save();
                if (Saved is { } saved)
                {
                    await saved(generate ? "Saved YAML and generated files · No apply" : "Saved YAML only · No apply");
                    return;
                }
                Fresh = false;
                _yaml = draft.Yaml;
                _draft = null;
                _undo.Clear();
                ClosePanel();
                LoadDraft(Preview.SelectedProfile);
                await RefreshMachineAsync();
                ReportMachineAction($"{(generate ? "Generated" : "Saved YAML")} · {string.Join(", ", Preview.Profiles.Keys)} · No apply");
                Notice = generate ? "Saved YAML and generated files" : "Saved YAML only · No apply";
            };
        }
    }
}
