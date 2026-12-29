using System.Globalization;
using Avalonia.Media;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Views.Log;

/// <summary>A log line in the design's colours: diff lines as the diff pane draws them (<see cref="DiffLine"/>),
/// rules dim, errors and warnings in the drifted colour, the rest neutral-300. Diff lines keep to one row, as the
/// diff pane draws them; every other line wraps to the pane's width, so a long warning can be read to its end.
/// And the pane's title.</summary>
public sealed class LogLines(Func<string, DiffLine, object?> convert) : OneWayConverter
{
    public static LogLines Text { get; } = new((_, l) => l.Text);

    public static LogLines Foreground { get; } = new((_, l) => l.Foreground);

    public static LogLines Background { get; } = new((_, l) => l.Background);

    public static LogLines Trimming { get; } = new((_, l) => l.Trimming);

    public static LogLines Wrapping { get; } = new((line, _) => IsDiff(line) ? TextWrapping.NoWrap : TextWrapping.Wrap);

    /// <summary><c>Log · 1 line</c>, <c>Log · 80 lines</c>.</summary>
    public static OneWayConverter Title { get; } = new CountTitle();

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string line ? convert(line, Line(line)) : null;

    private static bool IsDiff(string line) =>
        line.StartsWith('+') || line.StartsWith('-') || line.StartsWith("@@", StringComparison.Ordinal);

    private static DiffLine Line(string line) =>
        IsDiff(line)
            ? DiffLine.Parse(line)
            : new DiffLine(line, Theme.Brush(
                line.StartsWith("──", StringComparison.Ordinal) ? Tokens.Neutral600
                : line.StartsWith("error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("warning", StringComparison.OrdinalIgnoreCase) ? Tokens.DriftedFg
                : Tokens.Neutral300), null);

    private sealed class CountTitle : OneWayConverter
    {
        public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is 1 ? "Log · 1 line" : $"Log · {value} lines";
    }
}
