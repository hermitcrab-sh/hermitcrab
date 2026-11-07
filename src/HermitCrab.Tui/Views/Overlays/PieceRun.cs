using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>A line of <see cref="Piece"/>s side by side, each in its own colours: a label with its matched
/// characters lit, a bullet and its text, a shaded diff line.</summary>
public sealed class PieceRun : StackPanel
{
    public static readonly StyledProperty<IReadOnlyList<Piece>?> PiecesProperty =
        AvaloniaProperty.Register<PieceRun, IReadOnlyList<Piece>?>(nameof(Pieces));

    static PieceRun()
    {
        PiecesProperty.Changed.AddClassHandler<PieceRun>((run, _) => run.Build());
    }

    public PieceRun() => Orientation = Orientation.Horizontal;

    public IReadOnlyList<Piece>? Pieces
    {
        get => GetValue(PiecesProperty);
        set => SetValue(PiecesProperty, value);
    }

    private void Build()
    {
        Children.Clear();
        foreach (var piece in Pieces ?? [])
        {
            Children.Add(new TextBlock { Text = piece.Text, Foreground = piece.Foreground, Background = piece.Background });
        }
    }
}
