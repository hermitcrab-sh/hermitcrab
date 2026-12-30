using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Spec;

public enum SpecSection { Profiles, Groups, Files }

public sealed record PreviewLine(string Text, bool Heading = false, bool Diagnostic = false);

/// <summary>Browse a snapshot. Editing starts explicitly and changes only a draft until a reviewed save.</summary>
public sealed partial class ProfilePreviewViewModel : ObservableObject, ISpecHost
{
    private string _yaml;
    private readonly string _source;
    private ITransport? _transport;
    private readonly TargetInfo _target;

    internal ProfilePreviewViewModel(string source, string yaml, TargetInfo target)
    {
        _yaml = yaml;
        _source = source;
        _target = target;
        Spec = new SpecViewModel(ToolText.Printable(source), yaml);
        Os = target.Os;
        Preview = ProfileComposer.Preview(yaml, null, Os);
    }

    public static async Task<ProfilePreviewViewModel?> TryOpenAsync(ITransport transport, string source, CancellationToken ct = default)
    {
        var target = await Workspace.DescribeForEditingAsync(transport, ct);
        var (yaml, fresh) = await ProfileEditor.InspectStartupAsync(transport, source, target.Os, openEditor: true, ct);
        if (fresh)
        {
            if (await transport.GetPathKindAsync(source, ct) == PathKind.None)
            {
                return null;
            }
            return new(source, ProfileEditor.Blank, target) { _transport = transport, Fresh = true };
        }

        if (yaml is null || !ProfileComposer.IsComposition(yaml))
        {
            return null;
        }

        var model = new ProfilePreviewViewModel(source, yaml, target) { _transport = transport };
        await model.RefreshMachineAsync(ct);
        return model;
    }

    public static async Task<ProfilePreviewViewModel> OpenForShellAsync(Workspace workspace)
    {
        var context = workspace.Context;
        var yaml = workspace.CompositionYaml!;
        var fresh = workspace.CompositionIsFresh;
        var editor = new ProfilePreviewViewModel(context.SourceDirectory, yaml, context.Target)
        {
            _transport = context.Transport,
            Fresh = fresh,
        };
        if (fresh || ProfileComposer.IsFlat(yaml))
        {
            editor.StartConversion(yaml);
        }
        else
        {
            editor.Compose(workspace.Profile, context.Target.Os);
            await editor.RefreshMachineAsync();
        }
        return editor;
    }

    public SpecViewModel Spec { get; private set; }
    public ProfilePreview Preview { get; private set; }
    public TargetOs Os { get; private set; }
    private AssignedProfile? _assigned;
    private IReadOnlyList<string> _checks = [];
    public LogViewModel History { get; } = new();
    public string? ActiveProfile => _assigned?.Profile;
    public string Machine => ToolText.Printable($"{_target.Hostname} · {_target.Os} · {ActiveProfile ?? "unassigned"}");

    public async Task RefreshMachineAsync(CancellationToken ct = default)
    {
        _checks = [];
        _assigned = _transport is null ? null : await MachineAssignment.ReadSnapshotAsync(_transport, _source, _yaml, ct);
        OnPropertyChanged(nameof(Machine));
    }

    public void ReportMachineAction(string message, IReadOnlyList<string>? results = null)
    {
        _checks = results ?? [];
        History.Append(message);
        OnPropertyChanged(nameof(History));
    }
    public Overlay Overlay => Overlay.None;

    [ObservableProperty]
    private ShellView _view = ShellView.Spec;

    [ObservableProperty]
    private SpecSection _section;

    [ObservableProperty]
    private bool _inDetails;

    [ObservableProperty]
    private int _groupIndex;

    [ObservableProperty]
    private int _columns;

    [ObservableProperty]
    private int _rows;

    public LayoutMode Layout => Columns >= ShellViewModel.WideColumns ? LayoutMode.Wide
        : Columns >= ShellViewModel.NarrowColumns ? LayoutMode.Narrow : LayoutMode.Compact;

    public void Resize(int columns, int rows)
    {
        Columns = columns;
        Rows = rows;
    }

