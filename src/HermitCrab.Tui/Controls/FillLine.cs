using Avalonia;
using Avalonia.Controls;

namespace HermitCrab.Tui.Controls;

/// <summary>
/// One row of a glyph repeated across whatever width it's given: the narrow detail split's top rule
/// (<c>────</c>), a card's edges (<c>────</c>, or <c>┄┄┄┄</c> for a can't-check card). A text line rather than a
/// <c>Border</c>, since Consolonia draws only whole borders with square corners (docs/consolonia-findings.md,
/// finding 4). It asks for no width of its own, so it never widens the layout around it.
/// </summary>
public sealed class FillLine : TextBlock
{
    public static readonly StyledProperty<string> GlyphProperty =
        AvaloniaProperty.Register<FillLine, string>(nameof(Glyph), "─");

    static FillLine()
    {
        GlyphProperty.Changed.AddClassHandler<FillLine>((line, _) => line.Fill());
        ClipToBoundsProperty.OverrideDefaultValue<FillLine>(true);
    }

    public FillLine() => SizeChanged += (_, _) => Fill();

    public string Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, base.MeasureOverride(availableSize).Height);

    private void Fill()
    {
        var width = (int)Bounds.Width;
        var text = width > 0 && Glyph.Length > 0 ? string.Concat(Enumerable.Repeat(Glyph, width)) : "";
        if (Text != text)
        {
            Text = text;
        }
    }
}
