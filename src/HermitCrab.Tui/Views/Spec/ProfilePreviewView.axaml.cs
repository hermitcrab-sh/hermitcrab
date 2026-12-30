using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Engine.Processes;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Views.Spec;

public sealed partial class ProfilePreviewView : UserControl
{
    private ProfilePreviewViewModel? _model;
    private bool _placing;

    public ProfilePreviewView()
    {
        InitializeComponent();
        Views.SelectionChanged += (_, _) =>
        {
            if (!_placing && _model is { } model && ViewTabs.ViewAt(Views.SelectedIndex) is { } view)
            {
                model.View = view;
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

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e) => Place(e.PropertyName);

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
            Views.SelectedIndex = (int)model.View;
            Sections.SelectedIndex = (int)model.Section;
            Sections.IsVisible = spec;
            var name = ToolText.Line(preview.SelectedProfile ?? "none");
            var diagnostics = preview.Diagnostics.Count == 0 ? "" : $" · {preview.Diagnostics.Count} diagnostics";
            Summary.Text = $"Preview · {name} · {model.Os}{diagnostics}";
            Files.IsVisible = files;
            Body.IsVisible = !files;
            if (files)
            {
                Hints.Text = "Tab panes · ↑↓ scroll · Enter open · Esc back";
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
                if (Details.IsEffectivelyVisible && (!Membership.IsVisible || model.InDetails))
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
