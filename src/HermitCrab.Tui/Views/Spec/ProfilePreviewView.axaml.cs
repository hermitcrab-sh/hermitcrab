using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using HermitCrab.Engine.Processes;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Views.Spec;

public sealed partial class ProfilePreviewView : UserControl
{
    public static IValueConverter Syntax { get; } = new SyntaxBrush();

    private sealed class SyntaxBrush : OneWayConverter
    {
        public override object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var line = (value as string)?.Trim() ?? "";
            return HermitCrab.Tui.Styles.Theme.Brush(line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal) ? Tokens.Neutral500
                : line.EndsWith(':') || line.StartsWith('[') ? Tokens.Accent200
                : line.StartsWith("- ", StringComparison.Ordinal) || line.Contains('=') ? Tokens.Neutral100
                : Tokens.Neutral200);
        }
    }

    private ProfilePreviewViewModel? _model;
    private bool _placing;

    public ProfilePreviewView()
    {
        InitializeComponent();
        Views.SelectionChanged += (_, _) =>
        {
            if (!_placing && _model is { } model && Views.SelectedIndex is >= 0 and < 4)
            {
                model.View = (ShellView)Views.SelectedIndex;
            }
        };
        Sections.SelectionChanged += (_, _) =>
        {
            if (!_placing && _model is { } model && Sections.SelectedIndex >= 0)
            {
                model.Section = (SpecSection)Sections.SelectedIndex;
                model.InDetails = false;
            }
        };
        Groups.SelectionChanged += (_, _) =>
        {
            if (!_placing && _model is { } model && Groups.SelectedIndex >= 0)
            {
                model.GroupIndex = Groups.SelectedIndex;
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_model is not null)
        {
            _model.PropertyChanged -= OnModelChanged;
        }

        _model = DataContext as ProfilePreviewViewModel;
        if (_model is not null)
        {
            _model.PropertyChanged += OnModelChanged;
            Place();
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProfilePreviewViewModel.Spec))
        {
            Files.DataContext = null;
            Files.DataContext = _model;
        }

        if (e.PropertyName != nameof(ProfilePreviewViewModel.FormText))
        {
            Place(e.PropertyName);
        }
    }

    private void Place(string? change = null)
    {
        if (_model is not { Columns: > 0 } model || _placing)
        {
            return;
        }

        _placing = true;
        try
        {
            var spec = model.View == ShellView.Spec;
            var files = spec && model.Section == SpecSection.Files;
            var profiles = spec && model.Section == SpecSection.Profiles;
            var preview = model.Preview;
            var panel = model.PanelTitle is not null;
            Views.IsEnabled = !panel && !model.Editing && !model.Fresh;
            Sections.IsEnabled = !panel && (!model.Fresh || model.Editing);
            Views.SelectedIndex = (int)model.View;
            Sections.SelectedIndex = (int)model.Section;
            Sections.IsVisible = spec;
            var name = ToolText.Line(preview.SelectedProfile ?? "none");
            var diagnostics = preview.Diagnostics.Count == 0 ? "" : $" · {preview.Diagnostics.Count} diagnostics";
            var mode = model.Editing ? "Draft" : model.Fresh ? "First run" : "Preview";
            Summary.Text = $"{mode} · {name} · {model.Os}{diagnostics}";
            Actions.Text = model.EditorHints;
            Message.IsVisible = model.Notice.Length > 0;
            Message.Text = ToolText.Line(model.Notice);
            Form.IsVisible = panel && model.ReviewLines is null;
            Files.IsVisible = files && !panel;
            Body.IsVisible = (!files || panel) && !Form.IsVisible;
            if (Form.IsVisible)
            {
                Form.Title = $"Draft · {name}";
                Prompt.Text = ToolText.Line(model.PanelTitle!);
                Field.IsVisible = model.Typing;
                Options.IsVisible = !model.Typing;
                Hints.Text = "Changes stay in the draft until review and save.";
                if (model.Typing)
                {
                    Field.Focus();
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Form.IsEffectivelyVisible && model.Typing)
                        {
                            Field.Focus();
                        }
                    }, DispatcherPriority.Loaded);
                    if (change == nameof(model.PanelTitle))
                    {
                        Field.SelectAll();
                    }
                }
                else
                {
                    Options.ItemsSource = model.Choices.Select(ToolText.Line).ToList();
                    Options.SelectedIndex = model.ChoiceIndex;
                    if (model.Choices.Count > 0)
                    {
                        Options.ScrollIntoView(model.ChoiceIndex);
                    }
                }

                return;
            }

            if (model.ReviewLines is { } review)
            {
                Membership.IsVisible = false;
                Body.ColumnDefinitions[0].Width = new GridLength(0);
                Body.ColumnDefinitions[1].Width = new GridLength(0);
                Details.Title = "Review changes";
                Details.IsVisible = Details.IsActive = true;
                Hints.Text = "↑↓ scroll · Review affected profiles and files";
                Lines.ItemsSource = review.Select(l => l with { Text = ToolText.Printable(l.Text) }).ToList();
                Scroller.ScrollToHome();
                Scroller.Focus();
                return;
            }
            if (files)
            {
                Hints.Text = "Tab panes · ↑↓ line · Enter open · Esc back";
                Files.Follow();
                return;
            }

            var wide = model.Layout == LayoutMode.Wide && spec;
            var list = spec && (wide || !model.InDetails || profiles && model.Layout == LayoutMode.Narrow) && preview.Groups.Count > 0;
            var both = list && (wide || profiles && model.Layout == LayoutMode.Narrow);
            Membership.IsVisible = list;
            Membership.IsActive = !model.InDetails;
            Details.IsVisible = both || !list;
            Details.IsActive = !list || model.InDetails;
            var left = both ? model.Columns / 2 : list ? model.Columns : 0;
            Body.ColumnDefinitions[0].Width = new GridLength(left);
            Body.ColumnDefinitions[1].Width = new GridLength(both ? 1 : 0);
            Hints.Text = !spec ? "↑↓ scroll · Esc Spec"
                : profiles ? "←→ profile · o OS · Tab items · Enter group"
                : "↑↓ group · Enter contents · Esc back";
            if (model.Fresh && !model.Editing)
            {
                Hints.Text = "w Choose folder or clone";
            }
            else if (model.Editing && preview.Groups.Count == 0)
            {
                Hints.Text = profiles ? "g Groups · n New profile" : "n New group · p Profiles";
            }
            else if (model.Editing)
            {
                Hints.Text = (profiles ? "Space toggle · x exceptions" : "Enter items · a add") +
                    " · n new · r rename · d delete" + (profiles ? " · ←→ profile · o OS" : " · p Profiles");
            }
            if (list && change != nameof(model.GroupIndex))
            {
                DrawGroups(model, profiles, left);
            }

            Groups.SelectedIndex = model.GroupIndex;
            if (list && model.Group is not null)
            {
                Groups.ScrollIntoView(model.GroupIndex);
            }

            var title = !spec ? model.View.ToString() : profiles
                ? $"Effective items · {model.Entries.Count}" : $"{ToolText.Line(model.Group ?? "Groups")} · {model.Entries.Count}";
            Details.Title = Words.Fit(title, Math.Max(1, model.Columns - left - 9));
            if (change != nameof(model.InDetails) && !(profiles && change == nameof(model.GroupIndex)))
            {
                Lines.ItemsSource = model.Details().Select(line => line with { Text = ToolText.Printable(line.Text) }).ToList();
                Scroller.ScrollToHome();
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (!model.Typing && Details.IsEffectivelyVisible && (!Membership.IsVisible || model.InDetails))
                {
                    Scroller.Focus();
                }
            }, DispatcherPriority.Loaded);
        }
        finally
        {
            _placing = false;
        }
    }

    private void DrawGroups(ProfilePreviewViewModel model, bool profiles, int width)
    {
        var preview = model.Preview;
        var names = preview.Profiles.Keys.ToList();
        var groupWidth = Math.Max(5, preview.Groups.Select(g => Words.Width(ToolText.Line(g))).DefaultIfEmpty().Max());
        var widths = names.Select(n => Words.Width(ToolText.Line(n)) + 3).ToList();
        var matrix = profiles && model.Layout == LayoutMode.Wide && names.Count > 0 && groupWidth + widths.Sum() <= width - 6;
        Membership.Title = profiles ? "Membership" : $"Groups · {preview.Groups.Count}";
        Header.IsVisible = matrix;
        if (matrix)
        {
            Header.Text = Pad("Group", groupWidth) + string.Concat(names.Select((n, i) =>
                Pad((n == preview.SelectedProfile ? " ›" : "  ") + ToolText.Line(n), widths[i])));
        }

        Groups.ItemsSource = preview.Groups.Select(group =>
        {
            var label = ToolText.Line(group);
            if (!profiles)
            {
                return $"{label} · {preview.GroupItems.GetValueOrDefault(group)?.Count ?? 0}";
            }

            if (!matrix)
            {
                return (preview.SelectedProfile is { } p && model.Includes(p, group) ? "[x] " : "[ ] ") + label;
            }

            return Pad(label, groupWidth) + string.Concat(names.Select((n, i) =>
                Pad(model.Includes(n, group) ? "  ✓" : "  ·", widths[i])));
        }).ToList();

        static string Pad(string text, int cells) => text + new string(' ', Math.Max(0, cells - Words.Width(text)));
    }
}
