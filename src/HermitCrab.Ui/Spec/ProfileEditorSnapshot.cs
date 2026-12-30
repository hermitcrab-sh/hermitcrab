using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Spec;

/// <summary>The profile Files pane uses the same tree, line numbers and change markers as Status,
/// with snapshots in place of workspace and Git reads.</summary>
public sealed partial class SpecViewModel
{
    private readonly Dictionary<string, string> _originals = new(StringComparer.Ordinal);
    private bool _selecting;

    internal void SetSnapshotFiles(string original, IReadOnlyList<ProfileEditorFile> files)
    {
        _originals[SpecLoader.FileName] = ToolText.Printable(original);
        var entries = new List<SpecFile> { new(SpecFileGroup.Spec, SpecLoader.FileName, true, "configuration") };
        foreach (var file in files)
        {
            _texts[file.Path] = ToolText.Printable(file.Content);
            entries.Add(new(SpecFileGroup.Spec, file.Path, true, file.Generated ? "generated" : "asset"));
        }

        Sync(entries);
        foreach (var node in Nodes[0].Children)
        {
            var file = node.File!;
            node.Tag = file.For;
            node.Mark = _originals.TryGetValue(file.Path, out var before) && before != _texts[file.Path] ? "~" : "";
        }

        SelectSnapshotLine(1);
    }

    internal void SelectSnapshotFile(string path, int line)
    {
        Selected = FindFile(path) ?? FirstFile();
        Focus = SpecPane.Content;
        SelectSnapshotLine(line);
    }

    partial void OnLinesChanged(IReadOnlyList<SpecLine> value)
    {
        if (!_selecting && IsSnapshot && _originals.Count > 0 && value.Count > 0)
        {
            SelectSnapshotLine(1);
        }
    }

    partial void OnCaptionChanged(string value)
    {
        if (IsSnapshot && value == "configuration · read only" && Selected?.File is { } file)
        {
            Caption = file.For + " · read only";
        }
    }

    internal void SelectSnapshotLine(int number)
    {
        if (SelectedPath is not { } path || Lines.Count == 0)
        {
            return;
        }

        var previous = _originals.GetValueOrDefault(path)?.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        FirstItemLine = Math.Clamp(number, 1, Lines.Count);
        _selecting = true;
        try
        {
            Lines = [.. Lines.Select(l => l with
            {
                IsItem = l.Number == FirstItemLine,
                IsChanged = previous is not null && previous.ElementAtOrDefault(l.Number - 1) != l.Text,
            })];
        }
        finally
        {
            _selecting = false;
        }
    }
}
