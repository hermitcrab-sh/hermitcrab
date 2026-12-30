using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.RegularExpressions;
using System.Globalization;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Views.Log;

/// <summary>A log line in the design's colours: diff lines as the diff pane colours them (<see cref="DiffLine"/>),
/// rules dim, errors and warnings in the drifted colour, the rest neutral-300. And the pane's title.</summary>
public sealed partial class LogLines : ObservableCollection<DiffLine>
{
    private int _old;
    private int _new;

    public static OneWayConverter Title { get; } = new CountTitle();

    public void Reset(IEnumerable<string> rows)
    {
        Clear();
        _old = _new = 0;
        foreach (var row in rows)
        {
            Append(row);
        }
    }

    public void OnChanged(object? sender, NotifyCollectionChangedEventArgs change)
    {
        if (change is { Action: NotifyCollectionChangedAction.Add, NewItems: [string added] })
        {
            Append(added);
        }
        else if (change is { Action: NotifyCollectionChangedAction.Remove, OldStartingIndex: 0 })
        {
            RemoveAt(0);
        }
        else if (sender is IEnumerable<string> rows)
        {
            Reset(rows);
        }
    }

    // Rows are virtualized. Parse in append order, counting both sides so ordinary output
    // immediately after a hunk can't inherit its colours.
    [GeneratedRegex(@"^@@ -[0-9]+(?:,([0-9]+))? \+[0-9]+(?:,([0-9]+))? @@")]
    private static partial Regex Hunk();

    private void Append(string line)
    {
        if (Hunk().Match(line) is { Success: true } match)
        {
            _old = CountOf(match.Groups[1]);
            _new = CountOf(match.Groups[2]);
            Add(DiffLine.Parse(line));
            return;
        }

        if (line.StartsWith('-') && _old > 0 || line.StartsWith('+') && _new > 0 ||
            line.StartsWith(' ') && _old > 0 && _new > 0)
        {
            if (line[0] != '+') _old--;
            if (line[0] != '-') _new--;
            Add(DiffLine.Parse(line));
            return;
        }

        if (!line.StartsWith(@"\ No newline", StringComparison.Ordinal))
        {
            _old = _new = 0;
        }
        Add(new DiffLine(line, Theme.Brush(
            line.StartsWith("──", StringComparison.Ordinal) || line.StartsWith("--- ", StringComparison.Ordinal) ||
            line.StartsWith("+++ ", StringComparison.Ordinal) ? Tokens.Neutral600
            : line.StartsWith("error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("warning", StringComparison.OrdinalIgnoreCase) ? Tokens.DriftedFg
            : Tokens.Neutral300), null));

        static int CountOf(Group count) => !count.Success ? 1 : int.TryParse(count.Value, out var n) ? n : 0;
    }

    private sealed class CountTitle : OneWayConverter
    {
        public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is 1 ? "Log · 1 line" : $"Log · {value} lines";
    }
}
