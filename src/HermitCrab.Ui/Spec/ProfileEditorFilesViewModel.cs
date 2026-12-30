using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Spec;

public sealed record ProfileFileOutput(string Path, string Content);

public sealed partial class ProfilePreviewViewModel
{
    private IReadOnlyList<ProfileEditorFile> _files = [];
    public Func<string, string, string, TargetOs, IReadOnlyList<ProfileFileOutput>>? FileOutputs { get; set; }

    partial void OnSectionChanged(SpecSection value)
    {
        if (value == SpecSection.Files)
        {
            _ = RunEditorAsync(() => LoadFilesAsync());
        }
    }

    private async Task LoadFilesAsync(string? path = null, int line = 1, bool plan = false)
    {
        var yaml = _draft?.Yaml ?? _yaml;
        var snapshot = new SpecViewModel(ToolText.Printable(_source), yaml);
        var files = new List<ProfileEditorFile>();
        if (!Fresh && _transport is not null && Preview.SelectedProfile is { } profile)
        {
            var source = new ProfileEditor(_yaml);
            files.AddRange(await source.ReadFilesAsync(_transport, _source, profile, Os));
            if (plan && FileOutputs is not null)
            {
                await source.VerifySourceAsync(_transport, _source, _yaml);
                foreach (var output in FileOutputs(_source, yaml, profile, Os))
                {
                    if (!ToolText.IsPrintable(output.Path) || output.Path.Contains('\n') ||
                        output.Path is "" or SpecLoader.FileName || output.Path.Split('/', '\\').Any(p => p is "" or "." or ".."))
                    {
                        throw new InvalidOperationException("Invalid generated file path.");
                    }

                    if (files.Any(f => !f.Generated && f.Path == output.Path))
                    {
                        throw new InvalidOperationException($"Generated file conflicts with asset {output.Path}.");
                    }

                    files.RemoveAll(f => f.Path == output.Path);
                    files.Add(new(output.Path, output.Content, true));
                }
            }
        }

        _files = files;
        snapshot.SetSnapshotFiles(_yaml, files);
        if (path is not null)
        {
            snapshot.SelectSnapshotFile(path, line);
        }

        Spec = snapshot;
        OnPropertyChanged(nameof(Spec));
    }

    private bool FileKey(KeyPress key)
    {
        if (key.Char == 'P' && FileOutputs is not null)
        {
            _ = RunEditorAsync(() => LoadFilesAsync(plan: true));
            return true;
        }

        if (key.Char is 'v' or 'V' && _draft is { } draft)
        {
            _ = RunEditorAsync(() => ReviewAsync(draft, key.Char == 'V'));
            return true;
        }

        if (Spec.Focus != SpecPane.Content || Spec.SelectedPath is not { } path)
        {
            return false;
        }

        var step = key.Key switch
        {
            KeyName.Down => 1, KeyName.Up => -1, KeyName.PageDown => 8, KeyName.PageUp => -8,
            KeyName.Home => -Spec.Lines.Count, KeyName.End => Spec.Lines.Count,
            _ => key.Char switch { 'j' => 1, 'k' => -1, _ => 0 },
        };
        var number = Spec.FirstItemLine ?? 1;
        if (step != 0)
        {
            Spec.SelectSnapshotLine(number + step);
            return true;
        }

        var file = _files.FirstOrDefault(f => f.Path == path);
        if (key.Char is not ('e' or 'E' or 'i' or 'd'))
        {
            return false;
        }

        if (file?.Generated == true)
        {
            SourceChoice(path, Spec.Lines.ElementAtOrDefault(number - 1)?.Text ?? "");
            return true;
        }

        if (file is null && path != SpecLoader.FileName)
        {
            return true;
        }

        if (!Editing && key.Char != 'E')
        {
            Notice = "Read only · E edits the selected line";
            return true;
        }

        if (file is not null && _draft is { } changed && changed.Yaml != _yaml)
        {
            Notice = "Save or discard YAML changes before editing an asset.";
            return true;
        }

        var content = file?.Content ?? _draft?.Yaml ?? _yaml;
        var rows = content.Split('\n').ToList();
        var index = number - 1;
        var current = rows[index].TrimEnd('\r');
        var insert = key.Char == 'i';
        var delete = key.Char == 'd';
        void Accept(string value)
        {
            var next = rows.ToList();
            if (delete)
            {
                next.RemoveAt(index);
            }
            else if (insert)
            {
                next.Insert(index, value + (content.Contains("\r\n", StringComparison.Ordinal) ? "\r" : ""));
            }
            else
            {
                next[index] = value + (rows[index].EndsWith('\r') ? "\r" : "");
            }

            var text = string.Join('\n', next);
            if (file is null)
            {
                var updated = new ProfileEditor(text);
                if (_draft is null)
                {
                    _startingProfile = Preview.SelectedProfile;
                    _draft = new(_yaml);
                }

                Stage(updated, Preview.SelectedProfile, Group);
                Spec.SetSnapshotFiles(_yaml, _files);
                Spec.SelectSnapshotFile(path, number);
                return;
            }

            ReviewAsset(file, number, text, insert ? null : current, delete ? null : value);
        }

        if (delete)
        {
            Accept("");
        }
        else
        {
            Input($"{(insert ? "Insert before" : "Edit")} {path}:{number}", insert ? "" : current, Accept);
            _lineInput = true;
        }

        return true;
    }

