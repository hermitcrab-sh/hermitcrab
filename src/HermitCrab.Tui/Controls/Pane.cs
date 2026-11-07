using Avalonia;
using Avalonia.Controls;

namespace HermitCrab.Tui.Controls;

/// <summary>
/// A framed pane, as every screen draws them: a one-cell border with the title inset in its top edge and an
/// optional caption at the top edge's right (<c>┌─ [3] Items · 10 ──── list board v ─┐</c>). The active pane (the
/// one with focus) has the accent border and an accent-300 title (design/README.md › Interactions › Focus).
///
/// <para>Its look is the <c>Pane</c> control theme in <c>Styles/HermitCrab.axaml</c>. Corners are square:
/// Consolonia's <c>Border</c> doesn't draw <c>CornerRadius</c> (docs/consolonia-findings.md, finding 4).</para>
/// </summary>
public class Pane : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<Pane, string?>(nameof(Title));

    /// <summary>What sits at the top edge's right: <c>list board v</c>, a filter, a scroll position.</summary>
    public static readonly StyledProperty<object?> CaptionProperty =
        AvaloniaProperty.Register<Pane, object?>(nameof(Caption));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<Pane, bool>(nameof(IsActive));

    static Pane()
    {
        FocusableProperty.OverrideDefaultValue<Pane>(false);
        IsActiveProperty.Changed.AddClassHandler<Pane>((pane, e) => pane.PseudoClasses.Set(":active", e.NewValue is true));
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public object? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    /// <summary>The pane has focus. Bound one way from the view model's <c>Focus</c>; the control never takes
    /// keyboard focus itself.</summary>
    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }
}
