using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Render;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Board;

/// <summary>
/// A board column, kept as the renderer keeps it: its cards are <see cref="ShellViewModel.Cards"/> for its state,
/// as many whole cards as fit above the last two rows, scrolled only when the selection leaves them (the first card
/// shown is kept between changes); the title counts the cards; the column holding the selection has focus. The view
/// model doesn't raise changes for any of these, so they're refreshed when the rows or the selection change.
/// </summary>
public sealed partial class BoardColumnView : UserControl
{
    public static readonly StyledProperty<DisplayGroup> GroupProperty =
        AvaloniaProperty.Register<BoardColumnView, DisplayGroup>(nameof(Group));

    private readonly Controls.Pane _frame;
    private readonly ScrollViewer _scroller;
    private readonly ItemsControl _cards;
    private readonly TextBlock _more;
    private readonly TextBlock _footer;
    private ShellViewModel? _shell;
    private IReadOnlyList<ItemViewModel> _shown = [];
    private int _top;

    public BoardColumnView()
    {
        AvaloniaXamlLoader.Load(this);
        _frame = this.FindControl<Controls.Pane>("Frame")!;
        _scroller = this.FindControl<ScrollViewer>("Scroller")!;
        _cards = this.FindControl<ItemsControl>("Cards")!;
        _more = this.FindControl<TextBlock>("More")!;
        _footer = this.FindControl<TextBlock>("Footer")!;
        _frame.Classes.Add(Group.ToString());   // the default (Drifted) raises no change
        SizeChanged += (_, _) => Refresh();
        _scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ExtentProperty)
            {
                Scroll();
            }
        };
    }

    /// <summary>The state whose items this column shows.</summary>
    public DisplayGroup Group
    {
        get => GetValue(GroupProperty);
        set => SetValue(GroupProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GroupProperty)
        {
            _frame.Classes.Remove(change.OldValue?.ToString() ?? "");
            _frame.Classes.Add(change.NewValue!.ToString()!);
            Refresh();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.Status.PropertyChanged -= OnStatusChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.Status.PropertyChanged += OnStatusChanged;
        }

        _top = 0;
        Refresh();
    }

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusViewModel.Rows) or nameof(StatusViewModel.Selected))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        if (_shell is not { } shell)
        {
            return;
        }

        var cards = shell.Cards(Group);
        if (!cards.SequenceEqual(_shown))
        {
            _shown = [.. cards];
            _cards.ItemsSource = _shown;
        }

        // Cut, not ellipsed, to what the frame leaves, as the renderer's frame cuts a title.
        var title = $"{Group.Glyph()} {Group.Title()} {cards.Count}";
        var room = Math.Max(0, (int)Bounds.Width - 6);
        _frame.Title = Bounds.Width > 0 && title.Length > room ? title[..room] : title;
        _frame.IsActive = ShellViewModel.BoardColumns[shell.BoardColumn] == Group;

        // The column's bulk action, on its last row.
        _footer.Text = Group switch
        {
            DisplayGroup.Drifted or DisplayGroup.Missing when cards.Any(i => i.IsFixable) => "F fix column",
            DisplayGroup.Manual when cards.Count > 0 => "␣ tick · commits to fleet/",
            _ => "",
        };

        var fit = Room();
        _scroller.Height = fit * ScreenRenderer.CardHeight;
        var hidden = cards.Count - Math.Min(cards.Count, fit);
        _more.Text = hidden > 0 ? $"+{hidden} more · j/k scrolls" : "";
        Scroll();
    }

    /// <summary>Whole cards that fit above the "+n more" and footer rows: at least one.</summary>
    private int Room() => Math.Max(1, ((int)Bounds.Height - 2 - 2) / ScreenRenderer.CardHeight);

    private void Scroll()
    {
        var room = Room();
        var selected = -1;
        for (var i = 0; i < _shown.Count; i++)
        {
            if (ReferenceEquals(_shown[i], _shell?.Status.SelectedItem))
            {
                selected = i;
            }
        }

        if (selected >= 0)
        {
            _top = selected < _top ? selected : selected >= _top + room ? selected - room + 1 : _top;
        }

        _top = Math.Clamp(_top, 0, Math.Max(0, _shown.Count - room));
        _scroller.Offset = new Vector(0, _top * ScreenRenderer.CardHeight);
    }
}
