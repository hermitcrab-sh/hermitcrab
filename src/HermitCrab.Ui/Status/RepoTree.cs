using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Status;

/// <summary>One line of the <c>[2] Repo</c> tree.</summary>
/// <param name="Name">The file or folder, or <c>3 more, in step</c>.</param>
/// <param name="Branch">The tree drawing before it: <c>├─ </c>, <c>│  └─ </c>.</param>
/// <param name="Worst">The state glyph to show beside it, or null for none.</param>
/// <param name="IsHighlighted">The file behind the selected item.</param>
/// <param name="IsMuted">A count of files left out, not a file.</param>
public sealed record RepoEntry(string Name, string Branch, DisplayGroup? Worst, bool IsHighlighted, bool IsMuted);

/// <summary>
/// The spec repo as HermitCrab reads it: its own spec, the package files, the dotfiles that need attention (the
/// rest are counted), and this machine's fleet file. Each file carries the worst state of the items it lists, and
/// the file behind the selected item is highlighted.
/// </summary>
public static class RepoTree
{
    public static IReadOnlyList<RepoEntry> Build(StatusViewModel status)
    {
        var selected = status.SelectedItem;
        var entries = new List<(string Name, IReadOnlyList<ItemViewModel> Items, bool Child)>
        {
            (SpecLoader.FileName, [.. status.Items.Where(i => i.Kind is ItemKind.Setting or ItemKind.Manual or ItemKind.Wish)], false),
        };
        var brew = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Brew).ToList();
        if (brew.Count > 0)
        {
            entries.Add(("Brewfile", brew, false));
        }

        var winget = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Winget).ToList();
        if (winget.Count > 0)
        {
            entries.Add(("configuration.dsc.yaml", winget, false));
        }

        var dotfiles = status.Items.Where(i => i.Kind == ItemKind.Dotfile).ToList();
        var shown = dotfiles.Where(d => d.Group is DisplayGroup.Drifted or DisplayGroup.Missing or DisplayGroup.CantCheck || ReferenceEquals(d, selected)).ToList();
        if (dotfiles.Count > 0)
        {
            entries.Add(("dotfiles/", [.. dotfiles], false));
            entries.AddRange(shown.Select(d => (d.Id, (IReadOnlyList<ItemViewModel>)[d], true)));
            if (dotfiles.Count > shown.Count)
            {
                entries.Add(($"{dotfiles.Count - shown.Count} more, in step", [], true));
            }
        }

        entries.Add(($"fleet/{status.Host}.yaml", [], false));

        var result = new List<RepoEntry>(entries.Count);
        var topLevel = entries.Count(e => !e.Child);
        var dotfilesLast = entries[entries.FindLastIndex(e => !e.Child)].Name == "dotfiles/";
        var seen = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var (name, items, child) = entries[i];
            var lastTop = !child && ++seen == topLevel;
            var lastChild = child && (i + 1 == entries.Count || !entries[i + 1].Child);
            var branch = child
                ? (dotfilesLast ? "   " : "│  ") + (lastChild ? "└─ " : "├─ ")
                : lastTop ? "└─ " : "├─ ";
            var highlight = selected is not null && (child ? items.Contains(selected) : items.Contains(selected) && selected.Kind != ItemKind.Dotfile);
            // The dotfiles folder lists its problem files below it, so it doesn't repeat their glyph.
            var worst = name == "dotfiles/" && shown.Count > 0 ? null : Worst(items);
            result.Add(new RepoEntry(name, branch, worst, highlight, child && items.Count == 0));
        }

        return result;
    }

    /// <summary>The worst problem among <paramref name="items"/>: missing, then drifted, then can't check.</summary>
    private static DisplayGroup? Worst(IReadOnlyList<ItemViewModel> items) =>
        items.Any(i => i.Group == DisplayGroup.Missing) ? DisplayGroup.Missing
        : items.Any(i => i.Group == DisplayGroup.Drifted) ? DisplayGroup.Drifted
        : items.Any(i => i.Group == DisplayGroup.CantCheck) ? DisplayGroup.CantCheck
        : null;
}
