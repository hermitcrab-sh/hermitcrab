using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Spec;

/// <summary>The Spec view's two panes, numbered as their titles are: <c>[1] Files</c>, <c>[2] Brewfile</c>.</summary>
public enum SpecPane
{
    Files = 1,
    Content = 2,
}

/// <summary>A group of the <c>[1] Files</c> tree (Spec, Packages, mise, chezmoi scripts), or one file in it.</summary>
public sealed partial class SpecNode : ObservableObject
{
    private SpecNode(SpecFileGroup group, SpecFile? file, string label)
    {
        Group = group;
        File = file;
        Label = label;
    }

    public static SpecNode ForGroup(SpecFileGroup group) => new(group, null, GroupLabel(group));

    public static SpecNode ForFile(SpecFile file) => new(file.Group, file, file.Name);

    public SpecFileGroup Group { get; }

    /// <summary>The file; null for a group.</summary>
    public SpecFile? File { get; }

    public bool IsGroup => File is null;

    /// <summary>The file's name (its folders are the group's), or the group's.</summary>
    public string Label { get; }

    public ObservableCollection<SpecNode> Children { get; } = [];

    [ObservableProperty]
    private bool _isExpanded = true;

    /// <summary>Not for this machine's OS or profile: drawn muted.</summary>
    public bool IsMuted => File is { Applies: false };

    /// <summary>The mark at the right: <c>+</c> new and <c>~</c> changed since the last commit, else ✓ for a file that
    /// applies here; nothing for one that doesn't, or for a group.</summary>
    [ObservableProperty]
    private string _mark = "";

    /// <summary>The group's words above the files, or a file's: what it is and who it's for.</summary>
    public static string GroupLabel(SpecFileGroup group) => group switch
    {
        SpecFileGroup.Spec => "Spec",
        SpecFileGroup.Packages => "Packages",
        SpecFileGroup.Mise => "mise",
        _ => "chezmoi scripts",
    };

    public static string GroupAbout(SpecFileGroup group) => group switch
    {
        SpecFileGroup.Spec => "hermitcrab.yaml: every item HermitCrab checks, with its notes, settings, wishes and manual steps.",
        SpecFileGroup.Packages => "What Homebrew and WinGet install: the shared Brewfile and WinGet configuration, and each profile's own.",
        SpecFileGroup.Mise => "mise's tools, as the spec repo has them; chezmoi writes them to ~/.config/mise/config.toml.",
        _ => "The chezmoi scripts HermitCrab wrote: chezmoi runs them on apply, to install packages, mise's tools, toolchains and settings.",
    };
}

/// <summary>One line of the file on show: its number and text, whether it's the Status selection's, and whether it
/// differs from the last commit.</summary>
/// <param name="RemovedBefore">How many lines were taken out just before this one since the last commit.</param>
public sealed record SpecLine(int Number, string Text, bool IsItem, bool IsChanged, int RemovedBefore)
{
    /// <summary>Not a line of the file: where lines were taken out after its last one.</summary>
    public bool IsEnd { get; init; }

    /// <summary>The number column: blank for the end.</summary>
    public string NumberText => IsEnd ? "" : Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The change column: <c>+</c> added or changed, <c>-</c> lines taken out before it, else blank.</summary>
    public string Change => IsChanged ? "+" : RemovedBefore > 0 ? "-" : " ";

    /// <summary>The change column shows lines taken out, not a line added.</summary>
    public bool ShowsRemoval => !IsChanged && RemovedBefore > 0;
}

/// <summary>
/// The Spec view: the spec repo's files as HermitCrab reads them (<see cref="SpecFiles"/>), grouped, each marked for
/// this machine, and the chosen file's lines, numbered, with the Status selection's lines and the changes since the last
/// commit marked. Read-only: <c>e</c> hands the file to the person's editor (<c>ShellViewModel.EditFile</c>).
///
/// <para>Read again each time the view opens, so it shows the repo as it is, and on <c>r</c>. Opening it shows the file
/// that holds the Status selection, at its lines.</para>
/// </summary>
public sealed partial class SpecViewModel(StatusViewModel status) : ObservableObject
{
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, FileChange>? _changes;
    private Task _showing = Task.CompletedTask;
    private int _version;

    /// <summary>The groups, each with its files. One collection for the view's life; a load updates it.</summary>
    public ObservableCollection<SpecNode> Nodes { get; } = [];

    /// <summary>The chosen group or file. A tree binds it both ways; choosing a file shows it.</summary>
    public SpecNode? Selected
    {
        get => _selected;
        set
        {
            if (!ReferenceEquals(_selected, value) && value is not null)
            {
                _selected = value;
                OnPropertyChanged();
                _showing = ShowAsync(value);
            }
        }
    }

    private SpecNode? _selected;

