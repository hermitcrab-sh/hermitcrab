using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class CompositionShellTests
{
    private const string Spec = "/repo/hermitcrab.yaml";

    internal static PreferencesService<HermitCrabPreferences> Preferences(string? folder = null, bool? check = null)
    {
        var prefs = new PreferencesService<HermitCrabPreferences>(
            folder ?? Path.Combine(Path.GetTempPath(), $"hc-unused-{Guid.NewGuid():N}"),
            HermitCrabPreferences.JsonResolver, watch: false);
        prefs.OpenExisting();
        if (check.HasValue)
        {
            prefs.Current.Status.CheckOnLaunch = check.Value;
        }
        return prefs;
    }

    private static ShellWindow Window(FakeTransport fake, bool check = true, LibraryFile? library = null) => new(fake, "/repo", Preferences(check: check))
    {
        RecipeLibrary = library,
        PackageSearchFactory = () => new PackageSearch([new Packages()], []),
    };

    private sealed class Packages : IPackageSource
    {
        public string Name => "Homebrew";
        public TimeSpan Timeout => TimeSpan.FromSeconds(10);
        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(Name, SearchOutcome.Answered,
                query == "tailscale"
                    ? [new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"), "Tailscale")]
                    : [new PackageHit(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep")]));
    }

    private static Task Type(string keys) => XamlHost.Ui(() =>
    {
        foreach (var key in keys)
        {
            XamlHost.Console.Type(key);
        }
    });

    private static FakeTransport Backends() => new FakeTransport()
        .Expect("/opt/homebrew/bin/chezmoi", ["--version"], Results.Ok("chezmoi version v2.73.3"))
        .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

    private static async Task SelectSpecRepo(XamlHost.OpenWindow window)
    {
        await window.WaitFor("[x]chezmoi");
        var distance = await XamlHost.Ui(() =>
        {
            var settings = ((ShellWindow)window.Window).Shell!.Settings!;
            return settings.Rows.TakeWhile(row => row.Label != "Spec repo").Count() - settings.SelectedIndex;
        });
        await Type(new string('j', distance));
        await window.WaitFor("┌─ Spec repo ─");
    }

    private static Task Enter() => XamlHost.Ui(() => XamlHost.Console.Press(Key.Enter, '\r'));
    private static Task Escape() => XamlHost.Ui(() => XamlHost.Console.Press(Key.Escape, '\u001b'));

    private static Task WaitForShell(XamlHost.OpenWindow window, Func<ShellViewModel, bool> matches, string what) =>
        window.WaitFor(_ => XamlHost.Ui(() => ((ShellWindow)window.Window).Shell is { } shell && matches(shell)).Result, what);

    internal static async Task<XamlHost.OpenWindow> OpenAdvanced(Func<ShellWindow> create,
        ushort columns = XamlHost.Columns, ushort rows = XamlHost.Rows)
    {
        var window = await XamlHost.Open(create, columns, rows);
        try
        {
            bool Advanced() => window.Window.FindControl<ContentControl>("Preview")!.IsVisible;
            await window.WaitFor(_ => XamlHost.Ui(() => ((ShellWindow)window.Window).Shell is not null || Advanced()).Result,
                "the shell or composition diagnostics");
            if (!await XamlHost.Ui(Advanced))
            {
                await Type("]P");
                await window.WaitFor(_ => XamlHost.Ui(Advanced).Result, "profile editor in Spec");
            }
            return window;
        }
        catch
        {
            await window.DisposeAsync();
            throw;
        }
    }

    private static async Task AddManual(XamlHost.OpenWindow window, string id)
    {
        await window.WaitFor("Add a package");
        await Type("lllll");
        await window.WaitFor("(•) Manual");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => XamlHost.Ui(() =>
            TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is TextBox).Result, "manual id field");
        await Type(id);
        await Enter();
        await WaitForShell(window, shell => shell.Status.Find("manual." + id) is not null, "manual step after reload");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Implicit_discovery_is_consumed_once_and_failure_waits_for_retry(bool failed)
    {
        var fake = new FakeTransport().Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo"));
        var result = failed ? new SourceDiscovery(null, "Lookup failed") : new SourceDiscovery("/repo", null);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, null, () => Preferences(), discovery: result));
        if (failed)
        {
            await window.WaitFor("Lookup failed");
            fake.Calls.Should().BeEmpty();
            fake.Files.Should().BeEmpty();
            await Type("r");
        }
        await window.WaitFor("Start empty");
        fake.Calls.Should().HaveCount(failed ? 1 : 0);
        fake.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Preferences_that_break_after_preflight_cannot_redirect_shell_retry_to_another_repository()
    {
        var folder = Directory.CreateTempSubdirectory("hc-pref-retry-");
        try
        {
            var path = Path.Combine(folder.FullName, "preferences.json");
            File.WriteAllText(path, "{");
            var fake = new FakeTransport().WithFile(Spec, "apps: [vscode]\n");
            await using var window = await XamlHost.Open(() => new ShellWindow(fake, null,
                () => Preferences(folder.FullName), discovery: new SourceDiscovery("/other", null)));
            await window.WaitFor("Cannot read the saved source");
            File.Delete(path);
            await Type("r");
            (await window.Settled()).Find("Repair or restore").Should().NotBeNull();
            File.WriteAllText(path, """{"status":{"specRepo":"/repo"}}""");
            await Type("r");
            await WaitForShell(window, s => s.Status.Find("apps.vscode") is not null, "saved source after repair");
            fake.Calls.Should().BeEmpty();
            fake.Files.Should().ContainSingle();
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [TestMethod]
    public async Task Explicit_source_keeps_broken_preferences_and_never_claims_a_save()
    {
        var folder = Directory.CreateTempSubdirectory("hc-broken-prefs-");
        try
        {
            var path = Path.Combine(folder.FullName, "preferences.json");
            File.WriteAllText(path, "{");
            var fake = Backends().WithFile(Spec, "apps: []");
            await using (var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Preferences(folder.FullName))))
            {
                await WaitForShell(window, s => s.Status.IsFlat, "flat status");
                await Type(",");
                await window.WaitFor("changes won't be saved");
                await SelectSpecRepo(window);
                await Enter();
                await XamlHost.Ui(() => window.Console.Paste("/another"));
                await Enter();
                await WaitForShell(window, s => s.Status.Message?.StartsWith("Spec repo not saved", StringComparison.Ordinal) == true,
                    "unsaved source warning");
            }
            File.ReadAllText(path).Should().Be("{");
            fake.Calls.Should().OnlyContain(c => c.Arguments.SequenceEqual(new[] { "--version" }));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Only_a_missing_default_under_a_directory_link_offers_setup_and_the_alternate_folder_is_session_only(bool missing)
    {
        var linked = Path.GetFullPath("/linked");
        var destination = Path.Combine(linked, "new");
        var typed = missing ? "./dotfiles" : Path.GetFullPath("/repo");
        var folder = Path.GetFullPath(typed);
        var spec = Path.Combine(folder, SpecLoader.FileName);
        var fake = new FakeTransport().WithLink(linked).WithFolder(linked).WithFile(spec, "apps: [vscode]")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok(destination));
        if (OperatingSystem.IsWindows())
        {
            fake.Target = fake.Target with { Os = TargetOs.Windows };
        }
        if (!missing)
        {
            fake.WithFolder(Path.Combine(destination, ".git"));
        }
        var prefs = Preferences();
        await using (var window = await XamlHost.Open(() => new ShellWindow(fake, null, prefs)))
        {
            var screen = await window.WaitFor("Use a different folder");
            screen.Find("Start empty").Should().BeNull();
            if (missing)
            {
                screen.Find("Welcome to HermitCrab").Should().NotBeNull();
                screen.Find("Clone my dotfiles repo").Should().NotBeNull();
                screen.Find("Start a new repo").Should().NotBeNull();
                screen.Find("Draft from this machine or clone a populated legacy repo here").Should().NotBeNull();
                screen.Find("folder without links").Should().NotBeNull();
                await Type("jj");
            }
            else
            {
                screen.Find("Clone my dotfiles repo").Should().BeNull();
                screen.Find("Start a new repo").Should().BeNull();
            }
            await Enter();
            await window.WaitFor("esc back");
            await XamlHost.Ui(() => window.Console.Paste(typed));
            await Enter();
            await WaitForShell(window, s => s.Status.Find("apps.vscode") is not null, "alternate source in the shell");
            await XamlHost.Ui(() => ((ShellWindow)window.Window).HandOver(new HandoffRequest(SetupSource: folder)));
            TuiHost.Requested!.SessionSource.Should().Be(folder);
            TuiHost.Requested.IsOne.Should().BeTrue("the host must accept the chosen path");
            prefs.Current.Status.SpecRepo.Should().BeNull();
        }
        File.Exists(prefs.PreferencesPath).Should().BeFalse();
        fake.Files.Keys.Should().Equal(spec);
        fake.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("source-path");
    }

    [TestMethod]
    public async Task Start_empty_shows_missing_prerequisites_only_on_opening_settings_and_i_keeps_the_source()
    {
        var source = Path.GetFullPath("/repo");
        var fake = Backends().Expect(c => c.Arguments.Contains("source-path"), Results.Ok(source));
        if (OperatingSystem.IsWindows())
        {
            fake.Target = fake.Target with { Os = TargetOs.Windows };
        }
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, null, Preferences()));
        await window.WaitFor("Start empty");
        await Enter();
        await WaitForShell(window, s => s.Status.Workspace.CompositionIsFresh, "empty editor");
        fake.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("source-path");
        await Type(",");
        var screen = await window.WaitFor("[x]mise");
        screen.Find("not found").Should().NotBeNull();
        screen.Find("NAME").Should().NotBeNull();
        screen.Find("i review prerequisites").Should().BeNull();
        await Type("kkkk");
        if (!OperatingSystem.IsWindows())
        {
            await window.WaitFor("┌─ chezmoi ─");
            await Type("j");
        }
        await window.WaitFor("i review prerequisites");
        await Type("j");
        await window.WaitFor(s => s.Find("i review prerequisites") is null, "hint gone on an unsupported row");
        await Type("k");
        await window.WaitFor("i review prerequisites");
        await Type("i");
        (await XamlHost.Ui(() => TuiHost.Requested)).Should().Be(new HandoffRequest(PrerequisitesOnly: true, SessionSource: source));
        fake.Files.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("apps: [vscode] # keep\n")]
    [DataRow("profiles: {work: {apps: [vscode]}}\n")]
    [DataRow("groups: {common: {apps: [vscode]}}\nprofiles: {work: {includes: [common]}}\n")]
    public async Task Saved_compositions_probe_once_in_settings_and_toggle_without_checking_or_writing_yaml(string yaml)
    {
        var folder = Directory.CreateTempSubdirectory("hc-backends-");
        try
        {
            var fake = Backends().WithFile(Spec, yaml);
            var prefs = Preferences(folder.FullName, check: false);
            await using (var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", prefs)))
            {
                await window.WaitFor("apps.vscode");
                fake.Calls.Should().BeEmpty();
                await Type(",");
                var screen = await window.WaitFor("[x]chezmoi");
                screen.Find("2.73.3").Should().NotBeNull();
                screen.Find("/opt/homebrew/bin/chezmoi").Should().NotBeNull();
                screen.Find("not used on macOS").Should().NotBeNull();
                screen.Find("[x]brew").Should().NotBeNull();
                screen.Find("[x]mise").Should().NotBeNull();
                fake.Calls.Should().OnlyContain(c => c.Arguments.SequenceEqual(new[] { "--version" }));
                var probes = fake.Calls.Count;
                await Type("k");
                var mise = await window.WaitFor("┌─ mise ─");
                mise.Find("i install").Should().BeNull();
                await Type("kk");
                await window.WaitFor("i review prerequisites");
                await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
                await window.WaitFor("[ ]brew");
                var shell = ((ShellWindow)window.Window).Shell!;
                await shell.Settings!.BackendsApplied;
                shell.Status.Workspace.Context.DisabledBackends.Should().Contain("brew");
                shell.Overlay.Should().Be(Overlay.None);
                await Escape();
                await window.WaitFor("apps.vscode");
                await Type(",");
                await window.WaitFor("[ ]brew");
                fake.Calls.Should().HaveCount(probes);
            }
            using var saved = Preferences(folder.FullName);
            saved.Current.Status.DisabledBackends.Should().Equal("brew");
            fake.Files.Should().ContainSingle();
            fake.Files[Spec].Should().Be(yaml);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [TestMethod]
    public async Task Installing_chezmoi_from_settings_does_not_redirect_the_first_save_to_a_newly_discovered_repo()
    {
        var installed = false;
        var missing = Results.NotStarted() with { ExecutableMissing = true };
        var fake = new FakeTransport()
            .Expect(c => c.Arguments.Contains("source-path"), _ => installed ? Results.Ok("/configured") : missing)
            .Expect("chezmoi", ["--version"], _ => installed ? Results.Ok("chezmoi 2.73.3") : missing)
            .Expect(c => c.Arguments is ["--version"], missing)
            .WithFile("/configured/hermitcrab.yaml", "apps: [vscode]");
        var fallback = fake.Target.HomeDirectory + "/.local/share/chezmoi";
        HandoffRequest request;
        await using (var window = await XamlHost.Open(() => new ShellWindow(fake, null, Preferences())))
        {
            await window.WaitFor("Start empty");
            await Enter();
            await WaitForShell(window, s => s.Status.Workspace.CompositionIsFresh, "empty editor");
            await Type(",");
            await window.WaitFor("[x]chezmoi");
            await Type("kkkk");
            await window.WaitFor("i review prerequisites");
            await Type("i");
            request = (await XamlHost.Ui(() => TuiHost.Requested))!;
            request.SessionSource.Should().Be(fallback);
        }

        installed = true;
        await using var returned = await XamlHost.Open(() =>
        {
            TuiHost.OpenSettings = true;
            return new ShellWindow(fake, request.SessionSource, Preferences());
        });
        await returned.WaitFor("2.73.3");
        await Escape();
        await WaitForShell(returned, s => s.View == ShellView.Status && s.Status.Workspace.CompositionIsFresh, "same editor");
        fake.Files.Should().ContainSingle();
        await Type("a");
        await AddManual(returned, "vpn");
        fake.Files[fallback + "/hermitcrab.yaml"].Should().Contain("vpn");
        fake.Files["/configured/hermitcrab.yaml"].Should().Be("apps: [vscode]");
    }

    [TestMethod]
    public async Task Returning_to_settings_on_Windows_probes_again_and_only_offers_supported_actions()
    {
        const string source = @"C:\repo";
        var fake = new FakeTransport()
            .WithFile(source + @"\hermitcrab.yaml", "apps: []")
            .Expect("winget", ["--version"], Results.Ok("v1.9.1"))
            .Expect("where.exe", ["winget"], Results.Ok(@"C:\Apps\winget.exe"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());
        fake.Target = fake.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        await using var window = await XamlHost.Open(() =>
        {
            TuiHost.OpenSettings = true;
            return new ShellWindow(fake, source, Preferences());
        });
        var screen = await window.WaitFor(@"C:\Apps\winget.exe");
        TuiHost.OpenSettings.Should().BeFalse();
        screen.Find("1.9.1").Should().NotBeNull();
        screen.Find("not used on Windows").Should().NotBeNull();
        fake.Calls.Should().NotContain(c => c.Executable == "brew");
        await Type("kk");
        var installed = await window.WaitFor("┌─ winget ─");
        installed.Find("i review prerequisites").Should().BeNull();
        await Type("kk");
        await window.WaitFor("i review prerequisites");
        fake.Files.Should().ContainSingle();
    }

    [TestMethod]
    public async Task Short_settings_scrolls_the_heading_out_with_the_backends_and_back_with_the_first_row()
    {
        var fake = Backends().WithFile(Spec, "apps: []");
        await using var window = await XamlHost.Open(() => Window(fake), rows: 13);
        await WaitForShell(window, s => s.Status.IsFlat, "flat status");
        await Type(",");
        await window.WaitFor("Group status by");
        await Type("jjjj");
        var general = await window.WaitFor("┌─ Spec repo ─");
        general.Find("[x]mise").Should().BeNull();
        general.Find("NAME").Should().BeNull();
        general.Find("VERSION").Should().BeNull();
        general.Find("PATH").Should().BeNull();
        await Type("kkkkkkkk");
        var top = await window.WaitFor("[x]chezmoi");
        top.Find("NAME").Should().NotBeNull();
        top.Find("┌─ chezmoi ─").Should().NotBeNull();
        await Type("j");
        await window.WaitFor("┌─ brew ─");
    }

    [TestMethod]
    public async Task Ordinary_welcome_starts_empty_without_creating_a_directory_or_looping_back()
    {
        var fake = new FakeTransport().Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo"));
        var prefs = Preferences();
        await using (var window = await XamlHost.Open(() => new ShellWindow(fake, null, prefs)))
        {
            await window.WaitFor("Start empty");
            await Enter();
            await WaitForShell(window, s => s.Status.IsFlat && s.Status.Items.Count == 0, "empty status");
            fake.Files.Should().BeEmpty();
            await Type("a");
            await AddManual(window, "vpn");
            fake.Files[Spec].Should().NotContain("groups:").And.NotContain("profiles:");
        }
        File.Exists(prefs.PreferencesPath).Should().BeFalse();
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().ContainSingle(c => c.Arguments.Contains("source-path"));
        fake.Calls.Should().ContainSingle();
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("apps: []\n")]
    [DataRow("profiles: {personal: {apps: []}}\n")]
    public async Task Explicit_empty_source_and_saved_source_skip_welcome_and_keep_settings_functional(string? yaml)
    {
        var folder = Directory.CreateTempSubdirectory("hc-pref-");
        try
        {
            var fake = Backends();
            if (yaml is not null)
            {
                fake.WithFile(Spec, yaml);
            }
            var prefs = Preferences(folder.FullName);
            await using (var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", prefs)))
            {
                await WaitForShell(window, s => s.Status.Items.Count == 0, "empty status");
                await Type(",");
                var screen = await window.WaitFor("Group status by");
                screen.Find("Check on launch").Should().NotBeNull();
                await SelectSpecRepo(window);
                await Enter();
                await XamlHost.Ui(() => window.Console.Paste("/repo"));
                await Enter();
                await window.WaitFor(_ => prefs.Current.Status.SpecRepo == "/repo", "saved source");
            }

            var original = File.ReadAllText(prefs.PreferencesPath);
            fake.Calls.Should().OnlyContain(c => c.Arguments.SequenceEqual(new[] { "--version" }));
            var probes = fake.Calls.Count;
            await using (var window = await XamlHost.Open(() => new ShellWindow(fake, null, Preferences(folder.FullName))))
            {
                await WaitForShell(window, s => s.Status.IsEditingComposition && s.Status.Items.Count == 0, "reopened status");
            }
            File.ReadAllText(prefs.PreferencesPath).Should().Be(original);
            fake.Calls.Should().HaveCount(probes);
            fake.Files.GetValueOrDefault(Spec).Should().Be(yaml);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [TestMethod]
    [DataRow("- vscode # keep\n")]
    [DataRow("apps: [vscode] # keep\n")]
    public async Task Flat_list_can_cancel_then_create_a_profile_without_groups_reopen_and_edit(string yaml)
    {
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using (var window = await XamlHost.Open(() => Window(fake, check: false)))
        {
            var list = await window.WaitFor("apps.vscode");
            list.Find("from default").Should().BeNull();
            await Type("v");
            await WaitForShell(window, shell => shell.Board, "the board");
            (await window.Settled()).Find("from default").Should().BeNull();
            await Type("v]");
            await window.WaitFor("[2] hermitcrab.yaml");
            foreach (var cancel in new[] { true, false })
            {
                await Type("P");
                await window.WaitFor("New profile name");
                await Enter();
                await window.WaitFor("Group name");
                await Enter();
                var review = await window.WaitFor("s Save YAML only");
                review.Find("Create profile personal · profile only").Should().NotBeNull();
                review.Find("Before · hermitcrab.yaml").Should().NotBeNull();
                review.Find("After · hermitcrab.yaml").Should().NotBeNull();
                review.Find("apps.vscode").Should().NotBeNull();
                fake.Files[Spec].Should().Be(yaml);
                if (cancel)
                {
                    await Escape();
                    await window.WaitFor("[2] hermitcrab.yaml");
                }
            }
            await Type("s");
            await window.WaitFor("Saved YAML only");
            await WaitForShell(window, s => s.Status.Profile == "personal", "new profile selected");
        }

        await using (var reopened = await XamlHost.Open(() => Window(fake)))
        {
            await reopened.WaitFor("apps.vscode");
            await Type("a");
            await AddManual(reopened, "vpn");
            await Type("]");
            await reopened.WaitFor("[2] hermitcrab.yaml");
            await Type("]");
            await WaitForShell(reopened, shell => shell.View == ShellView.Log, "Log");
        }
        var saved = fake.Files[Spec];
        saved.Should().Contain("# keep").And.NotContain("groups:").And.NotContain("includes:").And.NotContain("overrides:");
        new ProfileEditor(saved).DirectFields("personal").Select(f => f.Key).Should().BeEquivalentTo("apps.vscode", "manual.vpn");
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Named_profiles_edit_independently_and_a_removed_preview_falls_back_without_assigning()
    {
        const string yaml = "profiles: {personal: {apps: [vscode]}, work: {cli: [git]}}\n";
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using (var window = await XamlHost.Open(() => Window(fake)))
        {
            await window.WaitFor("apps.vscode");
            await Type("P");
            await window.WaitFor("Preview profile");
            await Type("2");
            await window.WaitFor("cli.git");
            fake.Files[Spec].Should().Be(yaml);
            await Type("a");
            await AddManual(window, "login");
            await Type("P1");
            await window.WaitFor("apps.vscode");
            await Type("a");
            await AddManual(window, "vpn");
        }

        var editor = new ProfileEditor(fake.Files[Spec]);
        editor.DirectFields("personal").Select(f => f.Key).Should().BeEquivalentTo("apps.vscode", "manual.vpn");
        editor.DirectFields("work").Select(f => f.Key).Should().BeEquivalentTo("cli.git", "manual.login");
        await using var reopened = await XamlHost.Open(() => Window(fake));
        await reopened.WaitFor("manual.vpn");
        await Type("P2");
        await reopened.WaitFor("manual.login");
        fake.WithFile(Spec, "profiles: {personal: {apps: [vscode]}}\n");
        await Type("]r");
        await reopened.WaitFor("[2] hermitcrab.yaml");
        await WaitForShell(reopened, s => s.Status.Profile == "personal", "remaining profile");
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Group_destination_names_consumers_and_preserves_exclusions_overrides_and_unrelated_profiles()
    {
        const string yaml = """
            groups:
              shared: {manual: {vpn: Connect, login: Sign in}} # keep
              home: {apps: [vscode]}
            profiles:
              personal: {includes: [shared, home]}
              work:
                includes: [shared]
                excludes: [manual.vpn]
                overrides: {manual: {login: Office}}
              other: {includes: [home]}
            """;
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using var window = await XamlHost.Open(() => Window(fake));
        await window.WaitFor("manual.vpn");
        await Type("a");
        await window.WaitFor("Add to group");
        await window.WaitFor("shared · used by personal, work");
        await Escape();
        await window.WaitFor("manual.vpn");
        fake.Files[Spec].Should().Be(yaml);
        await Type("a1");
        await AddManual(window, "backup");
        var saved = fake.Files[Spec];
        saved.Should().Contain("# keep");
        ProfilePreview Preview(string name) => ProfileComposer.Preview(saved, name, TargetOs.MacOS);
        Preview("personal").Items.Should().Contain(e => e.Key == "manual.backup");
        Preview("work").Items.Should().Contain(e => e.Key == "manual.backup").And.NotContain(e => e.Key == "manual.vpn");
        Preview("work").Items.Single(e => e.Key == "manual.login").Value.Should().Be("Office");
        Preview("other").Items.Should().NotContain(e => e.Key == "manual.backup");
        await XamlHost.Ui(() =>
        {
            var status = ((ShellWindow)window.Window).Shell!.Status;
            status.Select(status.Find("manual.backup")!);
        });
        await Type("c");
        await window.WaitFor("shared · used by personal, work");
        await Escape();
        await window.WaitFor("manual.backup");
        await XamlHost.Ui(() => window.Console.Press(Key.Delete));
        await window.WaitFor("Choose group");
        await Enter();
        await window.WaitFor("Remove manual.backup from shared?");
        await window.WaitFor("used by personal, work");
        await Type("y");
        await WaitForShell(window, s => s.Status.Find("manual.backup") is null, "removal reloaded");
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Flat_tasks_toggle_consecutively_and_reopen_without_an_assignment_or_synthetic_names()
    {
        const string yaml = "manual: {login: Sign in}\nwishes: {vpn: Automate VPN}\n";
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using var window = await XamlHost.Open(() => Window(fake, check: false));
        await window.WaitFor("manual.login");
        await Type("t");
        var screen = await window.WaitFor("0/2 done");
        screen.Find("default").Should().BeNull();
        screen.Find("Profile overrides").Should().BeNull();
        fake.Files.Should().ContainSingle();
        await Enter();
        await window.WaitFor("1/2 done");
        await Type("j");
        await Enter();
        await window.WaitFor("2/2 done");
        await Escape();
        await window.WaitFor("manual.login");
        await Type("t");
        await window.WaitFor("2/2 done");
        await Enter();
        await window.WaitFor("1/2 done");
        fake.Files[Spec].Should().Be(yaml);
        fake.Files["/repo/fleet/test-mac.yaml"].Should().Contain("wishes.vpn").And.NotContain("manual.login");
        fake.Files.Should().HaveCount(2);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Profile_recipe_add_review_save_reopen_and_remove_through_Status()
    {
        const string key = "apps.cask:tailscale-app";
        var fake = new FakeTransport().WithFile(Spec, "apps: [] # keep\n");
        await using var window = await XamlHost.Open(() => Window(fake, check: false), 80, 26);
        await WaitForShell(window, s => s.Status.IsFlat, "flat status");
        await Type("a");
        await window.WaitFor("Add a package");
        await Type("/");
        await window.WaitFor("Find a package");
        await Type("tailscale");
        await window.WaitFor("Tailscale (tailscale-app) · Homebrew cask");
        await Enter();
        await window.WaitFor("[x] Use the Tailscale recipe (tailscale@1)");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab, modifiers: RawInputModifiers.Shift));
        await window.WaitFor("i what it runs");
        await Type("i");
        await window.WaitFor("open -a Tailscale");
        await Escape();
        await window.WaitFor("[x] Use the Tailscale recipe");
        await Type(" ");
        await window.WaitFor("[ ] Use the Tailscale recipe");
        await Type(" ");
        await window.WaitFor("[x] Use the Tailscale recipe");
        await Enter();
        await WaitForShell(window, s => s.Status.Find(key)?.Item.Item.Recipe == new LibraryRef("tailscale", 1), "pin reloaded");
        fake.Files[Spec].Should().Contain("# keep").And.Contain("recipe: tailscale@1").And.NotContain("setup-");
        await XamlHost.Ui(() =>
        {
            var status = ((ShellWindow)window.Window).Shell!.Status;
            status.Select(status.Find(key)!);
        });
        await Type("c");
        await window.WaitFor("[x] Use the Tailscale recipe (tailscale@1)");
        await Type("i");
        await window.WaitFor("open -a Tailscale");
        await Escape();
        await window.WaitFor("[x] Use the Tailscale recipe");
        await Type(" ");
        await window.WaitFor("[ ] Use the Tailscale recipe");
        await Enter();
        await WaitForShell(window, s => s.Status.Find(key)?.Item.Item is { Recipe: null }, "pin removed");
        fake.Files[Spec].Should().Contain("tailscale-app").And.NotContain("recipe:");
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().BeEmpty();
    }

    private static LibraryFile UpdatedLibrary()
    {
        var first = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;
        var next = first with { Version = 2, Packages = [.. first.Packages.Select(p => p with { Check = ["exit 0"] })] };
        return LibraryLoader.BuiltIn with { Recipes = [first, next] };
    }

    [TestMethod]
    public async Task Profile_recipe_shared_by_two_groups_shows_a_read_only_diff()
    {
        const string yaml = """
            groups:
              base: {apps: [{id: cask:tailscale-app, recipe: tailscale@1}]}
              extra: {apps: [{id: cask:tailscale-app, recipe: tailscale@1}]}
            profiles: {work: {includes: [base, extra]}}
            """;
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using var window = await XamlHost.Open(() => Window(fake, check: false, library: UpdatedLibrary()));
        await WaitForShell(window, s => s.Status.Profile == "work", "profile status");
        await XamlHost.Ui(() =>
        {
            var shell = ((ShellWindow)window.Window).Shell!;
            shell.Status.Select(shell.Status.Find("apps.cask:tailscale-app")!);
        });
        await Enter();
        await window.WaitFor("Review tailscale@2");
        await Type("v");
        await window.WaitFor("base and extra");
        await window.WaitFor("Keep one declaration");
        await XamlHost.Ui(() =>
        {
            var question = ((ShellWindow)window.Window).Shell!.Question!;
            question.Yes.Should().BeNull();
            question.Details.Should().Contain("    + exit 0");
        });
        await Type("y");
        await Escape();
        fake.Files[Spec].Should().Be(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Profile_recipe_version_menu_requires_yes_and_changes_only_the_reviewed_declaration()
    {
        const string yaml = "apps: [{id: cask:tailscale-app, recipe: tailscale@1}, {id: winget:Tailscale.Tailscale, recipe: tailscale@1}]\n";
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using var window = await XamlHost.Open(() => Window(fake, check: false, library: UpdatedLibrary()));
        await WaitForShell(window, s => s.Status.IsFlat, "flat status");
        await XamlHost.Ui(() =>
        {
            var shell = ((ShellWindow)window.Window).Shell!;
            shell.Status.Select(shell.Status.Find("apps.cask:tailscale-app")!);
        });
        foreach (var answer in new[] { "n", "y" })
        {
            await Enter();
            await window.WaitFor("Review tailscale@2");
            await Type("v");
            await window.WaitFor("Move to tailscale@2?");
            await window.WaitFor("n no (default)");
            fake.Files[Spec].Should().Be(yaml);
            await Type(answer);
            await window.WaitFor(screen => screen.Find("Move to tailscale@2?") is null, "review closed");
        }
        await WaitForShell(window, s => s.Status.Find("apps.cask:tailscale-app")?.Item.Item.Recipe == new LibraryRef("tailscale", 2),
            "accepted pin reloaded by Status");
        fake.Files[Spec].Should().Be(yaml.Replace("tailscale-app, recipe: tailscale@1", "tailscale-app, recipe: tailscale@2", StringComparison.Ordinal));
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Package_search_and_settings_library_save_through_the_same_flat_shell()
    {
        const string yaml = "apps: [] # keep\n";
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using var window = await XamlHost.Open(() => Window(fake));
        await WaitForShell(window, s => s.Status.IsFlat, "flat status");
        await Type("a");
        await window.WaitFor("Add a package");
        await Type("/");
        await window.WaitFor("Find a package");
        await Type("rip");
        await window.WaitFor("ripgrep · Homebrew formula");
        await Enter();
        await window.WaitFor("Add a package");
        fake.Files[Spec].Should().Be(yaml);
        await Enter();
        await WaitForShell(window, s => s.Status.Find("cli.brew:ripgrep") is not null, "package reloaded");

        await Type("a");
        await window.WaitFor("Add a package");
        await Type("ll/");
        await window.WaitFor("Settings library");
        await window.WaitFor(_ => XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement() is TextBox).Result,
            "settings search field");
        await Type("autohide");
        await window.WaitFor("Autohide: true");
        await Enter();
        await window.WaitFor("Save this choice in hermitcrab.yaml.");
        await Enter();
        await WaitForShell(window, s => s.Status.Items.Any(i => i.Kind == ItemKind.Setting), "setting reloaded");
        fake.Files[Spec].Should().Contain("# keep").And.NotContain("profiles:").And.NotContain("groups:")
            .And.NotContain("defaults write").And.NotContain("defaults read");
        var choice = ProfileComposer.Preview(fake.Files[Spec], null, fake.Target.Os).Items.Single(i => i.Kind == ItemKind.Setting);
        ProfileSettings.FindTweak(choice, fake.Target.Os)!.Id.Should().StartWith("dock-autohide");
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Library_choice_can_return_to_empty_custom_script_fields()
    {
        const string yaml = "apps: []\n";
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using var window = await XamlHost.Open(() => Window(fake));
        await WaitForShell(window, s => s.Status.IsFlat, "flat status");
        await Type("a");
        await window.WaitFor("Add a package");
        await Type("ll/");
        await window.WaitFor("Settings library");
        await Enter();
        await window.WaitFor("w write your own");
        await Type("w");
        await window.WaitFor(".hermitcrab/settings/check.sh");
        await window.WaitFor(".hermitcrab/settings/apply.sh");
        fake.Files[Spec].Should().Be(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Flat_settings_can_review_cancel_and_accept_pins_without_conversion_or_execution()
    {
        const string yaml = "settings: {macos: {show-hidden-files: true}}\n";
        var fake = new FakeTransport().WithFile(Spec, yaml);
        await using var window = await XamlHost.Open(() => Window(fake));
        await window.WaitFor("show-hidden-files");
        await Type("]K");
        await window.WaitFor("Save setting instructions?");
        await window.WaitFor("return to Status and press r");
        await Type("i");
        await window.WaitFor("finder-appleshowallfiles");
        await Escape();
        await window.WaitFor("[2] hermitcrab.yaml");
        fake.Files.Should().ContainSingle();
        await Type("K");
        await window.WaitFor("Save setting instructions?");
        await Type("y");
        await WaitForShell(window, s => s.Status.Message?.Contains("Saved settings pins", StringComparison.Ordinal) == true, "pins saved");
        fake.Files[Spec].Should().Be(yaml);
        fake.Files["/repo/hermitcrab.lock.json"].Should().Contain("finder-appleshowallfiles");
        fake.Files["/repo/.chezmoiignore"].Should().Contain("hermitcrab.lock.json");
        fake.Files.Should().HaveCount(3);
        await Type("K");
        await window.WaitFor("No changes needed.");
        await WaitForShell(window, s => s.Question is { Yes: null, OnYes: null }, "nothing to accept");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("items: [{id: login, kind: manual}]\n")]
    public async Task Losing_the_open_flat_file_or_replacing_it_with_legacy_never_enters_automatic_checks(string? replacement)
    {
        var fake = new FakeTransport().WithFile(Spec, "apps: []\n");
        await using var window = await XamlHost.Open(() => Window(fake));
        await WaitForShell(window, s => s.Status.IsFlat, "saved empty source");
        if (replacement is null)
        {
            await fake.DeleteFileAsync(Spec);
        }
        else
        {
            fake.WithFile(Spec, replacement);
        }
        await Type("]r");
        await window.WaitFor(replacement is null ? "hermitcrab.yaml disappeared" : "configuration format changed");
        fake.Calls.Should().BeEmpty();
        fake.Files.GetValueOrDefault(Spec).Should().Be(replacement);
    }
}
