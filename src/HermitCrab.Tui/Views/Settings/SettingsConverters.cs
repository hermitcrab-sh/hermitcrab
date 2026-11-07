using System.Globalization;
using HermitCrab.Engine.Backends;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Views.Settings;

/// <summary>A backend's mark and colours in the Settings table: found ✓ (ok), not found ✗ (missing), not used
/// on this OS – (dim), its path dim when it isn't used.</summary>
public sealed class BackendConverter(Func<BackendStatus?, object?> convert) : OneWayConverter
{
    public static BackendConverter Mark { get; } = new(b => b switch
    {
        null => "",
        { Applies: false } => "–",
        { Found: true } => "✓",
        _ => "✗",
    });

    public static BackendConverter MarkBrush { get; } = new(b => Theme.Brush(b switch
    {
        null or { Applies: false } => Tokens.Neutral600,
        { Found: true } => Tokens.OkFg,
        _ => Tokens.MissingFg,
    }));

    public static BackendConverter PathBrush { get; } = new(b => Theme.Brush(b is { Applies: true } ? Tokens.Neutral400 : Tokens.Neutral600));

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        convert(value as BackendStatus);
}

/// <summary>The text field's frame: the row's width less its padding, 70 columns at most (the renderer's rule).
/// A star column's <c>MaxWidth</c> came out a column wider, so the width is set outright.</summary>
public sealed class FieldWidth : OneWayConverter
{
    public static FieldWidth Instance { get; } = new();

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double row && row > 2 ? Math.Min(row - 2, 70) : double.NaN;
}