    [ObservableProperty]
    private SpecPane _focus = SpecPane.Files;

    /// <summary>The file's lines; empty for a group, or while there's nothing to show.</summary>
    [ObservableProperty]
    private IReadOnlyList<SpecLine> _lines = [];

    /// <summary>What shows instead of lines: a group's description, or why the file isn't there.</summary>
    [ObservableProperty]
    private string? _about;

    /// <summary>The content pane's title: <c>[2] Brewfile</c>.</summary>
    [ObservableProperty]
    private string _contentTitle = "[2] File";

    /// <summary>The content pane's caption: who the file is for, and whether it's committed.</summary>
    [ObservableProperty]
    private string _caption = "";

    /// <summary>The Status selection's first line in the file on show, to scroll to; null when it has none there.</summary>
    [ObservableProperty]
    private int? _firstItemLine;

    /// <summary>The Status selection's id, when the file on show has its lines.</summary>
    [ObservableProperty]
    private string? _markedItem;

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>The repo-relative path of the file on show; null for a group.</summary>
    public string? SelectedPath => Selected?.File?.Path;

    /// <summary>Where the file on show is on this machine.</summary>
    public string? SelectedFullPath => SelectedPath is { } path ? SpecFiles.FullPath(status.Workspace.Context, path) : null;

    /// <summary>The file a load chooses first (the editor hands back to it); null for the Status selection's.</summary>
    public string? Prefer { get; set; }

    /// <summary>Finishes when the file last chosen is on show.</summary>
    public Task Showing => _showing;

