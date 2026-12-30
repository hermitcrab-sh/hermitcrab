using HermitCrab.Engine;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Setup;

public sealed class ProfileSetupViewModel(ITransport transport, string source, string profile)
{
    private ProfileProvisioning? _review;
    public string Profile => profile;
    public string? Review => _review?.Review;
    public string? Active { get; private set; }
    public string Excludes { get; private set; } = "";
    public string Overrides { get; private set; } = "{}";
    public bool CanSave => _review is { Active: false };
    public bool CanCheck => _review is { Active: true };
    public IReadOnlyList<string> Lines { get; private set; } = [];
    public string Message { get; private set; } = "";

    public async Task ReviewAsync(string? excludes = null, string? overrides = null)
    {
        _review = null;
        Message = "";
        var plan = await MachineAssignment.PlanAsync(transport, source, profile,
            excludes?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), overrides);
        Active = plan.Current.Profile;
        Excludes = string.Join(", ", plan.Selection.Excludes);
        Overrides = plan.Selection.Overrides;
        Lines = [.. plan.Describe().Select(ToolText.Clean)];
        try
        {
            _review = await ProfileProvisioning.ReviewAsync(transport, plan);
            Lines = [.. _review.Details.Select(ToolText.Clean)];
            Message = CanCheck ? "Active here · check or set up separately" : "Review before assigning · installs nothing";
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            Lines = [ToolText.Clean(ex.Message), .. Lines];
            Message = "Blocked · correct the errors and review again";
        }
    }

    public async Task SaveAsync()
    {
        if (_review is not { Active: false } review)
        {
            return;
        }

        await review.SaveAsync(review.Review);
        await ReviewAsync();
        Message = $"Assigned {profile}. Nothing installed or removed.";
    }

    public async Task<IReadOnlyList<string>> CheckAsync()
    {
        if (_review is not { Active: true } review)
        {
            return [];
        }

        await review.RequireCurrentAsync();
        var load = await Workspace.LoadAsync(transport, source, allowComposition: true);
        if (load.Workspace is not { Composition: { } loaded } workspace || loaded.Review != review.Review)
        {
            throw new InvalidOperationException("The selection changed. Review the active profile again.");
        }

        var results = new List<ItemResult>();
        await foreach (var row in workspace.CheckAsync())
        {
            results.Add(row);
        }
        var complete = StatusViewModel.CompleteResults(workspace.Items, results);
        if (complete)
        {
            await workspace.RecordAsync(results, DateTimeOffset.UtcNow);
        }
        Message = $"{profile} · {results.Count} checked · {results.Count(r => r.State.IsProblem())} need attention" +
            (complete ? "" : " · Incomplete results in memory only");
        Lines = [Message, .. results.OrderByDescending(r => r.State.IsProblem())
            .Select(r => ToolText.Clean($"{r.State.Label()} · {r.Id} · {r.Summary}"))];
        return Lines;
    }

    public async Task<bool> ReadyAsync()
    {
        if (_review is not { Active: true } review)
        {
            return false;
        }

        await review.RequireCurrentAsync();
        return true;
    }

    public static bool IsExpected(Exception ex) => ex is IOException or InvalidDataException or InvalidOperationException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