    private bool _lineInput;

    private void ReviewAsset(ProfileEditorFile file, int line, string text, string? before, string? after)
    {
        ClosePanel();
        var lines = new List<PreviewLine>
        {
            new($"Asset · {file.Path}:{line}", true),
            new("Only this file will be saved. Review scripts before generation. No apply."),
        };
        if (before is not null)
        {
            lines.Add(new("- " + before, Diagnostic: true));
        }

        if (after is not null)
        {
            lines.Add(new("+ " + after));
        }

        ReviewLines = lines;
        PanelTitle = "Review asset";
        _saveKey = 's';
        _save = async () =>
        {
            await new ProfileEditor(_yaml).SaveAssetAsync(_transport!, _source, file, text);
            if (Saved is { } saved)
            {
                await saved($"Saved {file.Path} · No apply");
                return;
            }
            ClosePanel();
            await LoadFilesAsync(file.Path, line);
            await RefreshMachineAsync();
            Notice = $"Saved {file.Path} · No apply";
        };
        RefreshEditor();
    }

    private void SourceChoice(string path, string line)
    {
        var candidates = Preview.Items.Where(item => item.Key.Split('.', 2) is [_, var id] &&
            (line.Contains(id, StringComparison.OrdinalIgnoreCase) || path.Contains(id, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (candidates.Count == 0)
        {
            candidates = [.. Preview.Items];
        }

        var choices = candidates.SelectMany(item => item.Override is not null || item.Groups.Count == 0
            ? new[] { (Key: item.Key, Group: (string?)null) }
            : item.Groups.Select(group => (Key: item.Key, Group: (string?)group))).ToList();
        if (choices.Count == 0)
        {
            Open(SpecSection.Profiles);
            return;
        }

        void Navigate(int index)
        {
            ClosePanel();
            var (key, group) = choices[index];
            var profile = group is null;
            Open(profile ? SpecSection.Profiles : SpecSection.Groups);
            if (group is not null)
            {
                GroupIndex = Preview.Groups.ToList().IndexOf(group);
            }

            if (_draft is not null)
            {
                ShowEntries(profile);
                _index = Math.Max(0, _entryRows.FindIndex(r => r.Key == key));
            }
            else
            {
                InDetails = true;
                Notice = $"Source · {key} · e Edit";
            }

            RefreshEditor();
        }

        if (choices.Count == 1)
        {
            Navigate(0);
        }
        else
        {
            Pick("Generated · choose the source declaration", [.. choices.Select(c => $"{c.Group ?? Preview.SelectedProfile} · {c.Key}")], Navigate);
        }
    }
}