    /// <summary>Read the files again, and show the one holding the Status selection (else the one on show, else
    /// <c>hermitcrab.yaml</c>).</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        try
        {
            var workspace = status.Workspace;
            var files = await SpecFiles.ListAsync(workspace, ct);
            _changes = await SpecFiles.ChangesAsync(workspace.Context, ct);
            _texts.Clear();
            Sync(files);

            var choice = Prefer is { } preferred ? FindFile(preferred) : null;
            Prefer = null;
            choice ??= await HoldingSelectionAsync(ct) ?? (SelectedPath is { } path ? FindFile(path) : null) ?? FirstFile();
            if (choice is null)
            {
                _selected = null;
                OnPropertyChanged(nameof(Selected));
                Lines = [];
                ContentTitle = "[2] File";
                Caption = "";
                About = $"No {SpecLoader.FileName}, Brewfile, WinGet configuration or HermitCrab script in {status.SourceDisplay} yet.";
                return;
            }

            // Shown again even when it's the same node: the file may have changed.
            _selected = choice;
            OnPropertyChanged(nameof(Selected));
            _showing = ShowAsync(choice, ct);
            await _showing;
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Choose <paramref name="node"/> and wait until it's on show.</summary>
    public Task SelectAsync(SpecNode node)
    {
        Selected = node;
        return _showing;
    }

    /// <summary>Move the choice through the tree as shown (folded groups' files skipped), clamped at the ends.</summary>
    public Task MoveAsync(int step)
    {
        var shown = Nodes.SelectMany(g => g.IsExpanded ? [g, .. g.Children] : new[] { g }).ToList();
        if (shown.Count == 0)
        {
            return Task.CompletedTask;
        }

        var at = Selected is { } current ? shown.IndexOf(current) : -1;
        return SelectAsync(shown[Math.Clamp(at + step, 0, shown.Count - 1)]);
    }

    /// <summary>Fold or unfold the chosen group, or the group of the chosen file.</summary>
    public void Fold(bool open)
    {
        var group = Selected is { IsGroup: true } g ? g : Nodes.FirstOrDefault(n => Selected is { } s && n.Children.Contains(s));
        if (group is null)
        {
            return;
        }

        group.IsExpanded = open;
        if (!open && !ReferenceEquals(Selected, group))
        {
            Selected = group;
        }
    }

    // Groups in order, each with its files; nodes kept where the same file is still there, so a tree keeps its rows.
    private void Sync(IReadOnlyList<SpecFile> files)
    {
        var wanted = files.GroupBy(f => f.Group).Select(g => (Group: g.Key, Files: g.ToList())).ToList();
        for (var i = Nodes.Count - 1; i >= 0; i--)
        {
            if (!wanted.Any(w => w.Group == Nodes[i].Group))
            {
                Nodes.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            var (group, groupFiles) = wanted[i];
            var node = Nodes.FirstOrDefault(n => n.Group == group);
            if (node is null)
            {
                node = SpecNode.ForGroup(group);
                Nodes.Insert(i, node);
            }
            else if (Nodes.IndexOf(node) != i)
            {
                Nodes.Move(Nodes.IndexOf(node), i);
            }

            for (var j = node.Children.Count - 1; j >= 0; j--)
            {
                if (!groupFiles.Contains(node.Children[j].File!))
                {
                    node.Children.RemoveAt(j);
                }
            }

            for (var j = 0; j < groupFiles.Count; j++)
            {
                var existing = node.Children.FirstOrDefault(c => c.File == groupFiles[j]);
                if (existing is null)
                {
                    node.Children.Insert(j, existing = SpecNode.ForFile(groupFiles[j]));
                }
                else if (node.Children.IndexOf(existing) != j)
                {
                    node.Children.Move(node.Children.IndexOf(existing), j);
                }

                existing.Mark = Mark(groupFiles[j]);
            }
        }
    }

    private string Mark(SpecFile file) => _changes?.GetValueOrDefault(file.Path) switch
    {
        _ when _changes is null || !_changes.ContainsKey(file.Path) => file.Applies ? "✓" : "",
        FileChange.New => "+",
        _ => "~",
    };

    private SpecNode? FindFile(string path) => Nodes.SelectMany(n => n.Children).FirstOrDefault(n => n.File!.Path == path);

    private SpecNode? FirstFile() => Nodes.SelectMany(n => n.Children).FirstOrDefault();

    // The file with the Status selection's lines: a package's own file, then its entry in hermitcrab.yaml, then a
    // setting's script.
    private async Task<SpecNode?> HoldingSelectionAsync(CancellationToken ct)
    {
        if (status.SelectedItem is not { } item)
        {
            return null;
        }

        foreach (var node in Nodes.OrderBy(n => n.Group switch { SpecFileGroup.Packages => 0, SpecFileGroup.Mise => 1, SpecFileGroup.Spec => 2, _ => 3 })
                     .SelectMany(n => n.Children))
        {
            if (await TextAsync(node.File!, ct) is { } text && SpecFiles.ItemLines(node.File!, text, item.Item).Count > 0)
            {
                return node;
            }
        }

        return null;
    }

    private async Task<string?> TextAsync(SpecFile file, CancellationToken ct)
    {
        if (!_texts.TryGetValue(file.Path, out var text))
        {
            text = await status.Workspace.Context.Transport.ReadFileAsync(SpecFiles.FullPath(status.Workspace.Context, file.Path), ct);
            if (text is null)
            {
                return null;
            }

            _texts[file.Path] = text;
        }

        return text;
    }

    private async Task ShowAsync(SpecNode node, CancellationToken ct = default)
    {
        var version = ++_version;
        if (node.File is not { } file)
        {
            Lines = [];
            ContentTitle = $"[2] {node.Label}";
            Caption = "";
            FirstItemLine = null;
            MarkedItem = null;
            About = SpecNode.GroupAbout(node.Group);
            return;
        }

        var text = await TextAsync(file, ct);
        var change = _changes?.GetValueOrDefault(file.Path) is { } c && _changes.ContainsKey(file.Path) ? c : (FileChange?)null;
        var rows = text is null ? [] : text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        if (rows is [.., ""])
        {
            rows = rows[..^1];   // the newline that ends the last line
        }

        var changed = change is { } how && text is not null
            ? await SpecFiles.ChangedLinesAsync(status.Workspace.Context, file.Path, how, rows.Length, ct)
            : ChangedLines.None;
        if (version != _version)
        {
            return;   // another file was chosen meanwhile
        }

        var item = status.SelectedItem;
        var mine = item is not null && text is not null ? SpecFiles.ItemLines(file, text, item.Item).ToHashSet() : [];
        ContentTitle = $"[2] {file.Path}";
        Caption = $"{(file.Applies ? "applies here" : "not for this machine")} · {file.For}" + change switch
        {
            FileChange.New => " · new, not committed",
            FileChange.Modified => $" · {Count(changed.Changed.Count + changed.RemovedBefore.Values.Sum())} changed, not committed",
            _ => "",
        };
        About = text is null ? $"{file.Path} isn't there any more; r reads the repo again." : rows.Length == 0 ? "This file is empty." : null;
        MarkedItem = mine.Count > 0 ? item!.Id : null;
        FirstItemLine = mine.Count > 0 ? mine.Min() : null;
        var lines = rows.Select((row, i) => new SpecLine(i + 1, row.Replace("\t", "    ", StringComparison.Ordinal), mine.Contains(i + 1),
            changed.Changed.Contains(i + 1), changed.RemovedBefore.GetValueOrDefault(i + 1))).ToList();
        if (changed.RemovedBefore.GetValueOrDefault(rows.Length + 1) is var removedAtEnd and > 0)
        {
            lines.Add(new SpecLine(rows.Length + 1, "", false, false, removedAtEnd) { IsEnd = true });
        }

        Lines = lines;

        static string Count(int n) => n == 1 ? "1 line" : $"{n} lines";
    }
}
