using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Spec;

public enum SpecSection { Profiles, Groups, Files }

public sealed record PreviewLine(string Text, bool Heading = false, bool Diagnostic = false);

/// <summary>A read-only session. Only the initial read needs a transport. All navigation uses that snapshot.</summary>
public sealed partial class ProfilePreviewViewModel : ObservableObject, ISpecHost
{
    private readonly string _yaml;
    private readonly TargetInfo _target;

    internal ProfilePreviewViewModel(string source, string yaml, TargetInfo target)
    {
        _yaml = yaml;
        _target = target;
        Spec = new SpecViewModel(ToolText.Printable(source), yaml);
        Os = target.Os;
        Preview = ProfileComposer.Preview(yaml, null, Os);
    }

    public static async Task<ProfilePreviewViewModel?> TryOpenAsync(ITransport transport, string source, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct);
        var separator = target.Os == TargetOs.Windows ? '\\' : '/';
        var path = $"{source.TrimEnd('/', '\\')}{separator}{SpecLoader.FileName}";
        var yaml = await transport.ReadFileAsync(path, ct);
        return yaml is not null && ProfileComposer.IsComposition(yaml) ? new(source, yaml, target) : null;
    }

    public SpecViewModel Spec { get; }
    public ProfilePreview Preview { get; private set; }
    public TargetOs Os { get; private set; }
    public string Machine => ToolText.Printable($"{_target.Hostname} · {_target.Os}");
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
        if (View == ShellView.Status)
        {
            yield return new($"Active machine · {Machine}", Heading: true);
            yield return new("Active profile unchanged. No machine checks run in preview.");
            yield return new($"Preview · {Preview.SelectedProfile ?? "none"} · {Os} · {Preview.Items.Count} effective items");
            yield break;
        }

        if (View == ShellView.Settings)
        {
            yield return new("Read-only configuration", Heading: true);
            yield return new(Spec.SourceDisplay);
            yield return new("Machine preferences and profile assignment are unavailable during preview.");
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
                if (Preview.Diagnostics.Count == 0)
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
                yield return new($"Override · {Preview.SelectedProfile} · {SpecLoader.FileName}:{entry.Locations[^1]}");
                yield return new(explanation);
            }
        }
    }

    /// <summary>False hands navigation to the focused scroller or file tree. There are no write commands.</summary>
    public bool HandleKey(KeyPress key)
    {
        if (key.Ctrl)
        {
            return false;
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
        Preview = ProfileComposer.Preview(_yaml, name, os);
        OnPropertyChanged(nameof(Preview));
    }
}
