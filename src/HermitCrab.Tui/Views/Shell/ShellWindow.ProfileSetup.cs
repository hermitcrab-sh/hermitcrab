using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Setup;
using HermitCrab.Tui.Views.Spec;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Views.Shell;

public sealed partial class ShellWindow
{
    partial void ConfigureProfileEditor(ProfilePreviewViewModel preview)
    {
        preview.ReviewOutputs = ReviewOutputsAsync;
        preview.FileOutputs = (root, yaml, profile, os) =>
        {
            var plan = ProfileGeneration.Plan(root, yaml, profile, os);
            if (plan.HasErrors)
            {
                throw new InvalidOperationException(string.Join("\n", plan.Diagnostics));
            }
            return [.. plan.Files.Where(f => !f.Remove).Select(f => new ProfileFileOutput(f.Path, f.Content))];
        };

        if (_afterLoad is { Length: > 0 } result)
        {
            preview.ReportMachineAction(result);
            preview.Notice = result;
            _afterLoad = null;
        }
    }

    internal static Task<ProfileOutputReview> ReviewOutputsAsync(ITransport transport, string source, string? original, string draft)
    {
        var plan = ProfileGeneration.PlanEdit(source, original, draft);
        var lines = plan.Diagnostics.Select(d => ToolText.Printable(d.ToString())).ToList();
        foreach (var file in plan.Files.Where(f => f.Changed && f.Path != SpecLoader.FileName))
        {
            if (file.Remove)
            {
                lines.Add($"Remove generated file · {file.Path}");
            }
            lines.Add(ToolText.Printable(file.Diff));
        }
        return Task.FromResult(new ProfileOutputReview(lines, plan.CanWrite ? () =>
        {
            ProfileGeneration.Write(plan);
            return Task.CompletedTask;
        } : null));
    }

    partial void OpenProfileTasks(ITransport transport, string source, string profile, ref bool opened)
    {
        opened = true;
        _ = ShowTasksAsync(transport, source, profile);
    }

    private async Task ShowTasksAsync(ITransport transport, string source, string profile)
    {
        if (_preview is not { } model)
        {
            return;
        }

        try
        {
            await model.RefreshMachineAsync();
            await ProfileChecklistView.ShowAsync(this.FindControl<ContentControl>("Preview")!, transport, source, profile);
        }
        catch (Exception ex) when (ProfileSetupViewModel.IsExpected(ex))
        {
            model.Notice = ToolText.Line(ex.Message);
        }
    }

    partial void OpenProfileSetup(ITransport transport, string source, string profile, ref bool opened)
    {
        var host = this.FindControl<ContentControl>("Preview")!;
        if (host.Content is not ProfilePreviewView previous || _preview is not { } editor)
        {
            return;
        }

        var focus = FocusManager?.GetFocusedElement();
        opened = true;
        var setup = new ProfileSetupViewModel(transport, source, profile, () => _prefs!.Current.Status.DisabledBackends);
        host.Content = new ProfileSetupView(setup)
        {
            ClosePanel = () =>
            {
                host.Content = previous;
                Dispatcher.UIThread.Post(() => focus?.Focus(), DispatcherPriority.Loaded);
            },
            Apply = () =>
            {
                if (setup.Review is not { } review)
                {
                    return;
                }
                // The profile editor covers the entire shell and intercepts keys ahead of the pane.
                _profile = profile;
                _preview = null;
                host.Content = null;
                Redraw();
                _ = RunGuardedAsync(() => RunSetupAsync(source, review));
            },
            Report = async (message, results) =>
            {
                await editor.RefreshMachineAsync();
                editor.ReportMachineAction(message, editor.ActiveProfile == profile ? results : null);
            },
        };
    }
}
