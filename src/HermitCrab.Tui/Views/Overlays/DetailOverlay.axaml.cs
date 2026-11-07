using System.Globalization;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class DetailOverlay : UserControl
{
    private readonly PaneScroll _scroll;
    private ShellViewModel? _shell;

    public DetailOverlay()
    {
        AvaloniaXamlLoader.Load(this);
        _scroll = new PaneScroll(this.FindControl<Controls.Pane>("Frame")!, this.FindControl<ScrollViewer>("Scroller")!,
            nameof(ShellViewModel.DetailScroll), () => _shell?.DetailScroll ?? 0, v => _shell!.DetailScroll = v);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _shell = DataContext as ShellViewModel;
        _scroll.Follow(_shell);
    }
}

/// <summary>The full-screen detail's text that isn't a binding's plain value.</summary>
public sealed class DetailConverters : OneWayConverter
{
    /// <summary><c>  package · brew</c>: the kind, and the backend when there is one.</summary>
    public static DetailConverters KindAndBackend { get; } = new(v => v is ItemViewModel item
        ? $"  {item.KindLabel}{(item.BackendLabel.Length > 0 ? " · " + item.BackendLabel : "")}"
        : null);

    /// <summary>The <c>last local result</c> fact an SSH session carries over, or null.</summary>
    public static DetailConverters LastLocalResult { get; } = new(v => LastLocal(v));

    public static DetailConverters HasLastLocalResult { get; } = new(v => LastLocal(v) is not null);

    /// <summary>The diff's lines in the design's colours, without git's <c>diff</c> and <c>index</c> headers.</summary>
    public static DetailConverters DiffLines { get; } = new(v => v is string { Length: > 0 } diff
        ? diff.TrimEnd('\n').Split('\n')
            .Where(l => !l.StartsWith("diff ", StringComparison.Ordinal) && !l.StartsWith("index ", StringComparison.Ordinal))
            .Select(DiffLine.Parse).ToList()
        : null);

    /// <summary>(check output, summary) → what the check said: a setting's output, else the result's summary.</summary>
    public static SaidConverter Said { get; } = new();

    private readonly Func<object?, object?> _convert;

    private DetailConverters(Func<object?, object?> convert) => _convert = convert;

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => _convert(value);

    private static string? LastLocal(object? facts) =>
        facts is IReadOnlyList<(string Key, string Value)> list && list.FirstOrDefault(f => f.Key == "last local result") is { Key: not null } fact
            ? fact.Value
            : null;

    public sealed class SaidConverter : OneWayMultiConverter
    {
        public override object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            values[0] as string ?? values[1] as string;
    }
}
