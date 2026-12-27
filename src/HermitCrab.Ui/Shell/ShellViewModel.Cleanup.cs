using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Shell;

public sealed partial class ShellViewModel
{
    public Action? ReviewWindowsApps { get; init; }

    public bool HasCleanup => Status.Workspace.Context.Target is { Os: TargetOs.Windows, HasDesktopSession: true };

    public bool ShowCleanupTab => HasCleanup && (Layout == LayoutMode.Wide || View == ShellView.Cleanup);

    public string CleanupAccount => $"Current account · {Status.Workspace.Context.Target.User}";

    [ObservableProperty]
    private string _cleanupSummary = "";

    private async Task OpenCleanup()
    {
        if (!HasCleanup)
        {
            return;
        }

        View = ShellView.Cleanup;
        await RefreshCleanupAsync();
    }

    public async Task RefreshCleanupAsync()
    {
        CleanupSummary = "Reading cleanup preferences…";
        CleanupSummary = await WindowsAppCleanup.DescribeAsync(Status.Workspace);
    }

    [RelayCommand]
    private void ReviewCleanup()
    {
        if (!HasCleanup || View != ShellView.Cleanup || Overlay != Overlay.None)
        {
            return;
        }

        if (Status.IsChecking || Status.Items.Any(i => i.IsBusy))
        {
            Status.Message = "Wait for the current check or fix to finish before reviewing Windows apps.";
            return;
        }

        ReviewWindowsApps?.Invoke();
    }

    private Task CleanupKey(KeyPress key)
    {
        if (Global(key) is { } global)
        {
            return global;
        }

        return key switch
        {
            { Key: KeyName.Escape } => Toggle(ShellView.Cleanup),
            { Key: KeyName.Enter } => Do(ReviewCleanup),
            { Char: 'r' } => Guard(RefreshCleanupAsync),
            _ => Task.CompletedTask,
        };
    }
}