    public string? Group => Preview.Groups.ElementAtOrDefault(GroupIndex);

    public bool Includes(string profile, string group) =>
        Preview.Profiles.TryGetValue(profile, out var groups) && groups.Contains(group, StringComparer.Ordinal);

    public IReadOnlyList<ProfileEntry> Entries => Section == SpecSection.Profiles ? Preview.Items
        : Group is { } group && Preview.GroupItems.TryGetValue(group, out var items) ? items : [];

    public IEnumerable<PreviewLine> Details()
    {
        if (Fresh && !Editing)
        {
            yield return new("Create a profile", Heading: true);
            yield return new(Spec.SourceDisplay);
            yield return new("b Blank profile · s Sample groups");
            yield return new("Review before saving. Nothing has been written.");
            yield break;
        }

        if (View == ShellView.Status)
        {
            yield return new($"Active machine · {Machine}", Heading: true);
            yield return new($"Active profile unchanged · {ActiveProfile ?? "unassigned"}");
            if (_assigned?.Problem is { } problem)
            {
                yield return new(problem, Diagnostic: true);
            }
            yield return new(_checks.Count == 0 ? "No machine checks run in preview." : "Last explicit check", Heading: true);
            foreach (var result in _checks)
            {
                yield return new(result);
            }
            yield return new($"Preview · {Preview.SelectedProfile ?? "none"} · {Os} · {Preview.Items.Count} effective items");
            yield return new("p Profiles · g Groups · t Tasks · a Assign or check");
            foreach (var item in _assigned?.Preview?.Items ?? [])
            {
                yield return new($"{item.Key} · {item.Value} · {string.Join(", ", item.Groups)} {item.Override}");
            }
            yield break;
        }

        if (View == ShellView.Settings)
        {
            yield return new($"Active · {ActiveProfile ?? "unassigned"}", Heading: true);
            if (_assigned is { Profile: not null } active)
            {
                yield return new($"Local exclusions · {string.Join(", ", active.Excludes)}");
                yield return new($"Local overrides · {active.Overrides}");
            }
            yield return new(Spec.SourceDisplay);
            yield return new("p Profiles · g Groups · a Assign or set up");
            yield break;
        }

        if (View == ShellView.Log || Section == SpecSection.Profiles)
        {
            foreach (var diagnostic in Preview.Diagnostics)
            {
                yield return new(diagnostic.ToString(), Diagnostic: true);
            }

            if (View == ShellView.Log)
            {
                foreach (var line in History.Lines.Reverse())
                {
                    yield return new(line);
                }
                if (Preview.Diagnostics.Count == 0 && History.Lines.Count == 0)
                {
                    yield return new("No preview diagnostics.");
                }

                yield break;
            }
        }

        if (Section == SpecSection.Groups && Group is { } group)
        {
            var users = Preview.Profiles.Keys.Where(p => Includes(p, group)).ToArray();
            yield return new(users.Length == 0 ? "No profiles include this group." : $"Used by {string.Join(", ", users)}", Heading: true);
        }

        if (Entries.Count == 0)
        {
            yield return new(Section == SpecSection.Groups ? "No entries in this group." : "No effective items.");
        }

        foreach (var entry in Entries)
        {
            var category = entry.Kind switch
            {
                ItemKind.Manual => "Tasks · Manual",
                ItemKind.Wish => "Tasks · Wish",
                ItemKind.Setting => "Settings",
                _ => entry.Kind.ToString(),
            };
            yield return new($"{category} · {entry.Key}", Heading: true);
            yield return new(entry.Value);
            if (Section == SpecSection.Groups)
            {
                yield return new($"{SpecLoader.FileName}:{entry.Locations[0]}");
                continue;
            }

            foreach (var (name, at) in entry.Groups.Zip(entry.Locations))
            {
                yield return new($"From {name} · {SpecLoader.FileName}:{at}");
            }

            if (entry.Override is { } explanation)
            {
                var origin = entry.IsDirect ? "Profile" : "Override";
                yield return new($"{origin} · {Preview.SelectedProfile} · {SpecLoader.FileName}:{entry.Locations[^1]}");
                yield return new(explanation);
            }
        }
    }

