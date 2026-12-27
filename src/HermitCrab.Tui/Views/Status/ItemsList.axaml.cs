using Avalonia;
using Avalonia.Controls;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class ItemsList : UserControl
{
    /// <summary>Show the kind column: the wide layout's four columns rather than the narrow layout's three.</summary>
    public static readonly StyledProperty<bool> ShowKindProperty =
        AvaloniaProperty.Register<ItemsList, bool>(nameof(ShowKind), true);

    public ItemsList()
    {
        InitializeComponent();
        List.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is CheckBox { DataContext: CleanupAppRow app } && DataContext is ShellViewModel shell)
            {
                shell.Focus = HermitCrab.Ui.Shell.Pane.Items;
                shell.Status.Selected = app;
            }
        });
        List.ContainerPrepared += (_, e) => Space(e.Container, e.Index);
        List.ContainerIndexChanged += (_, e) => Space(e.Container, e.NewIndex);
    }

    public bool ShowKind
    {
        get => GetValue(ShowKindProperty);
        set => SetValue(ShowKindProperty, value);
    }

    /// <summary>A blank line before every group header but the first: a margin outside the row, so a selected
    /// header's band stays one line.</summary>
    private void Space(Control container, int index) =>
        container.Margin = index > 0 && index < List.ItemCount && List.Items[index] is GroupViewModel or CleanupViewModel ? new Thickness(0, 1, 0, 0) : default;
}
