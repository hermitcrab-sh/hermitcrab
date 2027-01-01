using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Library.Updates;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Log;
using HermitCrab.Tui.Views.Settings;
using HermitCrab.Tui.Views.Spec;
using HermitCrab.Tui.Views.Overlays;
using HermitCrab.Tui.Views.Pty;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>
/// The TUI's one window. It loads the workspace, builds the view models, checks on launch, and routes the keys.
///
/// <para><b>Keys.</b> Every key is caught here first (a tunnel handler), turned into a <see cref="KeyPress"/>
/// (<see cref="KeyTranslator"/>) and passed through <see cref="LeakedEscapeFilter"/>, which holds or drops what
/// may be a leaked escape sequence (docs/consolonia-findings.md, findings 2 and 3). Each key the filter releases
/// goes to whoever <see cref="ShellViewModel.OwnerOf"/> names: the shell's keys (commands, Tab and 1–5, Esc, ↵)
/// to <see cref="ShellViewModel.HandleKeyAsync"/>, and the rest (moving, scrolling, typing) back to the focused
/// control as a key or text event of our own (<see cref="Deliver"/>), j/k as ↓/↑. Nothing reaches a control
/// except through the filter, so a leaked <c>[1;2F</c> can't type into a text box any more than it can fix a
/// group.</para>
///
/// <para>Before the shell exists, <see cref="StartupView"/> shows loading, the welcome or the load error.</para>
/// </summary>
public sealed partial class ShellWindow : Window
{
    private readonly ITransport? _transport;
    private string? _source;
    private string? _sessionSource;
    private SourceDiscovery? _discovery;
    private bool _expectSpec;
    private bool? _composition;
    private string? _profile;
    private readonly Func<PreferencesService<HermitCrabPreferences>>? _loadPreferences;
    private PreferencesService<HermitCrabPreferences>? _prefs;
    private ProfilePreviewViewModel? _preview;
    private readonly DispatcherTimer _timer;
    private readonly LeakedEscapeFilter _escapes = new();
    private bool _delivering;
    private WorkspaceLoad? _failed;
    private WelcomeViewModel? _welcome;
    private GuideViewModel? _guide;
    private AddItemViewModel? _addItem;
    private SpecView? _specView;
    private LogView? _logView;
    private SettingsView? _settingsView;
    private CleanupView? _cleanupView;
    private GuideView? _guideView;
    private AddItemView? _addItemView;
    private string? _afterLoad;

    // An edit saved: the item to select once the repo is read again (a toolchain's id may have followed its version),
    // and check again.
    private string? _editedId;

    // What's next's step for another OS's packages is put aside once its review has been opened.
    private bool _counterpartsAside;
    private bool _guideAfterLoad;

    // The item the person just uninstalled in the plain terminal: the first status screen offers to take it out of the
    // spec too (TuiHost.OfferRemove). Once.
    private string? _offerRemove = TuiHost.OfferRemove;

    // The file the person just edited in the plain terminal: the first status screen opens the Spec view at it. Once.
    private string? _showSpec = TuiHost.ShowSpec;
    private ShellViewModel? _shell;
    private int _tick;

    /// <summary>A window with nothing loaded; <see cref="Present"/> gives it a shell (the tests do).</summary>
    public ShellWindow()
    {
        AvaloniaXamlLoader.Load(this);
        var startup = this.FindControl<StartupView>("Startup")!;
        startup.RetryRequested += (_, _) => Retry();
        startup.QuitRequested += (_, _) => Close();

        // Tunnel, so the window sees every key before any control could.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        // A paste, or anything typed very fast, arrives as one text input with no keys behind it, so a text box being
        // edited takes those as they come. Single characters come as keys too, and Deliver hands those on.
        AddHandler(TextInputEvent, (_, e) =>
        {
            // A paste goes to the terminal pane's command while it has the keys.
            if (!_delivering && e.Text is { Length: > 1 } pasted && Terminal is { WantsKeys: true } pane)
            {
                pane.Paste(pasted);
                e.Handled = true;
                return;
            }

            // On the Add screen a paste is untrusted text: no escape or control character of it is drawn, and a list of
            // names pasted into the package search opens the list with them.
            if (!_delivering && e.Text is { Length: > 1 } text && _addItem is { } form)
            {
                var clean = ToolText.Printable(text.Replace("\r\n", "\n").Replace('\r', '\n'));
                if (form.PasteIntoSearch(clean))
                {
                    e.Handled = true;
                    Redraw();
                    return;
                }

                e.Text = clean;
            }

            e.Handled |= !_delivering
                && !(e.Text is { Length: > 1 } && FocusManager?.GetFocusedElement() is TextBox { IsReadOnly: false });
        }, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => Redraw();

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => OnTimer());
        Opened += (_, _) =>
        {
            _timer.Start();
            if (_transport is not null)
            {
                _ = LoadAsync();
            }
            else
            {
                Redraw();
            }
        };
        Closed += (_, _) =>
        {
            _opening?.Cancel();
            _timer.Stop();
            Terminal?.Close();   // a command still running in the pane goes with the TUI
            _prefs?.FlushPending();
            _prefs?.Dispose();
        };
    }

    /// <param name="lead">What the status screen says first: how setting the machine up went, when the host started the
    /// TUI again afterwards.</param>
    public ShellWindow(ITransport transport, string? source, PreferencesService<HermitCrabPreferences> prefs, string? lead = null)
        : this(transport, source, () => prefs, lead)
    {
        _prefs = prefs;
    }

    internal ShellWindow(ITransport transport, string? source, Func<PreferencesService<HermitCrabPreferences>> loadPreferences, string? lead = null,
        SourceDiscovery? discovery = null)
        : this()
    {
        _transport = transport;
        _source = source;
        _discovery = discovery;
        _loadPreferences = loadPreferences;
        _afterLoad = lead;
    }

    /// <summary>The shell on screen, or null while loading.</summary>
    public ShellViewModel? Shell => _shell;

    /// <summary>Show the status screen for <paramref name="shell"/>.</summary>
    public void Present(ShellViewModel shell)
    {
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }

        _launchPending = false;
        _shell = shell;
        _failed = null;
        shell.PropertyChanged += OnShellChanged;
        shell.RunsInPane = !TerminalRoute.PaneTurnedOff;
        var width = Math.Max(20, (int)ClientSize.Width);
        var height = Math.Max(8, (int)ClientSize.Height);
        if (shell.Columns != width || shell.Rows != height)
        {
            shell.Resize(width, height);
        }