    /// <summary>False hands navigation or text entry to the focused control.</summary>
    public bool HandleKey(KeyPress key)
    {
        if (key.Ctrl)
        {
            return false;
        }

        try
        {
            if (EditorKey(key) is { } handled)
            {
                return handled;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            Notice = ex.Message;
            return true;
        }

        switch (key.Char)
        {
            case '[': View = (ShellView)(((int)View + 3) % 4); return true;
            case ']': View = (ShellView)(((int)View + 1) % 4); return true;
            case 'L': View = ShellView.Log; return true;
            case ',': View = ShellView.Settings; return true;
            case 'p': Open(SpecSection.Profiles); return true;
            case 'g': Open(SpecSection.Groups); return true;
            case 'f': Open(SpecSection.Files); return true;
        }

        if (View != ShellView.Spec)
        {
            if (key.Key == KeyName.Escape)
            {
                View = ShellView.Spec;
                return true;
            }

            return false;
        }

        if (Section == SpecSection.Files)
        {
            switch (key)
            {
                case { Key: KeyName.Enter } when Spec.Selected is { IsGroup: true } group:
                    group.IsExpanded = !group.IsExpanded;
                    break;
                case { Key: KeyName.Tab }:
                    Spec.Focus = Spec.Focus == SpecPane.Files ? SpecPane.Content : SpecPane.Files;
                    break;
                case { Key: KeyName.Enter } or { Char: '2' }: Spec.Focus = SpecPane.Content; break;
                case { Key: KeyName.Escape } when Spec.Focus == SpecPane.Files: Open(SpecSection.Profiles); break;
                case { Key: KeyName.Escape } or { Char: '1' }: Spec.Focus = SpecPane.Files; break;
                default: return false;
            }

            return true;
        }

        switch (key)
        {
            case { Char: 'o' }:
                Compose(Preview.SelectedProfile, Os switch
                {
                    TargetOs.MacOS => TargetOs.Windows,
                    TargetOs.Windows => TargetOs.Linux,
                    _ => TargetOs.MacOS,
                });
                break;
            case { Key: KeyName.Left or KeyName.Right } or { Char: 'h' or 'l' }:
                var profiles = Preview.Profiles.Keys.ToList();
                if (profiles.Count > 0)
                {
                    var at = profiles.IndexOf(Preview.SelectedProfile ?? "");
                    var delta = key.Key == KeyName.Left || key.Char == 'h' ? -1 : 1;
                    Compose(profiles[(at + delta + profiles.Count) % profiles.Count], Os);
                }
                break;
            case { Key: KeyName.Tab }: InDetails = !InDetails; break;
            case { Key: KeyName.Enter } when Section == SpecSection.Profiles && !InDetails:
                Open(SpecSection.Groups);
                InDetails = true;
                break;
            case { Key: KeyName.Enter } or { Char: '2' }: InDetails = true; break;
            case { Key: KeyName.Escape } when !InDetails: Open(SpecSection.Profiles); break;
            case { Key: KeyName.Escape } or { Char: '1' }: InDetails = false; break;
            default:
                if (InDetails || Preview.Groups.Count == 0)
                {
                    return false;
                }

                var step = key.Key switch
                {
                    KeyName.Up => -1, KeyName.Down => 1, KeyName.PageUp => -8, KeyName.PageDown => 8,
                    KeyName.Home => -GroupIndex, KeyName.End => Preview.Groups.Count,
                    _ => key.Char switch { 'j' => 1, 'k' => -1, _ => 0 },
                };
                GroupIndex = Math.Clamp(GroupIndex + step, 0, Math.Max(0, Preview.Groups.Count - 1));
                break;
        }

        return true;
    }

    private void Open(SpecSection section)
    {
        View = ShellView.Spec;
        Section = section;
        InDetails = false;
    }

    private void Compose(string? name, TargetOs os)
    {
        Os = os;
        Preview = ProfileComposer.Preview(_draft?.Yaml ?? _yaml, name, os);
        OnPropertyChanged(nameof(Preview));
    }
}
