using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Setup;

/// <summary>What the welcome screen can do.</summary>
public enum WelcomeAction
{
    Clone,
    Draft,
    UseFolder,
}

/// <summary>One choice on the welcome screen.</summary>
/// <param name="Placeholder">What its text field asks for; null when it has none.</param>
public sealed record WelcomeChoice(WelcomeAction Action, string Label, string Help, string? Placeholder)
{
    public bool NeedsText => Placeholder is not null;
}

/// <summary>
/// The first-run welcome's choices: clone a dotfiles repo, start one drafted from this machine, or use a folder
/// that's already here. <c>j</c>/<c>k</c> choose and <c>↵</c> goes, by way of the text field when the choice needs one.
/// Whatever goes wrong stays on this screen in the tool's own words, so the user can correct it and go again.
/// </summary>
/// <param name="useFolder">Remember this folder as the spec repo.</param>
/// <param name="reload">Load the workspace again and show what's there now; takes what to tell the user and whether
/// to open the guide next.</param>
public sealed partial class WelcomeViewModel(
    ITransport transport, TargetInfo target, string sourceDirectory, IUiDispatcher ui, Action<string> useFolder, Func<string?, bool, Task> reload) : ObservableObject
{
    private static readonly IReadOnlyList<WelcomeChoice> AllChoices =
    [
        new(WelcomeAction.Clone, "Clone my dotfiles repo",
            "Runs chezmoi init with your repo. It only clones: nothing in your home folder changes until you fix something.", "GitHub username or repo URL"),
        new(WelcomeAction.Draft, "Start a new repo from this machine",
            "Lists what's installed in a new repo: a Brewfile or WinGet configuration and a hermitcrab.yaml. Nothing is installed or committed.", null),
        new(WelcomeAction.UseFolder, "Use a folder that's already here",
            "A chezmoi source folder with a hermitcrab.yaml. It's saved as the Spec repo setting.", "Path to the folder"),
    ];

    public IReadOnlyList<WelcomeChoice> Choices => AllChoices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsField))]
    private WelcomeChoice? _selected = AllChoices[0];

    /// <summary>The text field, while <see cref="IsEditing"/>.</summary>
    [ObservableProperty]
    private string _field = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))]
    private bool _isEditing;

    /// <summary>What's running, or null when nothing is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle), nameof(ShowsHint))]
    private string? _step;

    /// <summary>Why the last attempt stopped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private string? _problem;

    public bool IsBusy => Step is not null;

    public bool IsIdle => Step is null;

    public bool ShowsField => Current.NeedsText;

    /// <summary>The hint shares its rows with what's running and what went wrong.</summary>
    public bool ShowsHint => IsIdle && Problem is null;

    public string Hint => IsEditing ? "↵ go · esc back" : "j/k choose · ↵ go";

    private WelcomeChoice Current => Selected ?? Choices[0];

    public void Move(int delta)
    {
        if (!IsEditing && !IsBusy)
        {
            var at = Math.Max(0, Choices.ToList().IndexOf(Current));
            Selected = Choices[Math.Clamp(at + delta, 0, Choices.Count - 1)];
            Problem = null;
        }
    }

    /// <summary><c>↵</c>: go, or open the text field first when this choice needs one.</summary>
    public async Task ActivateAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (Current.NeedsText && !IsEditing)
        {
            Field = "";
            Problem = null;
            IsEditing = true;
            return;
        }

        if (Current.NeedsText && Field.Trim().Length == 0)
        {
            Problem = $"{Current.Placeholder} first, then ↵.";
            return;
        }

        IsEditing = false;
        Problem = null;
        await GoAsync();
    }

    public void CancelEdit()
    {
        IsEditing = false;
        Problem = null;
    }

    private async Task GoAsync()
    {
        var action = Current.Action;
        var text = Field.Trim();
        try
        {
            switch (action)
            {
                case WelcomeAction.UseFolder:
                    useFolder(text.StartsWith('~') ? target.HomeDirectory.TrimEnd('/', '\\') + text[1..] : text);
                    await reload(null, false);
                    break;
                case WelcomeAction.Clone:
                    Step = $"Cloning {text}…";
                    await FinishAsync(await RepoSetup.CloneAsync(transport, target, sourceDirectory, text), guide: false);
                    break;
                default:
                    Step = "Starting…";
                    await FinishAsync(await RepoSetup.CreateFromMachineAsync(transport, target, sourceDirectory, s => ui.Post(() => Step = s)), guide: true);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem = ex.Message;
        }
        finally
        {
            Step = null;
        }
    }

    private async Task FinishAsync(SetupResult result, bool guide)
    {
        if (result.Ok)
        {
            await reload(result.Summary, guide);
        }
        else
        {
            Problem = result.Problem;
        }
    }
}
