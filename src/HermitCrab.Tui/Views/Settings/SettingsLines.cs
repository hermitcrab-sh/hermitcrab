using Avalonia.Media;

namespace HermitCrab.Tui.Views.Settings;

// The Settings screen's lines as SettingsView.axaml draws them, built from SettingsViewModel by SettingsView.axaml.cs.
// Colours are theme tokens' brushes (Theme.Brush); a null Shade is the pane's own ground.

/// <summary>A run of text in one colour.</summary>
public sealed record SettingsSegment(string Text, IBrush Foreground);

/// <summary>A line of runs; no runs is a blank line.</summary>
public sealed record SettingsLine(IReadOnlyList<SettingsSegment> Segments, IBrush? Shade = null)
{
    public static SettingsLine Blank { get; } = new([]);
}

/// <summary>The backends table's <c>NAME VERSION PATH</c> header.</summary>
public sealed record SettingsHeader;

/// <summary>A backend: found ✓, not found ✗, or not used on this OS –.</summary>
public sealed record SettingsBackend(string Mark, IBrush MarkForeground, string Name, IBrush NameForeground, string Version,
    string Path, IBrush PathForeground, IBrush? Shade);

/// <summary>A checkbox and its label.</summary>
public sealed record SettingsToggle(string Box, IBrush BoxForeground, string Label, IBrush LabelForeground, IBrush? Shade);

/// <summary>A text field's three-row box: the value (or the placeholder), and while editing, the block caret.</summary>
public sealed record SettingsField(string Value, IBrush ValueForeground, IBrush Border, bool IsEditing, double Width);
