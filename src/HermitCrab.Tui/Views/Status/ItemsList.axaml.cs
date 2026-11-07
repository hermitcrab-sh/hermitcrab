using Avalonia;
using Avalonia.Controls;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class ItemsList : UserControl
{
    public ItemsList()
    {
        InitializeComponent();
        List.ContainerPrepared += (_, e) => Space(e.Container, e.Index);
        List.ContainerIndexChanged += (_, e) => Space(e.Container, e.NewIndex);
    }

    /// <summary>A blank line before every group header but the first: a margin outside the row, so a selected
    /// header's band stays one line.</summary>
    private void Space(Control container, int index) =>
        container.Margin = index > 0 && index < List.ItemCount && List.Items[index] is GroupViewModel ? new Thickness(0, 1, 0, 0) : default;
}