        this.FindControl<Grid>("Screen")!.DataContext = shell;
        Redraw();
        FollowFocus();
    }

    private void ShowWelcome(TargetInfo target, string directory, WelcomeMode mode, bool fresh = false)
    {
        _welcome = new WelcomeViewModel(_transport!, target, directory, new AvaloniaDispatcher(),
            folder =>
            {
                if (mode == WelcomeMode.Normal)
                {
                    _source = _sessionSource = null;
                    _prefs!.Current.Status.SpecRepo = folder;
                }
                else
                {
                    _source = _sessionSource = folder;
                }
            },
            (message, guide) =>
            {
                _afterLoad = message;
                _guideAfterLoad = guide;
                return LoadAsync();
            },
            signIn: repo => _ = RunGuardedAsync(() => Work.RunAsync(new HandoffRequest(GitHubSignIn: true, CloneAfterSignIn: repo), "Sign in to GitHub", "Signing in to GitHub")),
            setUpOnePassword: mode == WelcomeMode.AlternateOnly ? null : () => StartOnePassword(),
            lead: TuiHost.CloneRepo is null ? _afterLoad : null,
            resumeInit: StartOnePassword,
            startEmpty: fresh ? () =>
            {
                _source = directory;
                return LoadAsync();
            } : null,
            mode: mode);
        if (mode != WelcomeMode.AlternateOnly && TuiHost.CloneRepo is { } repo)
        {
            var welcome = _welcome;
            TuiHost.CloneRepo = null;
            var note = _afterLoad;
            _afterLoad = null;
            _ = RunGuardedAsync(() => welcome.ResumeCloneAsync(repo, note));
        }
    }

    private CancellationTokenSource? _opening;

    private bool _launchPending = true;
    private (StatusViewModel.CompositionHistory? History, IReadOnlyList<string>? AttemptedFix) _retry;

    private async Task LoadAsync(string? setupReview = null, string? fixReview = null,
        ReviewedFixResult? fixResult = null, bool added = false, IReadOnlyList<string>? attemptedFix = null)
    {
        var launch = _launchPending;
        var previousStatus = _shell?.Status;
        // Keep only check records and the IDs to invalidate if the editor itself fails to open.
        if (previousStatus is not null)
        {
            _retry = setupReview is null ? (previousStatus.CaptureHistory(), attemptedFix) : default;
        }
        var (history, attempted) = _retry;
        _opening?.Cancel();
        // A reload (a mark, an add, a leave-out) keeps the selection on the item it was on, when that's still there.
        var selected = _editedId ?? _shell?.Status.SelectedItem?.Id;
        var editedId = _editedId;
        _editedId = null;
        // What the package managers last said is installed: "not in setup" shows it until they've been asked again.
        var installed = _shell?.Status.InstalledScan;
        _failed = null;
        _welcome = null;
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }
        _shell = null;
        _preview = null;
        this.FindControl<ContentControl>("Preview")!.Content = null;
        CloseGuide();
        CloseAddItem();
        Redraw();
        WorkspaceLoad load;
        try
        {
            _prefs ??= _loadPreferences!();
            var target = await Workspace.DescribeForEditingAsync(_transport!);
            var initial = _discovery;
            _discovery = null;
            var (directory, discovery) = await SourceDiscovery.ResolveAsync(_transport!, _source, () =>
            {
                if (_prefs.LastLoadError is not null)
                {
                    _prefs.Load();
                    if (_prefs.LastLoadError is { } problem)
                    {
                        throw new IOException($"Cannot read the saved source. Repair or restore {_prefs.PreferencesPath} before retrying. {problem.Message}", problem);
                    }
                }
                return _prefs.Current.Status.SpecRepo;
            }, initial);
            if (directory is null)
            {
                throw new IOException(discovery?.Error ?? "Cannot determine the source.");
            }
            string? yaml;
            bool fresh;
            try
            {
                (yaml, fresh) = await ProfileEditor.InspectStartupAsync(_transport!, directory, target.Os, openEditor: true);
            }
            catch (InvalidOperationException ex) when (discovery is not null && _composition is null && !_expectSpec)
            {
                _failed = StartupContent.Unreadable(directory, ex);
                var missing = await ProfileEditor.MissingUnderLinkAsync(_transport!, directory, target.Os);
                ShowWelcome(target, directory, missing ? WelcomeMode.MissingUnderLink : WelcomeMode.AlternateOnly);
                Redraw();
                return;
            }
            var composition = fresh || yaml is not null && ProfileComposer.IsComposition(yaml);
            if (_composition is { } previous && previous != composition)
            {
                throw new IOException("The configuration format changed. Reopen the source to review it.");
            }
            if (_expectSpec && yaml is null)
            {
                throw new IOException($"{SpecLoader.FileName} disappeared. Restore the file before reloading.");
            }

            _expectSpec |= yaml is not null;
            if (composition)
            {
                if (launch && yaml is not null && !ProfileComposer.IsFlat(yaml))
                {
                    var assigned = await MachineAssignment.ReadSnapshotAsync(_transport!, directory, yaml);
                    _profile = assigned.Problem is null ? assigned.Profile : null;
                    launch = _profile is not null;
                }
                if (_profile is { } profile && yaml is not null &&
                    !ProfileComposer.Preview(yaml, null, target.Os).Profiles.ContainsKey(profile))
                {
                    _profile = null;
                    _afterLoad = $"Profile {Profiles.Printable(profile)} is no longer available. Showing the current preview.";
                }
                load = await Workspace.LoadForEditingAsync(_transport!, directory, yaml, _profile);
                if (discovery is null || !fresh)
                {
                    _source = directory;
                }
                if (load.Workspace is null && yaml is not null && !ProfileComposer.IsFlat(yaml) &&
                    await ProfilePreviewViewModel.TryOpenAsync(_transport!, directory) is { } diagnostics &&
                    diagnostics.Preview.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    _preview = diagnostics;
                    this.FindControl<ContentControl>("Preview")!.Content = new ProfilePreviewView { DataContext = diagnostics };
                    Redraw();
                    return;
                }
            }
            else
            {
                load = await Workspace.LoadAsync(_transport!, directory);
            }
        }
        catch (Exception ex)
        {
            // An I/O or permissions error reading the target. This runs unobserved (Opened, Retry), so without
            // this the loading screen would spin for good and r would have nothing to retry.
            load = StartupContent.Unreadable(_source ?? _prefs?.Current.Status.SpecRepo, ex);
            _failed = load;
            Redraw();
            return;
        }

        var prefs = _prefs.Current.Status;
        if (load.Workspace is not { } workspace ||
            (workspace.CompositionIsFresh ? _source is null : StartupContent.IsFirstRun(load)))
        {
            _failed = load;
            if (load.Workspace is { } empty && StartupContent.CanSetUp(load))
            {
                ShowWelcome(empty.Context.Target, empty.Context.SourceDirectory, WelcomeMode.Normal, empty.CompositionIsFresh);
            }

            Redraw();
            return;
        }

        _retry = default;
        _composition = workspace.CompositionYaml is not null;
        await workspace.SetDisabledBackendsAsync(prefs.DisabledBackends);
        var status = new StatusViewModel(workspace, new AvaloniaDispatcher(), TimeProvider.System,
            new StatusOptions(prefs.ConfirmFixAll, prefs.ShowOkExpanded, prefs.GroupBy, prefs.CommitTicks));
        if (!status.IsEditingComposition)
        {
            status.Detail.BrewIndex = BrewIndexWarmer.Shared;
            status.EnableNotInSetup(ct => InstalledScan.ScanAsync(workspace.Context, ct), installed);
        }
        foreach (var warning in status.LoadWarnings)
        {
            status.Log.Append(warning);
        }

        // What library updates said, and say from here on, in this status screen's Log.
        var ui = new AvaloniaDispatcher();
        LibraryUpdater.Shared?.Report(note => ui.Post(() => status.Log.Append(note)));

        if (status.LoadWarnings.Count > 0)
        {
            status.Message = $"{status.LoadWarnings.Count} warning(s) loading the spec repo; L shows them in the Log.";
        }

        var lead = _afterLoad;
        if (lead is not null)
        {
            status.Message = lead;
            _afterLoad = null;
        }

        var transport = _transport!;
        var actions = new RepoActions(workspace) { Library = RecipeLibrary };
        if (status.IsEditingComposition)
        {
            if (!launch && setupReview is null && fixReview is null && history is not null && _prefs.LastLoadError is null)
            {
                if (added && previousStatus is not null && status.Items.Where(i => previousStatus.Find(i.Id) is null).Take(2).ToArray() is [var newItem])
                {
                    selected = newItem.Id;
                }
                try
                {
                    await status.RestoreCompositionAsync(history, CancellationToken.None, attempted);
                    if (selected is not null && status.Find(selected) is { Result: null, CheckHint: { } hint })
                    {
                        lead = $"{lead} {hint}".TrimStart();
                    }
                }
                catch (Exception ex)
                {
                    status.Log.Append($"Checks paused · {ToolText.Clean(ex.Message)}");
                    lead = $"{lead} Checks paused · {ToolText.Line(ex.Message)}".TrimStart();
                }
            }
            PresentComposition(status, actions, selected, lead);
            // Returning from a selected fix (even a cancellation) must not launch a fleet check.
            if (launch)
            {
                attemptedFix = TuiHost.UnverifiedItems;
                fixReview = TuiHost.FixReview;
                fixResult = TuiHost.FixResult;
            }
            if ((launch || fixReview is not null || setupReview is not null) && _prefs.LastLoadError is null)
            {
                using var opening = new CancellationTokenSource();
                _opening = opening;
                try
                {
                    await status.OpenCompositionAsync(prefs.CheckOnLaunch, setupReview, opening.Token,
                        fixResult, fixReview, launch ? TuiHost.PreviousChecks : null, history, attemptedFix);
                    if (lead is not null)
                    {
                        status.Message = lead;
                    }
                }
                catch (OperationCanceledException) when (opening.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    status.Message = lead ?? $"Checks paused · {ToolText.Line(ex.Message)}";
                    status.Log.Append($"Checks paused · {ToolText.Clean(ex.Message)}");
                }
                finally
                {
                    if (_opening == opening)
                    {
                        _opening = null;
                    }
                }
            }
            return;
        }

        status.Detail.NewerFor = actions.Newer;
        ShellViewModel? created = null;
        var shell = created = new ShellViewModel(status, Close)
        {
            Settings = new SettingsViewModel(_prefs, status,
                ct => BackendProbe.ProbeAsync(transport, workspace.Context.Target, ct))
            {
                // What's installed only: no op command that asks 1Password for access runs until ↵ on its row.
                FindOnePassword = ct => OnePassword.FindAsync(transport, workspace.Context.Target, ct),
                OnePasswordUnsupported = OnePassword.Unsupported(workspace.Context.Target),
            },
            OpenGuide = () => OpenGuide(actions, null),
            OpenSave = () => OpenGuide(actions, null, save: true),
            LeaveOut = item => LeaveOutAsync(actions, item),
            OpenAddItem = () => OpenAddItem(actions),
            AddInstalled = package => OpenAddInstalled(actions, package),
            EditItem = item => EditAsync(actions, item),
            RemoveItem = item => RemoveAsync(actions, item),
            RemoveLinked = item => RemoveAsync(actions, item, withLinked: true),
            RemoveSetting = (item, fate) => RemoveAsync(actions, item, asked: fate),
            ReviewNewer = item => actions.ReviewNewerAsync(item),
            AcceptNewer = (item, to) => AcceptNewerAsync(actions, item, to),
            FindCounterpart = foreign => OpenCounterpart(actions, foreign),
            FindAllCounterparts = () => OpenAllCounterparts(actions),
            MarkNoCounterpart = (foreign, mark) => MarkNoCounterpartAsync(actions, foreign, mark),
            // An uninstall can ask for a password: it runs in the terminal pane, where the person answers it, and then
            // the screen offers to take the item out of the spec too (or, without the pane, in the plain terminal).
            Uninstall = plan => _ = RunGuardedAsync(() => Work.RunAsync(new HandoffRequest(Uninstall: plan, ConfirmedByPerson: true), $"Uninstall {plan.ItemId}", $"Uninstalling {plan.ItemId}")),
            // Undoing a setting goes the same way.
            PlanMachineSetting = (item, undo) => MachineSetting.PlanAsync(transport, workspace.Context.Target, item, undo),
            PlanUndo = item => SettingUndo.PlanAsync(transport, workspace.Context.Target, item),
            Undo = plan => _ = RunGuardedAsync(() => Work.RunAsync(new HandoffRequest(Undo: plan, ConfirmedByPerson: true), $"Undo {plan.ItemId}", $"Undoing {plan.ItemId}")),
            SetUpOnePassword = OnePassword.Supported(workspace.Context.Target) ? () => StartOnePassword() : null,
            // Installers ask for a password, so setting up runs in the terminal pane too.
            SetUpMachine = () => _ = RunGuardedAsync(() => Work.RunAsync(new HandoffRequest(SetupSource: workspace.Context.SourceDirectory), "Set up this machine", "Setting up this machine")),
            // The Enter menu's install or fix, with a terminal: an installer that needs a password runs rather than
            // being refused.
            FixWithTerminal = items =>
            {
                var install = items.All(i => i.Result?.State == ItemState.Missing);
                var ids = string.Join(", ", items.Select(i => i.Id));
                return Work.RunAsync(new HandoffRequest(Fix: new HandoffFix(workspace.Context.SourceDirectory, [.. items.Select(i => i.Id)])),
                    $"{(install ? "Install" : "Fix")} {ids}", $"{(install ? "Installing" : "Fixing")} {ids}");
            },
            // An editor in a terminal needs the terminal: the host opens it there, then starts the TUI again on the Spec
            // view at the file, which reads the spec again.
            EditFile = path =>
            {
                if (Editor.Find(Environment.GetEnvironmentVariable, workspace.Context.Target.Os,
                        command => Editor.OnPath(command, Environment.GetEnvironmentVariable("PATH"))) is not { } editor)
                {
                    return false;
                }

                HandOver(new HandoffRequest(Edit: new EditRequest(path, created!.Spec.SelectedPath ?? path, editor)));
                return true;
            },
            OfferMise = actions.OfferMiseAsync,
            // mise goes into the spec here; its installer runs in the plain terminal, as setting up does.
            InstallMise = offer => InstallMiseAsync(actions, workspace.Context.SourceDirectory, offer),
            // chezmoi's question answered again, as the welcome screen answers it; the items are fixed per load.
            SwitchProfile = profile => SwitchProfileAsync(transport, workspace, profile),
            PlanEnableProfiles = profile => actions.PlanEnableProfilesAsync(profile),
            EnableProfiles = plan => EnableProfilesAsync(actions, plan),
            PlanMoveShared = profile => actions.PlanMoveSharedPackagesAsync(profile),
            MoveShared = plan => ReloadOnSettingsAsync(() => actions.MoveSharedPackagesAsync(plan)),
        };
        shell.Settings!.AddProfile = profile => shell.CleanupBlocksReload() ? Task.CompletedTask : AddProfileAsync(actions, profile);
        shell.Settings.EnableProfiles = shell.AskEnableProfilesAsync;
        shell.Settings.MoveShared = shell.AskMoveSharedAsync;
        if (_prefs.LastLoadError is { } error)
        {
            status.Message = $"Settings changes won't be saved. Using defaults ({error.Message}).";
        }

        Present(shell);
        if (selected is not null && status.Find(selected) is { } same)
        {
            status.Select(same);
        }

        // Checking on launch checks it with the rest; otherwise the edited item alone. Nothing is installed.
        if (editedId is not null && !prefs.CheckOnLaunch && status.Find(editedId) is { } changed)
        {
            _ = RunGuardedAsync(() => status.CheckAsync([changed]));
        }

        if (_offerRemove is { } uninstalled)
        {
            _offerRemove = null;
            if (status.Find(uninstalled) is { } item)
            {
                status.Select(item);
                await RunGuardedAsync(() => shell.AskRemoveAsync(item, afterUninstall: true));
            }
        }

        if (_showSpec is { } edited)
        {
            _showSpec = null;
            await RunGuardedAsync(() => shell.ShowSpecAsync(edited));
        }

        _ = RunGuardedAsync(() => RefreshNextStepsAsync(shell, actions));
        ReopenSettings(shell);

        if (_guideAfterLoad)
        {
            _guideAfterLoad = false;
            OpenGuide(actions, lead);
        }
        else if (TuiHost.OpenSave)
        {
            // Back from signing in to GitHub, at the save step it was started from.
            TuiHost.OpenSave = false;
            OpenGuide(actions, lead, save: true);
        }

        // "Run all checks on launch" (Settings, S1), on by default; the screen shows the fleet file's last
        // results until each check comes back. Off, they stay until R.
        if (prefs.CheckOnLaunch)
        {
            await RunGuardedAsync(() => status.CheckAsync());   // asks for "not in setup" when it's done
        }
        else
        {
            _ = RunGuardedAsync(() => status.RefreshNotInSetupAsync());
        }
    }

    private void ReopenSettings(ShellViewModel shell)
    {
        if (TuiHost.OpenSettings)
        {
            TuiHost.OpenSettings = false;
            _ = RunGuardedAsync(() => shell.ShowViewAsync(ShellView.Settings));
        }
    }

    private GuideView EnsureGuideView()
    {
        if (_guideView is null)
        {
            _guideView = new GuideView();
            this.FindControl<ContentControl>("GuideHost")!.Content = _guideView;
        }

        return _guideView;
    }

    private AddItemView EnsureAddItemView()
    {
        if (_addItemView is null)
        {
            _addItemView = new AddItemView();
            this.FindControl<ContentControl>("AddItemHost")!.Content = _addItemView;
        }

        return _addItemView;
    }

    private void OpenGuide(RepoActions actions, string? lead, bool save = false)
    {
        // Signing in installs the GitHub CLI if it needs to and runs its sign-in, both with a terminal: in the pane.
        var guide = new GuideViewModel(actions, lead, (message, reload) => FinishGuide(actions, message, reload),
            signIn: () => _ = RunGuardedAsync(() => Work.RunAsync(new HandoffRequest(GitHubSignIn: true), "Sign in to GitHub", "Signing in to GitHub")));
        _guide = guide;
        EnsureGuideView().Show(guide);
        Redraw();
        _ = RunGuardedAsync(save ? guide.LoadSaveAsync : guide.LoadAsync);
    }

    private void CloseGuide()
    {
        _guide = null;
        _guideView?.Show(null);
    }

    /// <summary>A dotfile added means a new item, and the items are fixed per load; otherwise just back to the status
    /// screen, with What's next brought up to date.</summary>
    private void FinishGuide(RepoActions actions, string? message, bool reload)
    {
        if (reload)
        {
            _afterLoad = message;
            _ = LoadAsync();
            return;
        }

        CloseGuide();
        if (_shell is { } shell)
        {
            shell.Status.Message = message ?? shell.Status.Message;
            _ = RunGuardedAsync(() => RefreshNextStepsAsync(shell, actions));
        }

        Redraw();
        FollowFocus();
    }

    /// <summary>What's next, and how many of another OS's packages are left for the Enter menu's and E's count: worked
    /// out once, from the counterpart cache, for both.</summary>
    private async Task RefreshNextStepsAsync(ShellViewModel shell, RepoActions actions)
    {
        var left = await actions.CounterpartsLeftAsync();
        shell.CounterpartsLeft = left;
        shell.NextSteps = await WhatsNext.LoadAsync(actions, counterpartsLeft: _counterpartsAside ? 0 : left);
    }

    /// <summary>The list is fixed per load, so a package taken out of the repo means loading it again.</summary>
    private async Task LeaveOutAsync(RepoActions actions, CatalogItem item)
    {
        var result = await actions.LeaveOutAsync([item]);
        if (result.Ok)
        {
            _afterLoad = result.Summary;
            await LoadAsync();
        }
        else if (_shell is { } shell)
        {
            shell.Status.Message = result.Problem;
        }
    }

    private async Task InstallMiseAsync(RepoActions actions, string source, MiseOffer offer)
    {
        if (!offer.InSpec && await actions.AddMiseAsync() is { Ok: false } added)
        {
            _shell!.Status.Message = $"Can't install mise: {added.Problem}";
            return;
        }

        await Work.RunAsync(new HandoffRequest(MiseInstallSource: source), "Install mise", "Installing mise");
    }

    /// <summary>The list is fixed per load, so an item taken out of the spec means loading it again.</summary>
    private async Task RemoveAsync(RepoActions actions, CatalogItem item, bool withLinked = false, SettingScriptFate? asked = null)
    {
        var result = asked is null ? await actions.RemoveAsync(item, withLinked) : await actions.RemoveAsync(item, asked);
        if (result.Ok)
        {
            _afterLoad = result.Summary;
            await LoadAsync();
        }
        else if (_shell is { } shell)
        {
            shell.Status.Message = result.Problem;
        }
    }

    private async Task AcceptNewerAsync(RepoActions actions, CatalogItem item, Engine.Library.LibraryRef to)
    {
        var result = await actions.AcceptNewerAsync(item, to);
        if (result.Ok)
        {
            _afterLoad = result.Summary;
            await LoadAsync();
        }
        else if (_shell is { } shell)
        {
            shell.Status.Message = result.Problem;
        }
    }

    /// <summary>A new profile means new Brewfile.&lt;profile&gt; files and items, and the items are fixed per load. Back to
    /// the status screen, where what the profile has and this machine doesn't shows as missing; nothing is installed.</summary>
    private async Task SwitchProfileAsync(ITransport transport, Workspace workspace, string profile)
    {
        var result = await RepoSetup.ChooseProfileAsync(transport, workspace.Context.Target, workspace.Context.SourceDirectory, profile);
        if (result.Ok)
        {
            _afterLoad = $"This machine is the {profile} profile now. Nothing was installed: what it adds shows as missing.";
            await LoadAsync();
        }
        else if (_shell is { } shell)
        {
            shell.Status.Message = result.Problem;
        }
    }

    /// <summary>The repo's profiles are read per load: loading it again offers the new one, back on Settings.</summary>
    private Task AddProfileAsync(RepoActions actions, string profile) => ReloadOnSettingsAsync(() => actions.AddProfileAsync(profile));

    /// <summary>Profiles are read per load: loading again shows the profile row, Add a profile and the Spec view's p, back
    /// on Settings. Nothing is installed.</summary>
    private Task EnableProfilesAsync(RepoActions actions, EnableProfilesPlan plan) => ReloadOnSettingsAsync(() => actions.EnableProfilesAsync(plan));

    /// <summary>Run a change to the repo's profiles and, when it worked, load the repo again and open Settings with its
    /// summary; otherwise say why.</summary>
    private async Task ReloadOnSettingsAsync(Func<Task<SetupResult>> change)
    {
        var result = await change();
        if (result.Ok)
        {
            _afterLoad = result.Summary;
            TuiHost.OpenSettings = true;
            await LoadAsync();
        }
        else if (_shell is { } shell)
        {
            shell.Status.Message = result.Problem;
        }
    }

    internal LibraryFile? RecipeLibrary { get; init; }
    internal Func<PackageSearch>? PackageSearchFactory { get; init; }

    private void OpenAddItem(RepoActions actions) =>
        ShowAddItem(new AddItemViewModel(actions, FinishAddItem, PackageSearchFactory));

    /// <summary>"Add to the setup" on a package that's installed but not in it: the Add screen at that package, as if
    /// picked from its search, offering the other OS's package as an add does.</summary>
    private void OpenAddInstalled(RepoActions actions, InstalledPackage package)
    {
        var form = new AddItemViewModel(actions, FinishAddItem) { Log = _shell is { } shell ? shell.Status.Log.Append : null };
        ShowAddItem(form);
        _ = RunGuardedAsync(() => form.AddInstalledAsync(package));
    }

    /// <summary>The Add form filled in with what <paramref name="item"/> has, to edit it; or why it isn't edited here,
    /// offering the file to open instead.</summary>
    private async Task EditAsync(RepoActions actions, CatalogItem item)
    {
        if (actions.IsComposition && item.Kind == ItemKind.Toolchain)
        {
            ShowAddItem(AddItemViewModel.ForProfileToolchain(actions, item, FinishEdit));
            return;
        }

        var editor = await actions.BeginEditAsync(item);
        if (editor.Refusal is { } why)
        {
            _shell?.EditRefused(why, editor.OpenInstead);
            Redraw();
            return;
        }

        ShowAddItem(AddItemViewModel.ForEdit(actions, editor, FinishEdit));
    }

    /// <summary>An edit saved means the repo is read again, on the same item, which is checked again; one that wrote
    /// nothing just closes and says so.</summary>
    private void FinishEdit(ItemEdited? edited)
    {
        if (edited is { Wrote: true })
        {
            _expectSpec = true;
            _afterLoad = edited.Message;
            _editedId = edited.Id;
            _ = LoadAsync();
            return;
        }

        CloseAddItem();
        if (edited is not null && _shell is { } shell)
        {
            shell.Status.Message = edited.Message;
        }

        Redraw();
        FollowFocus();
    }

    /// <summary>The Add screen, looking for this OS's package for <paramref name="foreign"/>: it shows at once, saying it's
    /// looking, and the form or the search follows.</summary>
    private void OpenCounterpart(RepoActions actions, ForeignPackage foreign)
    {
        var form = new AddItemViewModel(actions, FinishAddItem) { Log = _shell is { } shell ? shell.Status.Log.Append : null };
        ShowAddItem(form);
        _ = RunGuardedAsync(() => form.FindCounterpartAsync(foreign));
    }

    /// <summary>The Add screen's review of every one of the repo's packages for another OS. Once it's been opened, What's
    /// next stops offering it until HermitCrab starts again; E and the Enter menu still open it.</summary>
    private void OpenAllCounterparts(RepoActions actions)
    {
        _counterpartsAside = true;
        if (_shell is { NextSteps: { } steps } shell)
        {
            shell.NextSteps = steps.Where(s => s.Key != "E").ToList() is { Count: > 0 } rest ? rest : null;
        }

        var form = new AddItemViewModel(actions, FinishAddItem) { Log = _shell is { } host ? host.Status.Log.Append : null };
        ShowAddItem(form);
        _ = RunGuardedAsync(form.FindAllCounterpartsAsync);
    }

    /// <summary>A mark is the item's os list in hermitcrab.yaml, which the items are read from per load.</summary>
    private async Task MarkNoCounterpartAsync(RepoActions actions, ForeignPackage foreign, bool mark)
    {
        var result = mark ? await actions.MarkNoCounterpartAsync([foreign]) : await actions.UnmarkAsync(foreign);
        if (result.Ok)
        {
            _afterLoad = result.Summary;
            await LoadAsync();
        }
        else if (_shell is { } shell)
        {
            shell.Status.Message = result.Problem;
        }
    }

    /// <summary>Show <paramref name="form"/> in place of the status screen; its keys come through <see cref="AddItemKey"/>.
    /// The tests open one this way, to send it keys as a person would.</summary>
    internal void ShowAddItem(AddItemViewModel form)
    {
        _addItem = form;
        EnsureAddItemView().Show(_addItem);
        Redraw();
    }

    private void CloseAddItem()
    {
        _addItem = null;
        _addItemView?.Show(null);
    }

    /// <summary>An item added means a new item on the status screen, and the items are fixed per load.</summary>
    private void FinishAddItem(string? message)
    {
        if (message is not null)
        {
            _expectSpec |= _shell?.Status.IsEditingComposition == true;
            _afterLoad = message;
            _ = LoadAsync(added: true);
            return;
        }

        CloseAddItem();
        Redraw();
        FollowFocus();
    }

    partial void ConfigureProfileEditor(ProfilePreviewViewModel preview);
    partial void OpenProfileTasks(ITransport transport, string source, string profile, ref bool opened);
    partial void OpenProfileSetup(ITransport transport, string source, string profile, ref bool opened);
    partial void HandleProfileSetupKey(KeyEventArgs e);

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_delivering)
        {
            return;   // a key Deliver is handing to the focused control
        }

        if (this.FindControl<ContentControl>("Preview")!.Content is ProfileChecklistView)
        {
            return;
        }
        if (_preview is not null)
        {
            HandleProfileSetupKey(e);
            if (e.Handled || this.FindControl<ContentControl>("Preview")!.Content is not ProfilePreviewView)
            {
                return;
            }
        }

        // Handled, so Consolonia doesn't also raise it as text input; Deliver does that when it should.
        e.Handled = true;
        // The terminal pane's command gets every key raw, before the translator and the leaked-escape filter: Alt, the
        // function keys and Esc reach it at once, and nothing typed (a password, a shell's `[a-z]`) is held back or
        // dropped as a leaked sequence; one that reaches the command instead is only text it can show.
        if (Terminal is { WantsKeys: true } pane)
        {
            pane.Key(e.Key, e.KeyModifiers, e.KeySymbol);
            return;
        }

        if (KeyTranslator.Translate(e.Key, e.KeyModifiers, e.KeySymbol) is { } key)
        {
            foreach (var press in _escapes.Accept(key, Environment.TickCount64))
            {
                Dispatch(press);
            }
        }
    }

    /// <summary>Run any command in the terminal pane, which has every key until it's closed. Only the tests do this
    /// directly; the TUI runs its requests through <see cref="Work"/>.</summary>
    internal Task RunInPaneAsync(string title, string app, IReadOnlyList<string> args) =>
        RunGuardedAsync(() => Terminal!.RunAsync(title, app, args, _ => AfterPane()));

    /// <summary>The terminal pane. Looked up by name: this window loads its XAML with AvaloniaXamlLoader, which doesn't set
    /// the generated fields.</summary>
    private TerminalPane? Terminal => this.FindControl<TerminalPane>("TerminalPane");

    private TerminalWork? _work;

    private void StartOnePassword(string? source = null, string? profile = null) =>
        _ = RunGuardedAsync(() => Work.RunAsync(new HandoffRequest(OnePasswordSetup: true,
            ResumeInitSource: source, ResumeProfile: profile), "Set up 1Password"));

    /// <summary>Runs what needs a terminal: in the pane, or handed over to the host.</summary>
    internal TerminalWork Work => _work ??= new TerminalWork(Terminal!, HandOver,
        (request, start, code) => RunGuardedAsync(() => FinishedAsync(request, start, code)),
        (text, tone) => _shell?.Status.Say(text, tone));

    /// <summary>Close the TUI so the host runs <paramref name="request"/> in the plain terminal and starts the TUI again.</summary>
    internal void HandOver(HandoffRequest request)
    {
        TuiHost.Request(request with { SessionSource = request.SessionSource ?? _sessionSource });
        Close();
    }

    private void AfterPane()
    {
        Redraw();
        FollowFocus();
    }

    /// <summary>The person closed the pane after <paramref name="request"/> ran: carry on as the TUI does after a handoff.
    /// A fix checks its items again and says how it went; the rest load the spec again, with what the host would have
    /// started the TUI with (what to say first, the item to offer removing from the spec, opening Settings).</summary>
    private async Task FinishedAsync(HandoffRequest request, TuiStart? start, int? code)
    {
        AfterPane();
        // What the command came back with; it left no result only when it stopped first. Never the pane's own "done"
        // or "failed" line, which was about the pane.
        var lead = start is null
            ? code is null ? "It was stopped before it finished." : $"It stopped with exit code {code} before saying how it went."
            : start.Lead ?? "Done.";
        if (request.Fix is { Review: null } fix && _shell is { } shell)
        {
            shell.Status.Message = lead;
            var items = shell.Status.Items.Where(i => fix.Items.Contains(i.Id)).ToList();
            await RunGuardedAsync(() => shell.Status.CheckAsync(items));
            return;
        }

        _afterLoad = lead;
        _offerRemove = start?.OfferRemove;
        _showSpec = start?.ShowSpec;
        if (start?.OpenSettings == true)
        {
            TuiHost.OpenSettings = true;
        }

        if (start?.OpenSave == true)
        {
            TuiHost.OpenSave = true;
        }

        TuiHost.CloneRepo = start?.CloneRepo;

        var result = start?.FixResult;
        await LoadAsync(request.SetupReview, request.Fix?.Review,
            result is not null && request.Fix is { Items: [var id], Review: not null } && result.Id == id ? result : null,
            attemptedFix: start?.FixDeclined == true ? null : request.Fix?.Items);
    }

    private void Dispatch(KeyPress key)
    {
        if (_preview is { } preview)
        {
            if (preview.Busy)
            {
                return;
            }

            if (key.Key == KeyName.Escape && (preview.Converting ||
                !preview.Editing && preview.PanelTitle is null && !preview.InDetails &&
                preview.View == ShellView.Spec && preview.Section == SpecSection.Profiles))
            {
                if (_shell is null)
                {
                    _ = LoadAsync();
                    return;
                }
                _preview = null;
                this.FindControl<ContentControl>("Preview")!.Content = null;
                Redraw();
                FollowFocus();
            }
            else if (preview.CanOpenPanel && !key.Ctrl && key.Char is 't' or 'a' &&
                preview.Preview.SelectedProfile is { } profile)
            {
                var opened = false;
                if (key.Char == 't')
                {
                    OpenProfileTasks(_transport!, _source!, profile, ref opened);
                }
                else
                {
                    OpenProfileSetup(_transport!, _source!, profile, ref opened);
                }

                if (!opened)
                {
                    preview.Notice = "This machine panel is unavailable.";
                }
            }
            else if (key is { Ctrl: false, Char: 'q' } && !preview.Editing && !preview.Typing || key is { Ctrl: true, Char: 'c' })
            {
                Close();
            }
            else if (!key.Ctrl && !preview.HandleKey(key))
            {
                Deliver(key);
            }

            return;
        }

        if (Terminal is { WantsKeys: true })
        {
            return;   // a key the escape filter held back before the pane opened: the pane takes its keys raw
        }

        if (_guide is { } guide)
        {
            GuideKey(guide, key);
            return;
        }

        if (_addItem is { } addItem)
        {
            AddItemKey(addItem, key);
            return;
        }

        if (_shell is { } shell)
        {
            if (shell.OwnerOf(key) == KeyOwner.Control && Deliver(key))
            {
                return;
            }

            var work = shell.HandleKeyAsync(key);
            Redraw();
            if (!work.IsCompletedSuccessfully)
            {
                _ = RunGuardedAsync(() => work);
            }

            return;
        }

        if (_welcome is { } welcome)
        {
            WelcomeKey(welcome, key);
            return;
        }

        // Before the status screen: the load error and welcome screens take r (or ↵, Try again being the default
        // button) and q.
        if (key.Char == 'q' || key is { Ctrl: true, Char: 'c' })
        {
            Close();
        }
        else if (key.Char == 'r' || key.Key == KeyName.Enter)
        {
            Retry();
        }
    }

    /// <summary>The welcome's keys: ↑↓ and j/k choose, ↵ goes (through the text field when there is one), esc
    /// leaves the field or a clone's profiles, and everything else typed while the field is open goes into it.</summary>
    private void WelcomeKey(WelcomeViewModel welcome, KeyPress key)
    {
        if (key is { Ctrl: true, Char: 'c' })
        {
            Close();
        }
        else if (welcome.IsBusy)
        {
            return;
        }
        else if (key.Key == KeyName.Enter)
        {
            _ = RunGuardedAsync(welcome.ActivateAsync);
        }
        else if (key.Key == KeyName.Tab && welcome.CanSignIn)
        {
            welcome.SignIn();
        }
        else if (welcome.IsEditing)
        {
            if (key.Key == KeyName.Escape)
            {
                welcome.CancelEdit();
            }
            else
            {
                Deliver(key);
            }
        }
        else if (key.Key == KeyName.Escape && welcome.IsChoosingProfile)
        {
            welcome.CancelEdit();
        }
        else if (key.Char == 'j' || key.Key == KeyName.Down)
        {
            welcome.Move(1);
        }
        else if (key.Char == 'k' || key.Key == KeyName.Up)
        {
            welcome.Move(-1);
        }
        else if (key.Char == 'q')
        {
            Close();
        }
        else if (key.Char == 'r')
        {
            Retry();
        }
    }

    /// <summary>The guide's keys: ↵ does the step on screen, esc skips it, and tab swaps creating a GitHub repo for
    /// pasting a URL. While it's asking for either the rest is typing; otherwise j/k and ↑↓ move, space ticks.</summary>
    private void GuideKey(GuideViewModel guide, KeyPress key)
    {
        if (key is { Ctrl: true, Char: 'c' })
        {
            Close();
        }
        else if (guide.IsBusy)
        {
            return;
        }
        else if (key.Key == KeyName.Enter)
        {
            _ = RunGuardedAsync(guide.ActivateAsync);
        }
        else if (key.Key == KeyName.Escape)
        {
            _ = RunGuardedAsync(guide.SkipAsync);
        }
        else if (key.Key == KeyName.Tab)
        {
            guide.SwitchRemoteKind();
        }
        else if (guide.ShowsField)
        {
            Deliver(key);
        }
        else if (key.Char == 'j' || key.Key == KeyName.Down)
        {
            guide.Move(1);
        }
        else if (key.Char == 'k' || key.Key == KeyName.Up)
        {
            guide.Move(-1);
        }
        else if (key.Key is KeyName.PageDown or KeyName.PageUp)
        {
            guide.Move(key.Key == KeyName.PageDown ? 10 : -10);
        }
        else if (key.Char == ' ')
        {
            guide.Toggle();
        }
        else if (key.Char == 'q')
        {
            Close();
        }
    }

    /// <summary>The Add item screen's keys: ↵ adds, esc cancels, tab and ↑↓ move through the form. On a row of choices
    /// (the kinds, a toolchain's runtime or installer, a package's For) ←→ and h/l choose and j/k move, and on a tick
    /// (fnm's default, a package's other-OS pair) space and ←→ turn it on or off; in a field the rest is typing. / opens
    /// the settings library, or for a package the package search, and in the Stage box the stages.</summary>
    private void AddItemKey(AddItemViewModel form, KeyPress key)
    {
        if (key is { Ctrl: true, Char: 'c' })
        {
            Close();
        }
        else if (form.IsBusy)
        {
            return;
        }
        else if (form.List is { } list)
        {
            PackageListKey(list, key);
        }
        else if (form.WindowsPicker is { } picker)
        {
            WindowsSettingsKey(picker, key);
        }
        else if (form.IsBrowsing)
        {
            BrowseKey(form, key);
        }
        else if (form.IsSearchingPackages)
        {
            PackageSearchKey(form, key);
        }
        else if (form.IsPickingStage)
        {
            StageKey(form, key);
        }
        else if (form.IsShowingRecipe)
        {
            RecipeKey(form, key);
        }
        else if (key.Key == KeyName.Enter)
        {
            _ = RunGuardedAsync(form.AddAsync);
        }
        else if (key.Key == KeyName.Escape)
        {
            form.Cancel();
        }
        else if (key.Key == KeyName.Tab)
        {
            form.Move(key.Shift ? -1 : 1);
        }
        else if (key.Key == KeyName.Down)
        {
            form.Move(1);
        }
        else if (key.Key == KeyName.Up)
        {
            form.Move(-1);
        }
        else if (key.Char == '/' && form.Focus == AddItemField.Stage)
        {
            form.PickStage();   // before the typing: no stage has a slash
        }
        else if (form.IsTyping)
        {
            Deliver(key);
        }
        else if (key.Char == ' ' && form.Focus is AddItemField.FnmDefault or AddItemField.Pair or AddItemField.Recipe or AddItemField.NoneHere)
        {
            form.MoveChoice(1);
        }
        else if (key.Char == 'i' && form.Focus == AddItemField.Recipe)
        {
            form.ShowRecipe();
        }
        else if (key.Char == '/' && form.IsPackage && form.Focus is AddItemField.Kind or AddItemField.Package)
        {
            form.SearchPackages();
        }
        else if (key.Char == '+' && form.IsPackage && form.Focus is AddItemField.Kind or AddItemField.Package)
        {
            form.OpenList();
        }
        else if (key.Char == 'w' && form.ShowsMachineSetting)
        {
            form.WriteYourOwn();
        }
        else if (key.Char == '/' && form.Focus is AddItemField.Kind or AddItemField.Library or AddItemField.SettingChoice)
        {
            form.Browse();
        }
        else if (form.UsesSettingPicker && form.ShowsMachineSetting && key.Key is KeyName.PageDown or KeyName.PageUp)
        {
            _addItemView?.ScrollSettingDetails(key.Key == KeyName.PageDown ? 1 : -1);
        }
        else if (key.Char == 'j')
        {
            form.Move(1);
        }
        else if (key.Char == 'k')
        {
            form.Move(-1);
        }
        else if (key.Char == 'h' || key.Key == KeyName.Left)
        {
            form.MoveChoice(-1);
        }
        else if (key.Char == 'l' || key.Key == KeyName.Right)
        {
            form.MoveChoice(1);
        }
    }

    // What a recipe runs, in place of the form: it scrolls, and esc or i goes back.
    private void RecipeKey(AddItemViewModel form, KeyPress key)
    {
        var move = key.Key switch
        {
            KeyName.Up => -1, KeyName.Down => 1, KeyName.PageUp => -8, KeyName.PageDown => 8, _ => key.Char switch { 'k' => -1, 'j' => 1, _ => 0 },
        };
        if (key.Key == KeyName.Escape || key.Char == 'i')
        {
            form.CloseRecipe();
        }
        else if (move != 0)
        {
            _addItemView?.ScrollRecipe(move);
        }
    }

    private void WindowsSettingsKey(WindowsSettingsPicker picker, KeyPress key)
    {
        var move = key.Key switch
        {
            KeyName.Up => -1, KeyName.Down => 1, KeyName.PageUp => -8, KeyName.PageDown => 8, _ => 0,
        };
        if (key.Key == KeyName.Escape)
        {
            picker.Back();
        }
        else if (picker.ShowsNotes)
        {
            if (key.Key == KeyName.Enter)
            {
                picker.Customize();
            }
            else if (move != 0)
            {
                _addItemView?.ScrollSettingNotes(move);
            }
        }
        else if (move != 0)
        {
            picker.Move(move);
        }
        else if (picker.IsReview)
        {
            if (key.Char is 'y' or 'Y')
            {
                _ = RunGuardedAsync(picker.ConfirmAsync);
            }
        }
        else if (key.Key == KeyName.Tab)
        {
            picker.Focus = (PickerFocus)(((int)picker.Focus + (key.Shift ? 2 : 1)) % 3);
        }
        else if (key.Key == KeyName.Enter)
        {
            if (picker.CategoriesFocused)
            {
                picker.Focus = PickerFocus.Settings;
            }
            else
            {
                picker.Single();
            }
        }
        else if (picker.SearchFocused)
        {
            Deliver(key);
        }
        else if (key.Char == '/')
        {
            picker.Focus = PickerFocus.Search;
        }
        else if (key.Char == 'p')
        {
            picker.Preview();
        }
        else if (key.Char == 'r')
        {
            picker.Review();
        }
        else if (key.Char == ' ' && !picker.CategoriesFocused && picker.Selected is { } row)
        {
            row.IsChecked = !row.IsChecked;
        }
        else if (key.Key is KeyName.Left or KeyName.Right)
        {
            var delta = key.Key == KeyName.Left ? -1 : 1;
            if (picker.CategoriesFocused)
            {
                picker.MoveSection(delta);
            }
            else
            {
                picker.Choose(delta);
            }
        }
    }

    /// <summary>The settings library's keys: ↑↓ and PgUp/PgDn move, ↵ fills in the form, esc goes back to it, and the rest
    /// is the search.</summary>
    private void BrowseKey(AddItemViewModel form, KeyPress key)
    {
        switch (key.Key)
        {
            case KeyName.Enter:
                form.UseSelected();
                break;
            case KeyName.Escape:
                form.CloseBrowser();
                break;
            case KeyName.Down:
                form.MoveMatch(1);
                break;
            case KeyName.Up:
                form.MoveMatch(-1);
                break;
            case KeyName.PageDown:
                form.MoveMatch(10);
                break;
            case KeyName.PageUp:
                form.MoveMatch(-10);
                break;
            default:
                Deliver(key);
                break;
        }
    }

    /// <summary>The stage picker's keys: ↑↓, j/k and PgUp/PgDn move, ↵ puts the stage on the form and esc goes back to it.</summary>
    private static void StageKey(AddItemViewModel form, KeyPress key)
    {
        switch (key)
        {
            case { Key: KeyName.Enter }:
                form.UseStage();
                break;
            case { Key: KeyName.Escape }:
                form.CloseStages();
                break;
            case { Key: KeyName.Down } or { Char: 'j' }:
                form.MoveStage(1);
                break;
            case { Key: KeyName.Up } or { Char: 'k' }:
                form.MoveStage(-1);
                break;
            case { Key: KeyName.PageDown }:
                form.MoveStage(10);
                break;
            case { Key: KeyName.PageUp }:
                form.MoveStage(-10);
                break;
        }
    }

    /// <summary>
    /// The list of packages' keys. In its text, everything is typing and ↵ a new line, so a list pasted as keys (a
    /// terminal without bracketed paste) arrives whole; ⇥ searches for the names, esc goes back to the form. In the
    /// review, ↑↓ and j/k move, ↵ chooses a match, e edits a name, x or space skips it, p adds a row's other-OS pair too
    /// (P every pair shown), ←→ and h/l choose who they're for, a adds the ready ones, and esc stops the searches, then
    /// goes back to the text. Choosing and editing a name
    /// take ↵ and esc for themselves.
    /// </summary>
    private void PackageListKey(PackageListViewModel list, KeyPress key)
    {
        if (list.IsBusy)
        {
            return;
        }

        if (list.IsEditing)
        {
            switch (key.Key)
            {
                case KeyName.Tab:
                    _ = RunGuardedAsync(list.FindAsync);
                    break;
                case KeyName.Escape:
                    list.Back();
                    break;
                case KeyName.Enter:
                    Type("\n");
                    break;
                default:
                    Deliver(key);
                    break;
            }
        }
        else if (list.IsRenaming)
        {
            switch (key.Key)
            {
                case KeyName.Enter:
                    _ = RunGuardedAsync(list.RenameDoneAsync);
                    break;
                case KeyName.Escape:
                    list.CancelRename();
                    break;
                default:
                    Deliver(key);
                    break;
            }
        }
        else if (key.Key == KeyName.Enter)
        {
            if (list.IsChoosing)
            {
                list.UseChoice();
            }
            else
            {
                _ = RunGuardedAsync(list.ChooseAsync);
            }
        }
        else if (key.Key == KeyName.Escape)
        {
            if (list.IsChoosing)
            {
                list.CloseChoices();
            }
            else
            {
                list.Back();
            }
        }
        else if (key.Char == 'j' || key.Key == KeyName.Down)
        {
            list.Move(1);
        }
        else if (key.Char == 'k' || key.Key == KeyName.Up)
        {
            list.Move(-1);
        }
        else if (key.Key is KeyName.PageDown or KeyName.PageUp)
        {
            list.Move(key.Key == KeyName.PageDown ? 10 : -10);
        }
        else if (list.IsChoosing)
        {
            if (key is { Ctrl: true, Char: 'o' })
            {
                _ = RunGuardedAsync(list.OpenChoicePageAsync);
            }
        }
        else if (key.Char == 'h' || key.Key == KeyName.Left)
        {
            list.MoveDestination(-1);
        }
        else if (key.Char == 'l' || key.Key == KeyName.Right)
        {
            list.MoveDestination(1);
        }
        else if (key.Char is 'x' or ' ')
        {
            list.ToggleSkip();
        }
        else if (key.Char == 'e')
        {
            list.Rename();
        }
        else if (key.Char == 'p')
        {
            list.TogglePair();
        }
        else if (key.Char == 'P')
        {
            list.ToggleAllPairs();
        }
        else if (key.Char == 'n')
        {
            list.ToggleMark();
        }
        else if (key.Char == 'N')
        {
            list.MarkAllNotFound();
        }
        else if (key.Char == 'r')
        {
            _ = RunGuardedAsync(list.LookAgainAsync);
        }
        else if (key.Char == 'a')
        {
            _ = RunGuardedAsync(list.AddAsync);
        }
    }

    /// <summary>Type <paramref name="text"/> into the focused text box, as a key would.</summary>
    private void Type(string text)
    {
        if (FocusManager?.GetFocusedElement() is TextBox { IsReadOnly: false, IsEffectivelyVisible: true } box)
        {
            _delivering = true;
            try
            {
                box.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = text });
            }
            finally
            {
                _delivering = false;
            }
        }
    }

    /// <summary>The package search's keys: ↑↓ and PgUp/PgDn move through the results, ↵ puts the highlighted one on the
    /// form, esc goes back to it, and the rest is the query.</summary>
    private void PackageSearchKey(AddItemViewModel form, KeyPress key)
    {
        switch (key.Key)
        {
            case KeyName.Enter:
                _ = RunGuardedAsync(form.UseResultAsync);
                break;
            case KeyName.Escape:
                form.CloseSearch();
                break;
            case KeyName.Down:
                form.MoveResult(1);
                break;
            case KeyName.Up:
                form.MoveResult(-1);
                break;
            case KeyName.PageDown:
                form.MoveResult(10);
                break;
            case KeyName.PageUp:
                form.MoveResult(-10);
                break;
            default:
                // ⇥, the page key, and typing (which takes the keys back to the query box) are the form's to decide.
                if (form.SearchKey(key) is { } work)
                {
                    _ = RunGuardedAsync(() => work);
                }
                else
                {
                    Deliver(key);
                }

                break;
        }
    }

    private void Retry()
    {
        if (_failed is not null)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Hand <paramref name="key"/> to the focused control, as Consolonia would have: a typed character
    /// as text input into a text box, a named key as a key event (j and k as ↓ and ↑, h and l as ← and →, for the
    /// lists and the tree; g and G as Home and End, for the Log). False when nothing has focus or the key means nothing to it, and the shell has it.</summary>
    private bool Deliver(KeyPress key)
    {
        // While a line is open its text box has the typing, even before it has taken focus (`:` then `h` in one
        // burst). Otherwise the focused control, unless it was hidden since it took focus (the line just closed).
        // The same goes for an overlay's text box (the palette's query), and for the control an overlay focuses.
        var line = _shell is { } shell
            ? this.FindControl<CommandRow>("CommandRow")!.BoxFor(shell.Overlay) ?? Overlays?.BoxFor(shell.Overlay) ?? Overlays?.FocusTargetFor(shell.Overlay)
            : null;
        if ((line ?? FocusManager?.GetFocusedElement()) is not Control { IsEffectivelyVisible: true } target)
        {
            return false;
        }

        var typing = target as TextBox ?? target.FindAncestorOfType<TextBox>();
        RoutedEventArgs? args = (key, typing) switch
        {
            ({ Char: { } c }, not null) => new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = c.ToString() },
            ({ Char: 'j' }, null) => KeyEvent(Key.Down),
            ({ Char: 'k' }, null) => KeyEvent(Key.Up),
            ({ Char: 'h' }, null) => KeyEvent(Key.Left),
            ({ Char: 'l' }, null) => KeyEvent(Key.Right),
            ({ Char: 'g' }, null) => KeyEvent(Key.Home),
            ({ Char: 'G' }, null) => KeyEvent(Key.End),
            ({ Char: null }, _) when ControlKey(key.Key) is { } named => KeyEvent(named, key.Shift),
            _ => null,
        };
        if (args is null)
        {
            return false;
        }

        _delivering = true;
        try
        {
            (typing ?? target).RaiseEvent(args);
        }
        finally
        {
            _delivering = false;
        }

        return true;
    }

    private OverlayLayer? Overlays => this.FindDescendantOfType<OverlayLayer>();

    private static KeyEventArgs KeyEvent(Key key, bool shift = false) =>
        new() { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = shift ? KeyModifiers.Shift : KeyModifiers.None };

    private static Key? ControlKey(KeyName key) => key switch
    {
        KeyName.Up => Key.Up,
        KeyName.Down => Key.Down,
        KeyName.Left => Key.Left,
        KeyName.Right => Key.Right,
        KeyName.PageUp => Key.PageUp,
        KeyName.PageDown => Key.PageDown,
        KeyName.Home => Key.Home,
        KeyName.End => Key.End,
        KeyName.Backspace => Key.Back,
        _ => null,
    };

    /// <summary>Keyboard focus follows the view model: the open line's text box, else the focused pane.</summary>
    private void FollowFocus()
    {
        if (_shell is not { } shell)
        {
            return;
        }

        if ((this.FindControl<CommandRow>("CommandRow")!.BoxFor(shell.Overlay) ?? Overlays?.FocusTargetFor(shell.Overlay)) is { } box)
        {
            // Now, and again once its binding has made it visible (this handler can run before the binding's).
            box.Focus();
            Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Loaded);
        }
        else
        {
            // Each screen puts focus in its own control when it's the one showing.
            this.FindDescendantOfType<WideStatusView>()?.Follow();
            this.FindDescendantOfType<SettingsView>()?.Follow();
            this.FindDescendantOfType<LogView>()?.Follow();
            this.FindDescendantOfType<SpecView>()?.Follow();
        }
    }

    private async Task RunGuardedAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            if (_shell is { } shell)
            {
                shell.Status.Message = $"Failed: {ex.Message}";
                shell.Status.Log.Append($"error: {ex}");
            }
        }

        Redraw();
    }

    /// <summary>Release any key held by <see cref="LeakedEscapeFilter"/> without waiting for its window and timer.</summary>
    internal void FlushHeldKeys()
    {
        foreach (var press in _escapes.Flush(Environment.TickCount64 + LeakedEscapeFilter.WindowMilliseconds + 1))
        {
            Dispatch(press);
        }
    }

    private void OnTimer()
    {
        foreach (var press in _escapes.Flush(Environment.TickCount64))
        {
            Dispatch(press);
        }

        BusySpinner.Shared.Advance();
        if (++_tick % 10 == 0)
        {
            _shell?.Status.RefreshClock();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.View) or nameof(ShellViewModel.Layout) or nameof(ShellViewModel.Board) or nameof(ShellViewModel.Overlay))
        {
            Redraw();
            FollowFocus();
        }
    }

    private void SyncActiveView(ShellView view)
    {
        var views = this.FindControl<Panel>("Views")!;
        if (view == ShellView.Spec && _specView is null)
        {
            _specView = new SpecView();
            views.Children.Add(_specView);
        }
        else if (view == ShellView.Log && _logView is null)
        {
            _logView = new LogView();
            views.Children.Add(_logView);
        }
        else if (view == ShellView.Settings && _settingsView is null)
        {
            _settingsView = new SettingsView();
            views.Children.Add(_settingsView);
        }
        else if (view == ShellView.Cleanup && _cleanupView is null)
        {
            _cleanupView = new CleanupView();
            views.Children.Add(_cleanupView);
        }

        if (_specView is not null)
        {
            _specView.IsVisible = view == ShellView.Spec;
        }

        if (_logView is not null)
        {
            _logView.IsVisible = view == ShellView.Log;
        }

        if (_settingsView is not null)
        {
            _settingsView.IsVisible = view == ShellView.Settings;
        }

        if (_cleanupView is not null)
        {
            _cleanupView.IsVisible = view == ShellView.Cleanup;
        }
    }

    private void Redraw()
    {
        var width = Math.Max(20, (int)ClientSize.Width);
        var height = Math.Max(8, (int)ClientSize.Height);
        var screen = this.FindControl<Grid>("Screen")!;
        var previewHost = this.FindControl<ContentControl>("Preview")!;
        previewHost.IsVisible = previewHost.Content is not null;
        if (previewHost.IsVisible)
        {
            screen.IsVisible = false;
            this.FindControl<StartupView>("Startup")!.IsVisible = false;
            _preview?.Resize(width, height);
            return;
        }

        this.FindControl<ContentControl>("GuideHost")!.IsVisible = _guide is not null;
        this.FindControl<ContentControl>("AddItemHost")!.IsVisible = _addItem is not null;
        if (_shell is { } shell)
        {
            if (shell.Columns != width || shell.Rows != height)
            {
                shell.Resize(width, height);
            }

            SyncActiveView(shell.View);
            this.FindControl<StartupView>("Startup")!.IsVisible = false;
            screen.IsVisible = _guide is null && _addItem is null;
            return;
        }

        screen.IsVisible = false;
        var startup = this.FindControl<StartupView>("Startup")!;
        startup.IsVisible = true;
        if (_failed is { } failed)
        {
            startup.ShowFailed(failed, _welcome);
        }
        else
        {
            startup.ShowLoading(_source);
        }
    }
}
