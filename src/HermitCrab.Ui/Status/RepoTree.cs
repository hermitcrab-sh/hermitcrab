using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Status;

/// <summary>One file or folder of the repo tree, with the items it stands for.</summary>
/// <param name="Key">Stays the same while <paramref name="Name"/> changes (<c>3 more, in step</c>).</param>
/// <param name="IsChild">Inside <c>dotfiles/</c>.</param>
public sealed record RepoFile(string Key, string Name, IReadOnlyList<ItemViewModel> Items, bool IsChild, DisplayGroup? Worst,
    bool IsHighlighted, bool IsMuted);

/// <summary>
/// The spec repo as HermitCrab reads it: its own spec, the package files, the dotfiles that need attention (the
/// rest are counted), and this machine's fleet file. Each file carries the worst state of the items it lists, and
/// the file behind the selected item is highlighted.
/// </summary>
public static class RepoTree
{
    /// <summary>The tree's files in order, children right after <c>dotfiles/</c>.</summary>
    public static List<RepoFile> Files(StatusViewModel status)
    {
        var selected = status.SelectedItem;
        var entries = new List<(string Key, string Name, IReadOnlyList<ItemViewModel> Items, bool Child)>
        {
            (SpecLoader.FileName, SpecLoader.FileName, [.. status.Items.Where(i => i.Kind is ItemKind.Setting or ItemKind.Manual or ItemKind.Wish or ItemKind.Toolchain or ItemKind.Folder)], false),
        };
        var brew = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Brew).ToList();
        if (brew.Count > 0)
        {
            entries.Add(("Brewfile", "Brewfile", brew, false));
        }

        var winget = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Winget).ToList();
        if (winget.Count > 0)
        {
            entries.Add(("configuration.dsc.yaml", "configuration.dsc.yaml", winget, false));
        }

        // mise's config is a dotfile too, but its tools are packages: it stands for them, under its home path.
        var mise = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Mise).ToList();
        if (mise.Count > 0)
        {
            entries.Add(("mise", MiseConfigParser.TargetPath, mise, false));
        }

        var dotfiles = status.Items.Where(i => i.Kind == ItemKind.Dotfile).ToList();
        var shown = dotfiles.Where(d => d.Group is DisplayGroup.Drifted or DisplayGroup.Missing or DisplayGroup.CantCheck || ReferenceEquals(d, selected)).ToList();
        if (dotfiles.Count > 0)
        {
            entries.Add(("dotfiles/", "dotfiles/", [.. dotfiles], false));
            entries.AddRange(shown.Select(d => ("dotfiles/" + d.Id, d.Id, (IReadOnlyList<ItemViewModel>)[d], true)));
            if (dotfiles.Count > shown.Count)
            {
                // Keyed with a NUL, which no file name holds, so a dotfile whose id is `…` keeps a node of its own.
                entries.Add(("dotfiles/\0more", $"{dotfiles.Count - shown.Count} more, in step", [], true));
            }
        }

        // Named as the file is written: the host in file-name form, which may differ from the host name in case.
        entries.Add(("fleet", FleetFile.RepoPath(FleetFile.NormalizeHost(status.Host)), [], false));

        return [.. entries.Select(e => new RepoFile(e.Key, e.Name, e.Items, e.Child,
            // The dotfiles folder lists its problem files below it, so it doesn't repeat their glyph.
            e.Name == "dotfiles/" && shown.Count > 0 ? null : Worst(e.Items),
            selected is not null && (e.Child ? e.Items.Contains(selected) : e.Items.Contains(selected) && selected.Kind != ItemKind.Dotfile),
            e.Child && e.Items.Count == 0))];
    }

    /// <summary>The worst problem among <paramref name="items"/>: missing, then drifted, then can't check.</summary>
    private static DisplayGroup? Worst(IReadOnlyList<ItemViewModel> items) =>
        items.Any(i => i.Group == DisplayGroup.Missing) ? DisplayGroup.Missing
        : items.Any(i => i.Group == DisplayGroup.Drifted) ? DisplayGroup.Drifted
        : items.Any(i => i.Group == DisplayGroup.CantCheck) ? DisplayGroup.CantCheck
        : null;
}
