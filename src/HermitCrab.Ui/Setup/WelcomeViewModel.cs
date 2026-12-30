using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

public sealed record WelcomeChoice(string Label, string Help, string Placeholder);

/// <summary>Choosing another source is read-only. Only a confirmed clone invokes Git.</summary>
public sealed partial class WelcomeViewModel(
    ITransport transport, string source, bool canClone, Func<string, Task> open) : ObservableObject
{
    private static readonly WelcomeChoice Folder = new("Use a folder",
        "Choose an empty folder or a repo with groups and profiles. Save a profile to remember this location.",
        "Absolute path or ~/folder");
    private static readonly WelcomeChoice Clone = new("Clone a profile repo",
        "Clone into the displayed folder. No setup or apply.", "HTTPS or SSH URL");

    public IReadOnlyList<WelcomeChoice> Choices { get; } = canClone ? [Folder, Clone] : [Folder];

    [ObservableProperty]
    private WelcomeChoice? _selected = Folder;

    private string? _pendingClone;
    public bool ConfirmingClone => _pendingClone is not null;

    [ObservableProperty]
    private string _field = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))]
    private bool _isEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle), nameof(ShowsHint))]
    private string? _step;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private string? _problem;

    public bool IsBusy => Step is not null;
    public bool IsIdle => !IsBusy;
    public bool ShowsHint => IsIdle && Problem is null;
    public string Hint => ConfirmingClone ? "y Clone here · Esc cancel"
        : IsEditing ? "↵ confirm · esc back" : "↑↓ choose · ↵ go · esc back";

    public void Move(int delta)
    {
        if (IsIdle && !IsEditing && !ConfirmingClone)
        {
            Selected = Choices[Math.Clamp(Choices.ToList().IndexOf(Selected ?? Folder) + delta, 0, Choices.Count - 1)];
            Problem = null;
        }
    }

    public void CancelEdit()
    {
        _pendingClone = null;
        Field = "";
        IsEditing = false;
        Problem = null;
        OnPropertyChanged(nameof(Hint));
    }

    public async Task ActivateAsync()
    {
        if (IsBusy || ConfirmingClone)
        {
            return;
        }

        Problem = null;
        if (!IsEditing)
        {
            Field = "";
            IsEditing = true;
            return;
        }

        var text = Field.Trim();
        if (text.Length == 0 || text.Any(char.IsControl))
        {
            Problem = "Enter a path or URL without control characters.";
            return;
        }

        if (Selected == Clone && Choices.Contains(Clone))
        {
            Field = "";
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "ssh") ||
                uri.Host.Length == 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.UserInfo.Length > 0 && (uri.Scheme == "https" || uri.UserInfo.Contains(':') || uri.UserInfo.Contains('%')))
            {
                Problem = "Use https://host/path or ssh://user@host/path. No credentials.";
                return;
            }

            _pendingClone = text;
            Field = $"Clone from {uri.Host}?";
            IsEditing = false;
            return;
        }

        Step = "Opening…";
        try
        {
            await open(text);
        }
        finally
        {
            Step = null;
        }
    }

    public async Task ConfirmCloneAsync()
    {
        if (IsBusy || _pendingClone is not { } url)
        {
            return;
        }

        _pendingClone = null;
        Field = "";
        Step = "Cloning…";
        try
        {
            await new ProfileEditor(ProfileEditor.Blank).VerifySourceAsync(transport, source, null);
            if (await transport.ListDirectoryAsync(source) is { Count: > 0 })
            {
                Problem = "Clone needs an empty folder without .git.";
                return;
            }

            var result = await transport.RunAsync(new CommandRequest("git", ["clone", "--", url, source])
            {
                Timeout = TimeSpan.FromMinutes(5),
                Environment = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" },
            });
            if (!result.Ok)
            {
                Problem = "Clone failed. Check Git, the URL and access.";
                return;
            }

            await open(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // Git and transport diagnostics can contain a URL or credentials.
            Problem = "Cannot clone. Check the destination and access.";
        }
        finally
        {
            Step = null;
            IsEditing = Problem is not null;
        }
    }
}
