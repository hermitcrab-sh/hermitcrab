using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Tui.Views.Startup;

/// <summary>Shows <see cref="AddItemViewModel"/> in place of the status screen; <see cref="Shell.ShellWindow"/> opens
/// and closes it and takes its keys. Keyboard focus and the lit frame follow <see cref="AddItemViewModel.Focus"/>.</summary>
public sealed partial class AddItemView : UserControl
{
    private const int BoxWidth = 84;
    private const int BoxHeight = 24;

    private AddItemViewModel? _form;

    public AddItemView()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            Box.Width = Math.Max(0, Math.Min(BoxWidth, (int)Bounds.Width - 2));
            Box.Height = Math.Max(0, Math.Min(BoxHeight, (int)Bounds.Height - 1));
        };

        // A click puts focus in a field without going through the keys.
        IdBox.GotFocus += (_, _) => Follow(AddItemField.Id);
        NoteBox.GotFocus += (_, _) => Follow(AddItemField.Note);
        CheckBox.GotFocus += (_, _) => Follow(AddItemField.Check);
        SetBox.GotFocus += (_, _) => Follow(AddItemField.Set);
        VersionBox.GotFocus += (_, _) => Follow(AddItemField.Version);
    }

    public void Show(AddItemViewModel? form)
    {
        if (_form is not null)
        {
            _form.PropertyChanged -= OnFormChanged;
        }

        _form = form;
        DataContext = form;
        if (form is not null)
        {
            form.PropertyChanged += OnFormChanged;
            Light();
        }
    }

    private void Follow(AddItemField field)
    {
        if (_form is not null)
        {
            _form.Focus = field;
        }
    }

    private void OnFormChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AddItemViewModel.Focus) or nameof(AddItemViewModel.IsBrowsing) or nameof(AddItemViewModel.IsSearchingPackages))
        {
            Light();
            Dispatcher.UIThread.Post(MoveFocus, DispatcherPriority.Loaded);
        }
    }

    private void Light()
    {
        var at = _form!.Focus;
        KindLabel.Classes.Set("editing", at == AddItemField.Kind);
        Mark(IdLabel, IdFrame, at == AddItemField.Id);
        Mark(NoteLabel, NoteFrame, at == AddItemField.Note);
        Mark(CheckLabel, CheckFrame, at == AddItemField.Check);
        Mark(SetLabel, SetFrame, at == AddItemField.Set);
        RuntimeLabel.Classes.Set("editing", at == AddItemField.Runtime);
        InstallerLabel.Classes.Set("editing", at == AddItemField.Installer);
        FnmDefaultLabel.Classes.Set("editing", at == AddItemField.FnmDefault);
        Mark(VersionLabel, VersionFrame, at == AddItemField.Version);
        Mark(PackageLabel, PackageFrame, at == AddItemField.Package);
        DestinationLabel.Classes.Set("editing", at == AddItemField.Destination);
    }

    private static void Mark(TextBlock label, Border frame, bool on)
    {
        label.Classes.Set("editing", on);
        frame.Classes.Set("editing", on);
    }

    private void MoveFocus()
    {
        var box = _form is { IsBrowsing: true } ? QueryBox : _form is { IsSearchingPackages: true } ? PackageQueryBox : _form?.Focus switch
        {
            AddItemField.Id => IdBox,
            AddItemField.Note => NoteBox,
            AddItemField.Check => CheckBox,
            AddItemField.Set => SetBox,
            AddItemField.Version => VersionBox,
            _ => null,
        };
        if (box is not null)
        {
            box.Focus();
            box.CaretIndex = box.Text?.Length ?? 0;
        }
        else
        {
            Focus();   // off the text box, so its caret goes too
        }
    }
}
