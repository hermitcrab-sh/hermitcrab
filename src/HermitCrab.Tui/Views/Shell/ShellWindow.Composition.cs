using Avalonia.Controls;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Views.Spec;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Shell;

public sealed partial class ShellWindow
{
    private void PresentComposition(StatusViewModel status, RepoActions actions, string? selected, string? lead)
    {
        var workspace = status.Workspace;
        _profile = status.Profile;
        status.Detail.NewerFor = actions.Newer;
        var shell = new ShellViewModel(status, Close)
        {
            ReviewNewer = item => actions.ReviewNewerAsync(item),
            AcceptNewer = (item, to) => AcceptNewerAsync(actions, item, to),
            Settings = new SettingsViewModel(_prefs!, status,
                ct => BackendProbe.ProbeAsync(workspace.Context.Transport, workspace.Context.Target, ct))
            {
                // Start empty has already chosen a folder. Installing chezmoi can reveal another
                // default, but switching mid-edit would redirect the first save or reopen Welcome.
                OfferPrerequisites = () => HandOver(new HandoffRequest(PrerequisitesOnly: true, SessionSource: workspace.Context.SourceDirectory)),
            },
            OpenProfiles = () => OpenProfilesAsync(workspace),
            OpenTasks = status.Items.Any(i => i.Kind is ItemKind.Manual or ItemKind.Wish)
                ? () => OpenTasksAsync(workspace) : null,
            StartReviewedSetup = review => RunSetupAsync(workspace.Context.SourceDirectory, review),
            SavedDisabledBackends = () => (_prefs!.Peek()?.Status.DisabledBackends ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase),
            StartReviewedFix = (ids, checks, pane) => Work.RunAsync(
                new HandoffRequest(Fix: new HandoffFix(workspace.Context.SourceDirectory, ids, Review: checks.Review),
                    PreviousChecks: checks),
                pane.Title, pane.Doing),
            ReloadSpec = async () =>
            {
                await LoadAsync();
                if (_shell is { } loaded)
                {
                    await loaded.ShowViewAsync(ShellView.Spec);
                }
            },
            PreviewProfile = async profile =>
            {
                _profile = profile;
                await LoadAsync();
            },
            RemoveItem = item => RemoveAsync(actions, item),
            RemoveDeclaration = (item, group) => RemoveAsync(new RepoActions(workspace) { EditGroup = group }, item),
        };

        shell.OpenAddItem = () => shell.ChooseDestination(null, group =>
        {
            OpenAddItem(new RepoActions(workspace) { EditGroup = group });
            return Task.CompletedTask;
        });
        shell.EditItem = item => shell.ChooseDestination(item, group =>
            EditAsync(new RepoActions(workspace) { EditGroup = group }, item));
        status.Message = lead ?? (_prefs!.LastLoadError is { } error ? $"Settings changes won't be saved. Using defaults ({error.Message})."
            : status.Message ?? (workspace.CompositionIsFresh ? "Add an item to save your configuration."
                : "r check item · R check all · S set up machine"));
        Present(shell);
        ReopenSettings(shell);
        if (selected is not null && status.Find(selected) is { } same)
        {
            status.Select(same);
        }
    }

    private Task RunSetupAsync(string source, string review) =>
        Work.RunAsync(new HandoffRequest(SetupSource: source, SetupReview: review),
            "Set up this machine", "Preparing setup");

    private async Task OpenTasksAsync(Workspace workspace)
    {
        var context = workspace.Context;
        var model = await ProfileChecklistViewModel.OpenAsync(context.Transport, context.SourceDirectory, workspace.Profile);
        var host = this.FindControl<ContentControl>("Preview")!;
        if (_shell?.Status.Workspace != workspace || host.Content is not null)
        {
            return;
        }

        var view = new ProfileChecklistView { DataContext = model };
        view.CloseRequested += (_, _) =>
        {
            host.Content = null;
            Redraw();
            FollowFocus();
        };
        host.Content = view;
        Redraw();
    }

    private async Task OpenProfilesAsync(Workspace workspace)
    {
        var editor = await ProfilePreviewViewModel.OpenForShellAsync(workspace);
        if (_shell?.Status.Workspace != workspace)
        {
            return;
        }
        ConfigureProfileEditor(editor);
        editor.Saved = async message =>
        {
            _expectSpec = true;
            _afterLoad = message;
            _profile = editor.Preview.SelectedProfile;
            await LoadAsync();
        };
        this.FindControl<ContentControl>("Preview")!.Content = new ProfilePreviewView { DataContext = editor };
        _preview = editor;
        Redraw();
    }
}
