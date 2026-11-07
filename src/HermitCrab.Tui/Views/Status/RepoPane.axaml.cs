using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class RepoPane : UserControl
{
    private StatusViewModel? _status;

    public RepoPane() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_status is not null)
        {
            _status.PropertyChanged -= OnStatusChanged;
        }

        _status = (DataContext as ShellViewModel)?.Status;
        if (_status is not null)
        {
            _status.PropertyChanged += OnStatusChanged;
        }

        Refresh();
    }

    // The tree changes when an item changes group (Rows) or the selection moves.
    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusViewModel.Rows) or nameof(StatusViewModel.Selected))
        {
            Refresh();
        }
    }

    private void Refresh() =>
        this.FindControl<ItemsControl>("Entries")!.ItemsSource = _status is null ? null : RepoTree.Build(_status);
}
