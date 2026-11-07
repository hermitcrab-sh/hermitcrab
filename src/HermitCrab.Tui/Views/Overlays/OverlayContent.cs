using System.Windows.Input;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>Where an overlay sits on the screen, in cells.</summary>
public readonly record struct Cells(int X, int Y, int Width, int Height);

/// <summary>The fix confirmation: the plan, what's left alone, the dry run, and the yes and no the buttons run
/// (<see cref="ShellViewModel"/>'s, the same as y and n).</summary>
public sealed record ConfirmContent(
    string Title, IReadOnlyList<string> Actions, IReadOnlyList<string> LeftAlone, IReadOnlyList<DiffLine> DryRun,
    ICommand Apply, ICommand Cancel)
{
    public string LeftAloneTitle => $"Left alone ({LeftAlone.Count}):";
}

/// <summary>The <c>?</c> help's lines.</summary>
public sealed record HelpContent(IReadOnlyList<HelpRow> Rows);

/// <summary>One line of the <c>?</c> help.</summary>
public sealed record HelpRow(string Key, string Label);

/// <summary>
/// Where each overlay sits and how big it is, from the shell's state and the screen's size: the design's
/// geometry (design/README.md, screens 2a and 3). The controls inside lay out, cut, wrap and scroll the content.
/// </summary>
public static class OverlayContentBuilder
{
    public const int CompletionRows = 8;

    /// <summary>The <c>^p</c> palette (design 1a): about 66 wide, centred, two rows below the tab bar; the list as
    /// tall as its results, up to what fits.</summary>
    public static Cells? Palette(ShellViewModel shell, int width, int height)
    {
        if (shell.Palette is not { } palette)
        {
            return null;
        }

        var w = Math.Min(66, width - 4);
        var rows = Math.Clamp(palette.Results.Count, 1, Math.Max(1, height - 12));
        return new Cells((width - w) / 2, 2, w, rows + 5);
    }

    /// <summary>The <c>:</c> completions (design 2a): about 60 wide, above the command line. X is the cell, from
    /// the command line's text box, where the box's border goes so a candidate lines up with the word being
    /// typed.</summary>
    public static Cells? Completions(ShellViewModel shell, int width)
    {
        var line = shell.CommandLine;
        if (line.Completions.Count == 0)
        {
            return null;
        }

        var w = Math.Min(60, width - 2);
        return new Cells(Words.Width(line.Text[..(line.Text.Length - line.CurrentWord.Length)]) - 2, 0, w, Math.Min(CompletionRows, line.Completions.Count) + 3);
    }

    /// <summary>The fix confirmation, centred: up to 90 wide, as tall as what it says (the plan wrapped, the dry
    /// run a line each) up to what fits; its scroll viewer shows the rest.</summary>
    public static (Cells At, ConfirmContent Content)? Confirm(ShellViewModel shell, int width, int height)
    {
        if (shell.Status.PendingFix is not { } pending)
        {
            return null;
        }

        var w = Math.Min(90, width - 4);
        var inner = w - 4;
        var actions = pending.Plan.Actions.Select(a => a.Description).ToList();
        var leftAlone = pending.Plan.Refused.Select(r => $"{r.Id}: {r.Summary}").ToList();
        var dryRun = pending.Preview.Trim() is { Length: > 0 } preview ? preview.Split('\n').Select(DiffLine.Parse).ToList() : [];

        var lines = 1 + actions.Sum(a => Words.Wrap(a, inner - 2).Count)
            + (leftAlone.Count > 0 ? leftAlone.Count + 2 : 0)
            + (dryRun.Count > 0 ? dryRun.Count + 1 : 0);
        var h = Math.Min(lines + 3, height - 4);   // the frame, and the buttons' row
        var items = pending.Items.Count == 1 ? "1 item" : $"{pending.Items.Count} items";
        return (new Cells((width - w) / 2, Math.Max(1, (height - h) / 2), w, h),
            new ConfirmContent($"{pending.Title} · {items}", actions, leftAlone, dryRun, shell.ConfirmFixCommand, shell.CancelFixCommand));
    }

    /// <summary>The <c>?</c> help, centred: the navigation keys, a blank row, then every command with a key.</summary>
    public static (Cells At, HelpContent Content) Help(ShellViewModel shell, int width, int height)
    {
        var commands = shell.Commands.Where(c => c.Key.Length > 0).ToList();
        var rows = HelpTable.Navigation.Concat([("", "")])
            .Concat(commands.Select(c => (c.Key, Label: HelpTable.Label(c))))
            .Select(r => new HelpRow(r.Item1, r.Item2))
            .ToList();
        var w = Math.Min(70, width - 4);
        var h = Math.Min(rows.Count + 2, height - 2);
        return (new Cells((width - w) / 2, Math.Max(1, (height - h) / 2), w, h), new HelpContent(rows));
    }
}

/// <summary>What the <c>?</c> help says: the navigation keys, then a line for each command with a key.</summary>
public static class HelpTable
{
    public static readonly (string Key, string Label)[] Navigation =
    [
        ("j k ↑↓", "move the selection (in the detail panes: scroll)"),
        ("h l ←→", "close or open a group"),
        ("↵", "open a group, or go to the item's detail"),
        ("⇥ ⇧⇥", "next or previous pane"),
        ("1–5", "go to a pane by its number"),
        ("esc", "back to the list"),
    ];

    /// <summary>The palette labels name the selected item ("Fix selected · .zshrc"); the help describes the key in
    /// general.</summary>
    public static string Label(ShellCommand command) => command.Id switch
    {
        "fix.selected" => "fix the selected item (chezmoi apply)",
        "fix.group" => "fix the selected group; asks first if it would overwrite edits",
        "fix.all" => "fix everything that can be fixed, after a confirm",
        "fix.dry-run" => "dry run: what a fix would do, into the Log",
        "tick" => "tick or untick a manual step on this machine",
        "check.selected" => "check the selected item again",
        "check.all" => "check everything again",
        "view.log" => "show the Log, or go back",
        "filter" => "filter the list: text, state:, kind:, backend:, -word",
        "view.settings" => "settings",
        "view.board" => "board view, or back to the list",
        _ => command.Label().ToLowerInvariant(),
    };
}
