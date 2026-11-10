using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Setup;

/// <summary>One line of the status screen's What's next panel.</summary>
/// <param name="Key">The key that does it, or empty when it's something to do elsewhere.</param>
/// <param name="Text">What to do.</param>
/// <param name="Detail">How it stands.</param>
/// <param name="IsDone">Nothing left to do here.</param>
public sealed record WhatsNextRow(string Key, string Text, string Detail, bool IsDone)
{
    public string Mark => IsDone ? "✓" : Key;
}

/// <summary>What the panel says for a repo in this state. Null when there's nothing left to suggest, so someone who
/// has finished setting up never sees it again.</summary>
public static class WhatsNext
{
    /// <summary>Asks the repo how it stands. Dotfiles count as done once any is managed: nobody adds every file found.</summary>
    public static async Task<IReadOnlyList<WhatsNextRow>?> LoadAsync(RepoActions actions, CancellationToken ct = default)
    {
        var found = await actions.FindDotfilesAsync(ct);
        return For(found.Count, actions.ManagesDotfiles, await actions.StateAsync(ct));
    }

    public static IReadOnlyList<WhatsNextRow>? For(int dotfilesFound, bool managesDotfiles, RepoState state)
    {
        var dotfilesDone = managesDotfiles || dotfilesFound == 0;
        var savedDone = state.IsRepo && state.Changed == 0 && state.Remote is not null;
        if (dotfilesDone && savedDone)
        {
            return null;
        }

        var saved = !state.IsRepo ? "not in git yet"
            : state.Changed > 0 ? $"{state.Changed} file(s) not committed"
            : state.Remote is null ? "not pushed anywhere"
            : "saved";
        return
        [
            new("g", "Add your dotfiles", managesDotfiles ? "done" : dotfilesDone ? "none found" : $"{dotfilesFound} found on this machine", dotfilesDone),
            new("g", "Save this repo", saved, savedDone),
            new("", "Set up another machine", savedDone ? "run HermitCrab there and choose Clone" : "after you've pushed", false),
            new("a", "Add a step or setting", "by hand: things chezmoi can't see", false),
        ];
    }
}
