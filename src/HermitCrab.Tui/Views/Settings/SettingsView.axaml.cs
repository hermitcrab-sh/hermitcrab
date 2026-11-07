using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Render;
using HcTheme = HermitCrab.Tui.Styles.Theme;   // a control's own Theme property would hide it
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Settings;

/// <summary>
/// Lays the Settings screen's lines out from <see cref="SettingsViewModel"/> as the renderer does
/// (<c>ScreenRenderer.Settings.cs</c>): the backends table, a blank line between sections, each text field
/// under its label in a box, the help wrapped to its pane. Widths come from the terminal's columns, so text is cut
/// where the renderer cuts it. Rebuilt whenever the selection, an edit, a value or the size changes; one way.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private const string Placeholder = "where `chezmoi source-path` says";

    private readonly ItemsControl _sections;
    private readonly ItemsControl _rows;
    private readonly ItemsControl _help;
    private readonly Controls.Pane _form;
    private readonly Controls.Pane _helpPane;
    private readonly TextBlock _writes;
    private ShellViewModel? _shell;
    private SettingsViewModel? _settings;

    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);
        _sections = this.FindControl<ItemsControl>("Sections")!;
        _rows = this.FindControl<ItemsControl>("Rows")!;
        _help = this.FindControl<ItemsControl>("HelpLines")!;
        _form = this.FindControl<Controls.Pane>("Form")!;
        _helpPane = this.FindControl<Controls.Pane>("Help")!;
        _writes = this.FindControl<TextBlock>("Writes")!;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
        }

        Follow(_shell?.Settings);
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.View) or nameof(ShellViewModel.Columns))
        {
            Follow(_shell!.Settings);   // Settings isn't observable; it's set before the screen opens
        }
    }

    private void Follow(SettingsViewModel? settings)
    {
        if (!ReferenceEquals(settings, _settings))
        {
            if (_settings is not null)
            {
                _settings.PropertyChanged -= OnSettingsChanged;
            }

            _settings = settings;
            if (_settings is not null)
            {
                _settings.PropertyChanged += OnSettingsChanged;
            }
        }

        Show();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) => Show();

    private void Show()
    {
        if (_shell is not { } shell || _settings is not { } settings)
        {
            _sections.ItemsSource = _rows.ItemsSource = _help.ItemsSource = null;
            return;
        }

        var right = ScreenRenderer.RightWidthFor(shell.Columns);
        this.FindControl<Grid>("Columns")!.ColumnDefinitions[4].Width = new GridLength(right);
        var formWidth = shell.Columns - ScreenRenderer.LeftWidth - 2 - right;

        var current = settings.Selected.Section;
        _sections.ItemsSource = settings.Sections
            .Select(s => s == current ? Line("› " + s, Tokens.Accent200, Tokens.Accent900) : Line("  " + s, Tokens.Neutral400))
            .ToList();

        _form.Title = current;
        _writes.Text = $"writes {ScreenRenderer.Fit(ScreenRenderer.Home(settings.Path), Math.Max(10, formWidth - 30))}";
        _rows.ItemsSource = FormLines(settings, formWidth - 4);

        var row = settings.Selected;
        _helpPane.Title = row.Label;
        _help.ItemsSource = HelpLinesFor(row, right - 2);
    }

    /// <param name="width">The form's text width: inside the frame, less a cell of padding each side.</param>
    private static List<object> FormLines(SettingsViewModel settings, int width)
    {
        var lines = new List<object>();
        if (settings.IsProbing)
        {
            lines.Add(Line("Looking for chezmoi, brew and winget…", Tokens.Neutral500));
            lines.Add(SettingsLine.Blank);
        }
        else
        {
            lines.Add(new SettingsHeader());
        }

        var rows = settings.Rows;
        string? lastSection = null;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (lastSection is not null && row.Section != lastSection)
            {
                lines.Add(SettingsLine.Blank);   // between the backends and the general settings
            }

            lastSection = row.Section;
            var selected = i == settings.SelectedIndex;
            var shade = selected ? HcTheme.Brush(Tokens.Accent900) : null;
            var label = HcTheme.Brush(selected ? Tokens.Accent100 : Tokens.Neutral200);
            switch (row.Kind)
            {
                case SettingKind.Backend when row.Backend is { } backend:
                    var (mark, markFg) = !backend.Applies ? ("–", Tokens.Neutral600) : backend.Found ? ("✓", Tokens.OkFg) : ("✗", Tokens.MissingFg);
                    lines.Add(new SettingsBackend(mark, HcTheme.Brush(markFg), ScreenRenderer.Fit(backend.Name, 10), label,
                        backend.Version ?? "—", ScreenRenderer.Fit(backend.Path, width - 27),
                        HcTheme.Brush(backend.Applies ? Tokens.Neutral400 : Tokens.Neutral600), shade));
                    break;
                case SettingKind.Toggle:
                    lines.Add(new SettingsToggle(row.IsOn ? "[x]" : "[ ]", HcTheme.Brush(row.IsOn ? Tokens.OkFg : Tokens.Neutral500),
                        ScreenRenderer.Fit(row.Label, width - 4), label, shade));
                    break;
                case SettingKind.Text:
                    lines.Add(SettingsLine.Blank);
                    lines.Add(Line(row.Label, Tokens.Neutral500));
                    var editing = selected && settings.Editing is not null;
                    var boxWidth = Math.Min(width, 70);
                    var value = editing ? settings.Editing : row.Text;
                    lines.Add(new SettingsField(
                        value is null && !editing ? Placeholder : ScreenRenderer.Fit(value ?? "", boxWidth - 5),
                        HcTheme.Brush(value is null ? Tokens.Neutral600 : selected ? Tokens.Accent100 : Tokens.Neutral200),
                        HcTheme.Brush(editing || selected ? Tokens.Accent : Tokens.Neutral800), editing, boxWidth));
                    break;
            }
        }

        return lines;
    }

    /// <summary>The help pane: the row's help wrapped to the pane, and a found backend's version and path.</summary>
    /// <param name="inner">The pane's width inside its frame.</param>
    private static List<SettingsLine> HelpLinesFor(SettingRow row, int inner)
    {
        var lines = ScreenRenderer.Wrap(row.Help, inner - 2).Select(l => Line(l, Tokens.Neutral200)).ToList();
        if (row.Backend is { Found: true } backend)
        {
            lines.Add(SettingsLine.Blank);
            lines.Add(new SettingsLine([Segment("version  ", Tokens.Neutral600), Segment(backend.Version!, Tokens.Neutral300)]));
            lines.Add(new SettingsLine([Segment("path     ", Tokens.Neutral600),
                Segment(ScreenRenderer.Fit(backend.Path, inner - 11), Tokens.Neutral300)]));
        }

        return lines;
    }

    private static SettingsLine Line(string text, string fg, string? shade = null) =>
        new([Segment(text, fg)], shade is null ? null : HcTheme.Brush(shade));

    private static SettingsSegment Segment(string text, string fg) => new(text, HcTheme.Brush(fg));
}
