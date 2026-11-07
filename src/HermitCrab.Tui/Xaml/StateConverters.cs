using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Xaml;

/// <summary>
/// SPIKE (HERMITCRAB_TUI=xaml): a group's colour, glyph or label for XAML bindings. The colour is looked up by
/// token, like <see cref="Host.CellSurface"/> does, so no view names a colour value.
/// </summary>
public sealed class GroupConverter : IValueConverter
{
    public static GroupConverter Brush { get; } = new(g => Lookup(Tokens.Fg(g)));
    public static GroupConverter Glyph { get; } = new(g => g?.Glyph() ?? "·");
    public static GroupConverter Label { get; } = new(g => g?.Label() ?? "");

    private readonly Func<DisplayGroup?, object?> _convert;

    private GroupConverter(Func<DisplayGroup?, object?> convert) => _convert = convert;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        _convert(value as DisplayGroup?);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static IBrush Lookup(string token) =>
        Application.Current!.Resources.TryGetResource(token, null, out var value) && value is IBrush brush
            ? brush
            : throw new InvalidOperationException($"The theme has no color for token {token}.");
}

/// <summary>SPIKE: <c>▾</c> for an expanded group, <c>▸</c> for a collapsed one.</summary>
public sealed class ExpanderGlyphConverter : IValueConverter
{
    public static ExpanderGlyphConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? "▾" : "▸";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
