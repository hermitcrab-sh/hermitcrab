using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Setup;

/// <summary>The guide's pages, in order.</summary>
public enum GuidePage
{
    Packages,
    Dotfiles,
    Save,
    Done,
}

/// <summary>Where the Save page has got to.</summary>
public enum SaveStage
{
    Commit,
    GitHub,
    Remote,
    Push,
}

/// <summary>A dotfile the guide offers. Unticked until the user says otherwise: adding it copies it as it stands.</summary>
public sealed partial class GuideDotfile(string path) : ObservableObject
{
    public string Path { get; } = path;

    public string Label => $"~/{Path}";

    [ObservableProperty]
    private bool _isTicked;
}

/// <summary>A package the draft put in the repo. Ticked: a draft lists everything installed, and unticking is how
/// one stays on this machine only.</summary>
public sealed partial class GuidePackage(CatalogItem item) : ObservableObject
{
    public CatalogItem Item { get; } = item;

    public string Label => Item.Native?.Subtype is "brew" or "cask" or "mas" ? $"{Item.Native.Subtype} {Item.Id}" : Item.Id;

    [ObservableProperty]
    private bool _isTicked = true;
}

/// <summary>
/// Walks a new user through what comes after a repo exists: after a draft, untick the packages only this machine
/// should have; pick the dotfiles to keep; commit, say where to push, and push. Each step waits for the user: <c>↵</c> does the one on screen, <c>esc</c> skips it, and nothing leaves the
/// machine except on the push's own <c>↵</c>.
/// </summary>
/// <param name="lead">What just happened, shown on the first page.</param>
/// <param name="finish">The guide is over; takes what to tell the user and whether what's managed has changed.</param>
public sealed partial class GuideViewModel(RepoActions actions, string? lead, Action<string?, bool> finish) : ObservableObject
{
    public string Warning { get; } = "chezmoi add copies a file as it stands. A token or password in it ends up in your repo, and on your remote once you push. Leave those files out.";

    // chezmoi init <username> looks for github.com/<username>/dotfiles.
    private const string DefaultRepoName = "dotfiles";

    private readonly List<string> _done = [];
    private bool _reload;
    private GuidePage _firstPage;
    private bool _withPackages;

    public ObservableCollection<GuidePackage> Packages { get; } = [];

