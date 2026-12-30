using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using HermitCrab.Engine.Processes;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Setup;
using HcTheme = HermitCrab.Tui.Styles.Theme;   // a control's own Theme property would hide it

namespace HermitCrab.Tui.Views.Startup;

/// <summary>A run of text in one colour.</summary>
public sealed record StartupSegment(string Text, IBrush Foreground);

/// <summary>A line of the welcome or load-failed box; no runs is a blank line.</summary>
public sealed record StartupLine(IReadOnlyList<StartupSegment> Segments);

public sealed partial class StartupView : UserControl
{
    private string? _problem;
    private WelcomeViewModel? _welcome;
    private string? _source;
    private Size _laidOut;

    public StartupView()
    {
        InitializeComponent();
        Retry.Click += (_, _) => RetryRequested?.Invoke(this, EventArgs.Empty);
        Quit.Click += (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty);
        SizeChanged += (_, _) => Layout(force: true);
    }

    /// <summary>Try again was clicked.</summary>
    public event EventHandler? RetryRequested;

    /// <summary>Quit was clicked.</summary>
    public event EventHandler? QuitRequested;

    /// <summary>The loading screen, for <paramref name="source"/> (null: the repo chezmoi names).</summary>
    public void ShowLoading(string? source)
    {
        var changed = _welcome is not null || _source != source;
        _problem = null;
        _source = source;
        Bind(null);
        Layout(changed);
    }

    public void ShowWelcome(string? source, string? problem, WelcomeViewModel welcome)
    {
        var changed = !ReferenceEquals(_welcome, welcome) || _problem != problem || _source != source;
        _source = source;
        _problem = problem;
        Bind(welcome);
        Layout(changed);
    }

    private void Bind(WelcomeViewModel? welcome)
    {
        if (ReferenceEquals(_welcome, welcome))
        {
            return;
        }

        if (_welcome is not null)
        {
            _welcome.PropertyChanged -= OnWelcomeChanged;
        }

        _welcome = welcome;
        if (_welcome is not null)
        {
            _welcome.PropertyChanged += OnWelcomeChanged;
        }

        Welcome.DataContext = _welcome;
        Welcome.IsVisible = _welcome is not null;
    }

    private void OnWelcomeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WelcomeViewModel.IsEditing))
        {
            // Now, and again after layout: the field only takes focus once IsEditing has reached it.
            Dispatcher.UIThread.Post(FocusField, DispatcherPriority.Loaded);
        }
    }

    private void FocusField()
    {
        if (_welcome is { IsEditing: true })
        {
            Field.Focus();
            Field.CaretIndex = Field.Text?.Length ?? 0;
        }
    }

    private void Layout(bool force)
    {
        var width = (int)Bounds.Width;
        var height = (int)Bounds.Height;
        if (width <= 0 || height <= 0 || (!force && _laidOut == Bounds.Size))
        {
            return;
        }

        _laidOut = Bounds.Size;
        Loading.IsVisible = _welcome is null;
        Box.IsVisible = _welcome is not null;
        if (_welcome is null)
        {
            var text = $"Loading {ToolText.Line(_source ?? "the spec repo")}…";
            LoadingText.Text = " " + text;
            var length = 2 + Words.Width(text);   // the spinner, a space, the text (a source path may hold wide characters)
            Progress.Width = length;
            Loading.Margin = new Thickness(Math.Max(0, (width - length) / 2), height / 2, 0, 0);
            return;
        }

        // A terminal too small for the box (under 4 columns or 2 rows) gets none rather than a negative size.
        var boxWidth = Math.Max(0, Math.Min(84, width - 4));
        var inner = Math.Max(1, boxWidth - 4);
        var lines = new List<StartupLine>();
        void Add(string text, string color) => lines.AddRange(Words.Wrap(ToolText.Line(text), inner)
            .Select(line => new StartupLine([new(line, HcTheme.Brush(color))])));

        if (_problem is not null)
        {
            Add(_problem, Tokens.DriftedFg);
        }
        if (_source is not null)
        {
            Add(_source, Tokens.Neutral200);
        }

        Lists.Height = _welcome.Choices.Count;
        Help.Height = _welcome.Choices.Max(c => Words.Wrap(c.Help, inner).Count);
        var boxHeight = Math.Max(0, Math.Min(lines.Count + 11 + Lists.Height + Help.Height, height - 2));
        Box.Title = "Welcome to HermitCrab";
        Box.Width = boxWidth;
        Box.Height = boxHeight;
        Box.Margin = new Thickness(Math.Max(0, (width - boxWidth) / 2), Math.Max(0, (height - boxHeight) / 2), 0, 0);
        Lines.ItemsSource = lines;
    }
}
