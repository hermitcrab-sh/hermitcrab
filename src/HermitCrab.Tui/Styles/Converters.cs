using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace HermitCrab.Tui.Styles;

/// <summary>
/// A theme token's brush, looked up in the application's resources where <c>Theming.ResourceCascade</c> put the
/// preset. For colours a view can't name in XAML because they depend on data (a state's colour); everything
/// else is a <c>DynamicResource</c>. A token missing from the theme throws rather than drawing a colour nobody chose.
/// </summary>
public static class Theme
{
    public static IBrush Brush(string token) =>
        Application.Current!.Resources.TryGetResource(token, null, out var value) && value is IBrush brush
            ? brush
            : throw new InvalidOperationException($"The theme has no color for token {token}.");

    /// <summary>A state glyph in the form that takes one cell. Consolonia draws ☑ as a two-cell emoji unless it's
    /// asked for the text form (docs/consolonia-findings.md, finding 1).</summary>
    public static string TextPresentation(string text) => text.Contains('☑') ? text.Replace("☑", "☑︎") : text;
}

/// <summary>Base for the one-way converters here: nothing in a view writes back.</summary>
public abstract class OneWayConverter : IValueConverter
{
    public abstract object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Small one-way conversions views share.</summary>
public sealed class ValueConverters : OneWayConverter
{
    /// <summary>The value's text equals the parameter's: <c>Focus</c> is <c>Items</c>, <c>Mode</c> is <c>SSH</c>.</summary>
    public static ValueConverters IsEqual { get; } = new((v, p) => string.Equals(v?.ToString(), p?.ToString(), StringComparison.Ordinal));

    private readonly Func<object?, object?, object?> _convert;

    private ValueConverters(Func<object?, object?, object?> convert) => _convert = convert;

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        _convert(value, parameter);
}