    public ObservableCollection<GuideDotfile> Dotfiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Intro), nameof(Hint), nameof(Lead), nameof(ShowsDotfiles), nameof(ShowsPackages), nameof(ShowsField))]
    private GuidePage _page;

    [ObservableProperty]
    private GuidePackage? _selectedPackage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Intro), nameof(Hint), nameof(ShowsField), nameof(FieldPlaceholder))]
    private SaveStage _stage;

    [ObservableProperty]
    private GuideDotfile? _selected;

    /// <summary>What's being typed: the name for a new GitHub repo, or a remote URL.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Intro))]
    private string _field = "";

    /// <summary>What's running, or null when nothing is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(ShowsHint))]
    private string? _working;

    /// <summary>Why the last step stopped, in the tool's words.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private string? _problem;

    private RepoState _state = new(false, 0, null);
    private GitHubAccount _github = new(false, null);
    private string? _pushedTo;
    private bool _createdPrivate;

    public bool IsBusy => Working is not null;

    public bool ShowsHint => !IsBusy && Problem is null;

    public bool ShowsDotfiles => Page == GuidePage.Dotfiles;

    public bool ShowsPackages => Page == GuidePage.Packages;

    public string? Lead => Page == _firstPage ? lead : null;

    public bool ShowsField => Page == GuidePage.Save && Stage is SaveStage.GitHub or SaveStage.Remote;

    public string FieldPlaceholder => Stage == SaveStage.GitHub ? DefaultRepoName : "git@github.com:you/dotfiles.git";

    private int Steps => _withPackages ? 3 : 2;

    private int Offset => _withPackages ? 1 : 0;

    public string Title => Page switch
    {
        GuidePage.Packages => $"Step 1 of {Steps} · Your packages",
        GuidePage.Dotfiles => $"Step {1 + Offset} of {Steps} · Your dotfiles",
        GuidePage.Save => $"Step {2 + Offset} of {Steps} · Save this repo",
        _ => _pushedTo is not null ? "You're set up" : "That's all for now",
    };

    public string Intro => Page switch
    {
        GuidePage.Packages => "Everything installed here is in your repo now, so every machine you set it up on gets it too. Untick anything only this machine should have; it stays installed here.",
        GuidePage.Dotfiles => "These are on this machine and chezmoi isn't looking after them yet. Tick the ones you want in your repo.",
        GuidePage.Save => Stage switch
        {
            SaveStage.Commit => $"Your repo has {_state.Changed} changed file(s), and they're only on this machine. Commit them to keep them.",
            SaveStage.GitHub => $"Committed. To use it on another machine, it needs to live somewhere. HermitCrab can create github.com/{_github.Login}/{Field.Trim()} as a private repo and push to it. Change the name below if you like.",
            SaveStage.Remote => "Committed. To use it on another machine, push it somewhere. Make an empty repo on GitHub or elsewhere, then paste its URL here."
                + (_github is { Installed: true, Login: null } ? " Or run gh auth login in a terminal and press g on the status screen to come back, and HermitCrab can create it on GitHub for you." : ""),
            _ => $"Ready to send your commits to {_state.Remote}.",
        },
        _ => _pushedTo is not null
            ? $"Your repo is at {_pushedTo}. On your next machine, run HermitCrab, choose Clone my dotfiles repo, and give it that URL."
                + (_createdPrivate ? " It's private, so sign in to GitHub there first (gh auth login)." : "")
            : "Nothing was pushed. Press g on the status screen whenever you want to come back to this.",
    };

    public string Hint => Page switch
    {
        GuidePage.Packages => LeftOut.Count == 0
            ? "j/k move · ␣ untick · ↵ keep them all · esc skip"
            : $"j/k move · ␣ untick · ↵ leave out {LeftOut.Count} · esc skip",
        GuidePage.Dotfiles => Ticked.Count == 0
            ? "j/k move · ␣ tick · ↵ continue without any · esc skip"
            : $"j/k move · ␣ tick · ↵ add {Ticked.Count} file(s) · esc skip",
        GuidePage.Save => Stage switch
        {
            SaveStage.Commit => "↵ commit · esc not now",
            SaveStage.GitHub => "↵ create and push · tab paste a URL instead · esc not now",
            SaveStage.Remote when _github.Login is not null => "↵ push to this URL · tab create on GitHub instead · esc not now",
            SaveStage.Remote => "↵ push to this URL · esc not now",
            _ => "↵ push · esc not now",
        },
        _ => "↵ go to the status screen",
    };

    private List<GuideDotfile> Ticked => [.. Dotfiles.Where(d => d.IsTicked)];

    private List<GuidePackage> LeftOut => [.. Packages.Where(p => !p.IsTicked)];

    /// <summary>Find what's left to do and open the first page with something on it. The packages page only comes
    /// straight after a draft (<paramref name="lead"/>), the one time every package went in without being asked.</summary>
    public async Task LoadAsync()
    {
        if (lead is not null)
        {
            foreach (var item in actions.ListedPackages)
            {
                var package = new GuidePackage(item);
                package.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Hint));
                Packages.Add(package);
            }
        }

        _withPackages = Packages.Count > 0;
        SelectedPackage = Packages.FirstOrDefault();
        foreach (var file in await actions.FindDotfilesAsync())
        {
            var dotfile = new GuideDotfile(file);
            dotfile.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Hint));
            Dotfiles.Add(dotfile);
        }

        Selected = Dotfiles.FirstOrDefault();
        if (_withPackages)
        {
            Page = GuidePage.Packages;
            OnPropertyChanged(nameof(Title));
        }
        else
        {
            await OpenDotfilesAsync();
        }

        _firstPage = Page;
        OnPropertyChanged(nameof(Lead));
    }

    /// <summary>Open straight at the save step (<c>s</c> on the status screen): commit, then create or push to a remote.</summary>
    public async Task LoadSaveAsync()
    {
        await OpenSaveAsync();
        _firstPage = Page;
        OnPropertyChanged(nameof(Lead));
    }

    public void Move(int delta)
    {
        if (IsBusy)
        {
            return;
        }

        if (ShowsPackages && Packages.Count > 0)
        {
            var at = SelectedPackage is null ? 0 : Packages.IndexOf(SelectedPackage);
            SelectedPackage = Packages[Math.Clamp(at + delta, 0, Packages.Count - 1)];
        }
        else if (ShowsDotfiles && Dotfiles.Count > 0)
        {
            var at = Selected is null ? 0 : Dotfiles.IndexOf(Selected);
            Selected = Dotfiles[Math.Clamp(at + delta, 0, Dotfiles.Count - 1)];
        }
    }

    public void Toggle()
    {
        if (IsBusy)
        {
            return;
        }

        if (ShowsPackages && SelectedPackage is { } package)
        {
            package.IsTicked = !package.IsTicked;
        }
        else if (ShowsDotfiles && Selected is { } dotfile)
        {
            dotfile.IsTicked = !dotfile.IsTicked;
        }
    }

    /// <summary><c>tab</c>: between creating a repo on GitHub and pasting a URL.</summary>
    public void SwitchRemoteKind()
    {
        if (!IsBusy && _github.Login is not null && ShowsField)
        {
            Problem = null;
            UseStage(Stage == SaveStage.GitHub ? SaveStage.Remote : SaveStage.GitHub);
        }
    }

    /// <summary><c>↵</c>: do what's on screen.</summary>
    public async Task ActivateAsync()
    {
        if (IsBusy)
        {
            return;
        }

        Problem = null;
        switch (Page)
        {
            case GuidePage.Packages:
                await LeaveOutAsync();
                break;
            case GuidePage.Dotfiles:
                await AddDotfilesAsync();
                break;
            case GuidePage.Save when Stage == SaveStage.Commit:
                await CommitAsync();
                break;
            case GuidePage.Save when Stage == SaveStage.GitHub:
                await CreateOnGitHubAsync();
                break;
            case GuidePage.Save:
                await PushAsync();
                break;
            default:
                Finish();
                break;
        }
    }

    /// <summary><c>esc</c>: skip this step.</summary>
    public async Task SkipAsync()
    {
        if (IsBusy)
        {
            return;
        }

        Problem = null;
        switch (Page)
        {
            case GuidePage.Packages:
                await OpenDotfilesAsync();
                break;
            case GuidePage.Dotfiles:
                await OpenSaveAsync();
                break;
            case GuidePage.Save:
                Page = GuidePage.Done;
                break;
            default:
                Finish();
                break;
        }
    }

    private void Finish() => finish(_done.Count == 0 ? null : string.Join(" ", _done), _reload);

    private async Task LeaveOutAsync()
    {
        var leftOut = LeftOut;
        if (leftOut.Count > 0)
        {
            var result = await RunAsync("Taking them out of the repo…", () => actions.LeaveOutAsync([.. leftOut.Select(p => p.Item)]));
            if (!result.Ok)
            {
                Problem = result.Problem;
                return;
            }

            _reload = true;
            _done.Add(result.Summary!);
        }

        await OpenDotfilesAsync();
    }

    private async Task OpenDotfilesAsync()
    {
        if (Dotfiles.Count == 0)
        {
            await OpenSaveAsync();
            return;
        }

        Page = GuidePage.Dotfiles;
    }

    private async Task AddDotfilesAsync()
    {
        var ticked = Ticked;
        if (ticked.Count > 0)
        {
            var result = await RunAsync("Adding your dotfiles…", () => actions.AddDotfilesAsync([.. ticked.Select(d => d.Path)]));
            if (!result.Ok)
            {
                Problem = result.Problem;
                return;
            }

            _reload = true;
            _done.Add(result.Summary!);
        }

        await OpenSaveAsync();
    }

    private async Task OpenSaveAsync()
    {
        _state = await actions.StateAsync();
        if (_state.Remote is null)
        {
            _github = await RunAsync("Checking GitHub…", () => actions.GitHubAccountAsync());
        }

        UseStage(_state.Changed > 0 ? SaveStage.Commit : WhereToPush());
        Page = GuidePage.Save;
        OnPropertyChanged(nameof(Intro));
    }

    private async Task CommitAsync()
    {
        var result = await RunAsync("Committing…", () => actions.CommitAsync("Save my spec repo"));
        if (!result.Ok)
        {
            Problem = result.Problem;
            return;
        }

        _done.Add("Committed.");
        _state = await actions.StateAsync();
        UseStage(WhereToPush());
        OnPropertyChanged(nameof(Intro));
    }

    private async Task PushAsync()
    {
        if (Stage == SaveStage.Remote && Field.Trim().Length == 0)
        {
            Problem = "Paste a URL first, or esc to do this later.";
            return;
        }

        var result = await RunAsync("Pushing…", () => actions.PushAsync(Field));
        if (!result.Ok)
        {
            Problem = result.Problem;
            return;
        }

        _pushedTo = _state.Remote ?? Field.Trim();
        _done.Add($"Pushed to {_pushedTo}.");
        Page = GuidePage.Done;
    }

    private async Task CreateOnGitHubAsync()
    {
        var name = Field.Trim();
        var result = await RunAsync("Creating the repo on GitHub…", () => actions.CreateGitHubRepoAsync(name));
        if (!result.Ok)
        {
            Problem = result.Problem;
            return;
        }

        _pushedTo = $"https://github.com/{_github.Login}/{name}";
        _createdPrivate = true;
        _done.Add(result.Summary!);
        Page = GuidePage.Done;
    }

    private SaveStage WhereToPush() =>
        _state.Remote is not null ? SaveStage.Push : _github.Login is not null ? SaveStage.GitHub : SaveStage.Remote;

    private void UseStage(SaveStage stage)
    {
        Field = stage == SaveStage.GitHub ? DefaultRepoName : "";
        Stage = stage;
    }

    private async Task<T> RunAsync<T>(string working, Func<Task<T>> step)
    {
        Working = working;
        try
        {
            return await step();
        }
        finally
        {
            Working = null;
        }
    }
}
