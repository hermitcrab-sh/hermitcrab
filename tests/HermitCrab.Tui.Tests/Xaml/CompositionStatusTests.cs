using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Engine;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed partial class CompositionStatusTests
{
    private const string Apps = "apps: [cask:dropbox, cask:firefox]\n";
    private readonly string _source = Directory.CreateTempSubdirectory("hc-status-").FullName;
    private readonly FakeTransport _machine = new();
    private string Spec => Path.Combine(_source, SpecLoader.FileName);
    private string Fleet => FleetFile.PathFor(_source, _machine.Target);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_source, true);

    private void Save(string yaml) => Put(SpecLoader.FileName, yaml);

    private void Put(string relative, string content)
    {
        var path = Path.Combine(_source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        _machine.WithFile(path, content);
    }

    private ShellWindow Open(bool? check = null, params string[] disabled)
    {
        var prefs = CompositionShellTests.Preferences(check: check);
        prefs.Current.Status.DisabledBackends = disabled;
        return new ShellWindow(_machine, _source, prefs);
    }

    private static Task KeyPress(char key) => XamlHost.Ui(() => XamlHost.Console.Type(key));

    private const string Delay = "settings.macos.keyboard-repeat-delay-standard";
    private const string Finder = "settings.macos.show-hidden-files";
    private const string SavedApps = "apps: ['cask:dropbox', 'cask:firefox']\n";
    private const string Keyboard = "settings: {macos: {keyboard-repeat-delay-standard: true}}\n";
    private const string Both = "settings: {macos: {keyboard-repeat-delay-standard: true, show-hidden-files: true}}\n";

    private async Task PrepareSettingsAsync(string yaml, string? pinned)
    {
        // Generation reads the actual source tree. Mirror writes only into the test's private directory.
        _machine.FileWritten = (path, text) =>
        {
            if (path == Spec || path == Path.Combine(_source, ProfileSettings.FileName) || path == Path.Combine(_source, ".chezmoiignore"))
            {
                File.WriteAllText(path, text);
            }
        };
        if (pinned is not null)
        {
            Save(pinned);
            var plan = await ProfileSettings.PlanAsync(_machine, _source);
            await ProfileSettings.AcceptAsync(_machine, _source, plan.ReviewHash!);
        }
        Save(yaml);
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        _machine.Expect("/usr/bin/defaults", ["read", "NSGlobalDomain", "InitialKeyRepeat"], Results.Ok("25\n"));
        _machine.Expect("/usr/bin/defaults", ["read", "com.apple.dock", "autohide"], Results.Ok("0\n"));
        _machine.Expect("/usr/bin/defaults", ["read", "com.apple.finder", "AppleShowAllFiles"], Results.Ok("0\n"));
        _machine.Expect(c => c.Arguments.Any(a => a.Contains("defaults read") && a.Contains("InitialKeyRepeat")), Results.Ok());
        _machine.Expect(c => c.Arguments.Any(a => a.Contains("defaults read") && a.Contains("AppleShowAllFiles")), Results.Fail(""));
    }

    private static async Task SelectFromItemsAsync(XamlHost.OpenWindow window, string id)
    {
        var shell = ((ShellWindow)window.Window).Shell!;
        await KeyPress('3');
        await XamlHost.Ui(() =>
        {
            shell.Focus.Should().Be(Pane.Items);
            window.Console.Press(Key.Home);
            var index = shell.Status.Rows.IndexOf(shell.Status.Find(id)!);
            for (var i = 0; i < index; i++)
            {
                window.Console.Press(Key.Down);
            }
        });
        await window.WaitFor(_ => XamlHost.Ui(() => shell.Status.SelectedItem?.Id == id).Result, $"selected {id}");
    }

    private static string Dialog(Screen screen, string title, string name)
    {
        var (x, top) = screen.Find($"┌─ {title} ─")!.Value;
        var right = screen.FindIn(top, "┐", x)!.Value;
        var bottom = Enumerable.Range(top + 1, screen.Height - top - 1).First(y => screen.FindIn(y, "└", x) == x);
        var box = string.Join('\n', Enumerable.Range(top, bottom - top + 1).Select(y => screen.Row(y)[x..(right + 1)]));
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, $"settings-{name}-{screen.Width}.txt"), box + "\n");
        }
        return box;
    }

    [TestMethod]
    [DataRow((ushort)160, (ushort)38)]
    [DataRow((ushort)100, (ushort)14)]
    public async Task Save_reviews_both_instructions_then_only_the_selected_keyboard_command(ushort columns, ushort rows)
    {
        const string save = "Save setting instructions?";
        const string check = "Check keyboard repeat delay?";
        const string yaml = SavedApps + "settings: {macos: {dock-autohide: true, keyboard-repeat-delay-standard: true}}\n";
        const string command = "defaults read NSGlobalDomain \"InitialKeyRepeat\" 2>/dev/null | grep -qxF \"25\"";
        await PrepareSettingsAsync(yaml, null);
        await using var window = await XamlHost.Open(() => Open(false), columns, rows);
        await window.WaitFor(_ => XamlHost.Ui(() => ((ShellWindow)window.Window).Shell?.Status.Find(Delay) != null).Result,
            "settings loaded");
        await SelectFromItemsAsync(window, Delay);
        await KeyPress('r');
        var first = Dialog(await window.WaitFor(save), save, "save");
        first.Should().Contain("Dock auto-hide · On").And.Contain("Keyboard repeat delay · 1 step from Short (417 ms)")
            .And.Contain("no commands").And.Contain("no system preferences").And.Contain("the selected check")
            .And.Contain("y save").And.Contain("n no (default)").And.Contain("i more")
            .And.NotContain("hermitcrab.lock.json").And.NotContain("defaults").And.NotContain(".chezmoiignore");
        await KeyPress('i');
        var more = Dialog(await window.WaitFor("i less"), save, "details");
        more.Should().Contain("hermitcrab.lock.json").And.Contain(".chezmoiignore");
        await KeyPress('i');
        await window.WaitFor("i more");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor(_ => XamlHost.Ui(() => ((ShellWindow)window.Window).Shell!.Overlay == Overlay.None).Result, "declined");
        _machine.Files.Should().ContainSingle();
        _machine.Calls.Should().BeEmpty();

        await KeyPress('r');
        await window.WaitFor(save);
        await KeyPress('y');
        var second = Dialog(await window.WaitFor(check), check, "check");
        second.Should().Contain("1 step from Short (417 ms)").And.NotContain("Standard ·")
            .And.Contain(command).And.Contain("trust").And.Contain("this session")
            .And.Contain("y check").And.Contain("n no (default)").And.NotContain("fleet").And.NotContain("Apply")
            .And.NotContain("defaults write").And.NotContain("dock").And.NotContain("dropbox").And.NotContain("firefox");
        _machine.Files.Should().ContainKey(Path.Combine(_source, ProfileSettings.FileName));
        _machine.Calls.Should().BeEmpty();
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor(_ => XamlHost.Ui(() => ((ShellWindow)window.Window).Shell!.Overlay == Overlay.None).Result, "skipped");
        _machine.Calls.Should().BeEmpty();
        await KeyPress('R');
        const string all = "Check all 4 items?";
        var full = Dialog(await window.WaitFor(all), all, "all");
        full.Should().Contain("Results are saved only if every item returns one result.");
        full.Should().Contain("com.apple.dock").And.Contain(command).And.Contain("dropbox").And.Contain("firefox");
        await KeyPress('n');
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task First_open_checks_both_casks_and_both_preferences_without_keys_or_pin_writes(bool pinned, bool profile)
    {
        const string flat = SavedApps + "settings: {macos: {dock-autohide: true, keyboard-repeat-delay-standard: true}}\n";
        var yaml = profile ? "profiles:\n  work:\n    " + flat.TrimEnd().Replace("\n", "\n    ") + "\n" : flat;
        await PrepareSettingsAsync(yaml, pinned || profile ? yaml : null);
        if (profile)
        {
            ProfileGeneration.Write(ProfileGeneration.Plan(_source, yaml, "work", _machine.Target.Os));
            var assignment = await MachineAssignment.PlanAsync(_machine, _source, "work");
            await MachineAssignment.SaveAsync(_machine, assignment, assignment.Review);
            if (!pinned)
            {
                var path = Path.Combine(_source, ProfileSettings.FileName);
                File.Delete(path);
                await _machine.DeleteFileAsync(path);
            }
        }
        var before = _machine.Files;
        var writes = new List<string>();
        _machine.FileWritten = (path, _) => writes.Add(path);
        await using var window = await XamlHost.Open(() => Open(), 160, 38);
        await window.WaitFor(pinned ? "Fleet snapshot up to date" : "4 checked · Memory only");
        await XamlHost.Ui(() =>
        {
            var shell = ((ShellWindow)window.Window).Shell!;
            shell.Overlay.Should().Be(Overlay.None);
            var status = shell.Status;
            status.IsChecking.Should().BeFalse();
            status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
            status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
            status.Find("settings.macos.dock-autohide")!.Result!.State.Should().Be(ItemState.Drifted);
            status.Find(Delay)!.Result!.State.Should().Be(ItemState.Ok);
            status.CountOf(DisplayGroup.Unchecked).Should().Be(0);
            status.Rows.Should().Contain(status.Selected!);
        });
        var reads = _machine.Calls.Where(c => c.Executable == "/usr/bin/defaults").ToList();
        reads.Should().HaveCount(2).And.OnlyContain(c => c.WorkingDirectory == "/" && !c.Interactive);
        reads.Select(c => string.Join(" ", c.Arguments)).Should().BeEquivalentTo(
            "read com.apple.dock autohide", "read NSGlobalDomain InitialKeyRepeat");
        _machine.Calls.Except(reads).Should().OnlyContain(c => c.Executable == "brew" || c.Arguments.Contains("brew"));
        writes.Where(p => p.StartsWith(_source, StringComparison.Ordinal) && p != Fleet).Should().BeEmpty();
        _machine.Files.Where(p => p.Key != Fleet).Should().BeEquivalentTo(before.Where(p => p.Key != Fleet));
        _machine.Files.ContainsKey(Fleet).Should().Be(pinned);
        if (pinned)
        {
            (await FleetFile.LoadAsync(_machine, _source)).State!.Results.Should().HaveCount(4);
        }
    }

    [TestMethod]
    [DataRow(Keyboard, null, Delay)]
    [DataRow(Keyboard, Keyboard, Delay)]
    [DataRow(Both, Keyboard, Delay)]
    [DataRow(Both, Keyboard, Finder)]
    [DataRow(Both, Both, Finder)]
    public async Task After_launch_explicit_review_runs_only_the_selected_command(string settings, string? pinned, string id)
    {
        await PrepareSettingsAsync(SavedApps + settings, pinned);
        await using var window = await XamlHost.Open(() => Open(true), 160, 38);
        await window.WaitFor("Missing (1)");
        var shell = ((ShellWindow)window.Window).Shell!;
        var status = shell.Status;
        await XamlHost.Ui(() =>
        {
            status.Select(status.Find(id)!);
            status.IsChecking.Should().BeFalse();
            status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
            status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
            status.CountOf(DisplayGroup.Unchecked).Should().Be(0);
            status.Find(id)!.Result!.State.Should().Be(id == Delay ? ItemState.Ok : ItemState.Drifted);
            shell.Overlay.Should().Be(Overlay.None);
        });
        var calls = _machine.Calls;
        calls.Count(c => c.Executable == "/usr/bin/defaults").Should().Be(settings == Both ? 2 : 1);
        var snapshot = _machine.Files.GetValueOrDefault(Fleet);
        (snapshot is not null).Should().Be(settings == pinned);
        await KeyPress('r');
        if (settings != pinned)
        {
            await window.WaitFor("Save setting instructions?");
            await KeyPress('n');
            await window.WaitFor("Nothing changed.");
            await KeyPress('r');
            await window.WaitFor("Save setting instructions?");
            await KeyPress('y');
        }
        await window.WaitFor(id == Delay ? "Check keyboard repeat delay?" : "Check “Show hidden files”?");
        await XamlHost.Ui(() =>
        {
            var review = string.Join('\n', shell.Question!.Review);
            review.Should().Contain(id == Delay ? "InitialKeyRepeat" : "AppleShowAllFiles")
                .And.NotContain(id == Delay ? "AppleShowAllFiles" : "InitialKeyRepeat");
            status.SelectedItem!.Id.Should().Be(id);
            status.IsChecking.Should().BeFalse();
        });
        _machine.Calls.Should().Equal(calls);
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(snapshot);
        if (settings == Keyboard)
        {
            await KeyPress('n');
            await window.WaitFor(pinned is null ? "Settings pins saved. Setting checks skipped." : "Nothing changed.");
            _machine.Calls.Should().Equal(calls);
            await KeyPress('r');
            await window.WaitFor("Check keyboard repeat delay?");
        }
        await KeyPress('y');
        await window.WaitFor("1 checked · Memory only");
        await XamlHost.Ui(() =>
        {
            status.Find(id)!.Result!.State.Should().Be(id == Delay ? ItemState.Ok : ItemState.Drifted);
            status.CountOf(DisplayGroup.Unchecked).Should().Be(0);
            status.IsChecking.Should().BeFalse();
            status.Items.Should().OnlyContain(i => !i.IsBusy);
            status.Rows.Should().Contain(status.Selected!);
        });
        _machine.Calls.Skip(calls.Count).Should().ContainSingle().Which.Arguments.Should()
            .Contain(a => a.Contains("defaults read") && a.Contains(id == Delay ? "InitialKeyRepeat" : "AppleShowAllFiles"));
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(snapshot);
    }

    [TestMethod]
    [DataRow('r', Key.Escape)]
    [DataRow('R', Key.Enter)]
    public async Task Declining_commands_after_pinning_keeps_the_pins_and_any_builtin_results(char scope, Key decline)
    {
        await PrepareSettingsAsync(SavedApps + Keyboard, null);
        await using var window = await XamlHost.Open(() => Open(false), 160, 38);
        await window.WaitFor("Unchecked (3)");
        await SelectFromItemsAsync(window, Delay);
        await KeyPress(scope);
        await window.WaitFor("Save setting instructions?");
        await KeyPress('y');
        await window.WaitFor(scope == 'R' ? "Check all 3 items?" : "Check keyboard repeat delay?");
        await XamlHost.Ui(() => window.Console.Press(decline));
        await window.WaitFor("Settings pins saved. Setting checks skipped.");

        _machine.Files[Path.Combine(_source, ProfileSettings.FileName)].Should().Contain("keyboard-repeat-delay-standard");
        _machine.Files.Should().NotContainKey(Fleet);
        _machine.Calls.Should().NotContain(c => c.Executable != "brew" && !c.Arguments.Contains("brew"));
        await XamlHost.Ui(() =>
        {
            var shell = ((ShellWindow)window.Window).Shell!;
            shell.Overlay.Should().Be(Overlay.None);
            shell.Status.Find(Delay)!.Result.Should().BeNull();
            shell.Status.CountOf(DisplayGroup.Unchecked).Should().Be(scope == 'R' ? 1 : 3);
            if (scope == 'R')
            {
                shell.Status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
                shell.Status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
            }
        });
    }

    [TestMethod]
    [DataRow("", null)]
    [DataRow("", Both)]
    [DataRow(SavedApps, Keyboard)]
    public async Task Explicit_check_all_waits_for_commands_then_records_every_result(string apps, string? pinned)
    {
        await PrepareSettingsAsync(apps + Both, pinned);
        await using var window = await XamlHost.Open(() => Open(false), 160, 38);
        await window.WaitFor(apps.Length == 0 ? "Unchecked (2)" : "Unchecked (4)");
        var shell = ((ShellWindow)window.Window).Shell!;
        var status = shell.Status;
        await SelectFromItemsAsync(window, Finder);
        await KeyPress('R');
        if (pinned != Both)
        {
            await window.WaitFor("Save setting instructions?");
            await KeyPress('y');
        }
        await window.WaitFor("Results are saved only if every item returns one result.");
        _machine.Calls.Should().NotContain(c => c.Executable != "brew" && !c.Arguments.Contains("brew"));
        _machine.Files.Should().NotContainKey(Fleet);
        var check = new TaskCompletionSource<CliResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _machine.Hold(c => c.Arguments.Any(a => a.Contains("AppleShowAllFiles")), _ => check.Task);
        try
        {
            await KeyPress('y');
            await window.WaitFor(_ => _machine.Calls.Any(c => c.Arguments.Any(a => a.Contains("AppleShowAllFiles"))),
                "Finder check started");
            await XamlHost.Ui(() =>
            {
                status.IsChecking.Should().BeTrue();
                status.Find(Finder)!.IsBusy.Should().BeTrue();
            });
            await KeyPress('r');
            await window.WaitFor("A check is already running.");
            _machine.Files.Should().NotContainKey(Fleet);
        }
        finally
        {
            check.SetResult(Results.Fail(""));
        }
        await window.WaitFor("Fleet snapshot up to date");
        await XamlHost.Ui(() =>
        {
            status.IsChecking.Should().BeFalse();
            status.Items.Should().OnlyContain(i => !i.IsBusy && i.Result != null);
            status.SelectedItem!.Id.Should().Be(Finder);
            status.Find(Delay)!.Result!.State.Should().Be(ItemState.Ok);
            status.Find(Finder)!.Result!.State.Should().Be(ItemState.Drifted);
            shell.Overlay.Should().Be(Overlay.None);
        });
        var results = (await FleetFile.LoadAsync(_machine, _source)).State!.Results;
        results.Should().HaveCount(apps.Length == 0 ? 2 : 4);
        results["keyboard-repeat-delay-standard"].State.Should().Be(ItemState.Ok);
        results["show-hidden-files"].State.Should().Be(ItemState.Drifted);
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Any(a => a.Contains("InitialKeyRepeat")));
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Any(a => a.Contains("AppleShowAllFiles")));
        _machine.Calls.Should().NotContain(c => c.Arguments.Any(a => a.Contains("defaults write") || a.Contains("apply")));
    }

    [TestMethod]
    public async Task Replacing_the_lock_after_save_blocks_even_a_pinned_check_until_reviewed_again()
    {
        await PrepareSettingsAsync(Both, Keyboard);
        var path = Path.Combine(_source, ProfileSettings.FileName);
        var previous = _machine.Files[path];
        _machine.FileWritten += (file, _) =>
        {
            if (file == path)
            {
                Put(ProfileSettings.FileName, previous);
            }
        };
        var status = await StatusForAsync(Both);
        var shell = new ShellViewModel(status, () => { });
        status.Select(status.Find(Delay)!);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('r'));
        shell.Question!.Title.Should().Be("Save setting instructions?");
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('y'));

        shell.Overlay.Should().Be(Overlay.None);
        status.Message.Should().Contain("Settings pins still missing");
        status.Find(Delay)!.Summary.Should().Contain("review settings pins");
        status.Find(Finder)!.Summary.Should().Contain("review settings pins");
        status.IsChecking.Should().BeFalse();
        _machine.Calls.Should().BeEmpty();
        _machine.Files.Should().NotContainKey(Fleet);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('r'));
        shell.Overlay.Should().Be(Overlay.Question);
        shell.Question!.Title.Should().Be("Save setting instructions?");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Changing_the_source_during_either_review_blocks_the_check(bool afterPins)
    {
        await PrepareSettingsAsync(Both, null);
        await using var window = await XamlHost.Open(() => Open(false), 160, 38);
        await window.WaitFor("Unchecked (2)");
        await SelectFromItemsAsync(window, Finder);
        await KeyPress('r');
        await window.WaitFor("Save setting instructions?");
        if (afterPins)
        {
            await KeyPress('y');
            await window.WaitFor("Check “Show hidden files”?");
        }
        Save(Keyboard);
        await KeyPress('y');
        await window.WaitFor(afterPins ? "Save or reload" : "Settings review is stale");
        _machine.Files.ContainsKey(Path.Combine(_source, ProfileSettings.FileName)).Should().Be(afterPins);
        _machine.Calls.Should().BeEmpty();
        _machine.Files.Should().NotContainKey(Fleet);
        await XamlHost.Ui(() =>
        {
            var shell = ((ShellWindow)window.Window).Shell!;
            shell.Status.IsChecking.Should().BeFalse();
            shell.Status.Items.Should().OnlyContain(i => !i.IsBusy && i.Result == null);
            shell.Overlay.Should().Be(Overlay.None);
        });
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, false)]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Saving_library_delay_keeps_the_casks_and_requires_pin_then_command_review(bool check, bool cancel)
    {
        await PrepareSettingsAsync(Apps, null);
        await using var window = await XamlHost.Open(() => Open(check), 160, 38);
        var shell = (ShellWindow)window.Window;
        await window.WaitFor(check ? "Fleet snapshot up to date" : "never checked");
        var fleet = _machine.Files.GetValueOrDefault(Fleet);
        var calls = _machine.Calls.Count;
        await KeyPress('a');
        await window.WaitFor("Add a package");
        await XamlHost.Ui(() =>
        {
            foreach (var key in "ll/")
            {
                XamlHost.Console.Type(key);
            }
        });
        await window.WaitFor("Settings library");
        await window.WaitFor(_ => XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement() is TextBox).Result,
            "settings search field");
        var title = TweakCatalog.LibraryFor(_machine.Target.Os).Single(t => $"settings.macos.{t.Id}" == Delay).Title;
        await XamlHost.Ui(() =>
        {
            foreach (var key in "delay 417")
            {
                XamlHost.Console.Type(key);
            }
        });
        await window.WaitFor(title);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("Save this choice in hermitcrab.yaml.");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("Press r on a setting");
        ProfileComposer.IsFlat(_machine.Files[Spec]).Should().BeTrue();
        _machine.Files[Spec].Should().Contain("keyboard-repeat-delay-standard").And.NotContain("defaults");
        _machine.Files.Should().NotContainKey(Path.Combine(_source, ProfileSettings.FileName));
        _machine.Calls.Should().HaveCount(calls);
        await XamlHost.Ui(() =>
        {
            var status = shell.Shell!.Status;
            status.SelectedItem!.Id.Should().Be(Delay);
            status.SelectedItem.Result.Should().BeNull();
            status.CountOf(DisplayGroup.Unchecked).Should().Be(check ? 1 : 3);
            status.CountOf(DisplayGroup.Ok).Should().Be(check ? 1 : 0);
            status.CountOf(DisplayGroup.Missing).Should().Be(check ? 1 : 0);
            status.CheckedAgo.Should().StartWith(check ? "checked " : "never checked");
            if (check)
            {
                status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
                var firefox = status.Find("apps.cask:firefox")!;
                firefox.Result!.State.Should().Be(ItemState.Missing);
                firefox.Result.Item.Should().BeSameAs(firefox.Item);
                status.Select(firefox);
            }
        });
        if (check)
        {
            await window.WaitFor(_ => XamlHost.Ui(() => shell.Shell!.Status.Detail.Plan.Contains(("installed", "no"))).Result,
                "Firefox plan still shows it is missing");
            await KeyPress('f');
            await window.WaitFor("Settings pins required before applying changes");
            await XamlHost.Ui(() => shell.Shell!.Overlay.Should().Be(Overlay.None));
            _machine.Calls.Should().HaveCount(calls);
            await KeyPress('r');
            await window.WaitFor(_ => XamlHost.Ui(() => !shell.Shell!.Status.IsChecking &&
                shell.Shell.Status.Message?.Contains("1 checked · Memory only") == true).Result, "Firefox check finished");
            await XamlHost.Ui(() =>
            {
                shell.Shell!.Overlay.Should().Be(Overlay.None);
                shell.Shell.Status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
                shell.Shell.Status.Select(shell.Shell.Status.Find(Delay)!);
            });
        }
        await KeyPress('R');
        await window.WaitFor("Save setting instructions?");
        await KeyPress('n');
        await window.WaitFor("Missing (1)");
        _machine.Files.Should().NotContainKey(Path.Combine(_source, ProfileSettings.FileName));
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(fleet);
        await SelectFromItemsAsync(window, Delay);
        await KeyPress('r');
        await window.WaitFor("Save setting instructions?");
        await KeyPress('y');
        await window.WaitFor("Check keyboard repeat delay?");
        await KeyPress('n');

        // The old fleet snapshot no longer covers the setting. Returning from the
        // Firefox pane must retain Dropbox without running another check.
        var lead = cancel ? "Cancelled. Nothing changed." : "Firefox installed and verified.";
        await XamlHost.Ui(() =>
        {
            shell.Shell!.Status.Select(shell.Shell.Status.Find("apps.cask:firefox")!);
            shell.Work.PaneTurnedOff = () => false;
            shell.Work.Command = (path, result) =>
            {
                var sent = HandoffFile.Take(path).Request!.Fix!;
                var verified = cancel ? null : new ReviewedFixResult(sent.Review!, sent.Items.Single(), ItemState.Ok, DateTimeOffset.UtcNow);
                PaneResultFile.Write(result, new TuiStart(_source, lead, FixResult: verified, FixDeclined: cancel));
                return ("/bin/sh", ["-c", cancel ? "exit 1" : "exit 0"]);
            };
        });
        await KeyPress('f');
        await window.WaitFor(cancel ? "exited 1" : "exited 0");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor(lead);
        await window.WaitFor(cancel ? "Missing (1)" : "Ok (2)");
        await XamlHost.Ui(() =>
        {
            var status = shell.Shell!.Status;
            status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
            status.Find("apps.cask:firefox")!.Result!.State.Should().Be(cancel ? ItemState.Missing : ItemState.Ok);
            status.Find(Delay)!.Result.Should().BeNull();
        });
        _machine.Calls.Should().OnlyContain(c => c.Executable == "brew" || c.Executable == "/bin/sh" && c.Arguments.Contains("brew"));
        _machine.Calls.Count(c => c.Arguments.Contains("bundle")).Should().Be(check ? 3 : 1);
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(fleet);
    }

    private async Task<StatusViewModel> StatusForAsync(string yaml, string? profile = null)
    {
        var editor = await Workspace.LoadForEditingAsync(_machine, _source, yaml, profile);
        return new StatusViewModel(editor.Workspace!, ImmediateDispatcher.Instance, TimeProvider.System);
    }

    [TestMethod]
    [DataRow("pin")]
    [DataRow("reload")]
    [DataRow("check")]
    public async Task Paused_profile_keeps_checks_hidden_until_pins_and_generated_outputs_are_current(string resume)
    {
        void Generate(string yaml)
        {
            var plan = ProfileGeneration.Plan(_source, yaml, "work", _machine.Target.Os);
            plan.CanWrite.Should().BeTrue(string.Join("\n", plan.Diagnostics));
            ProfileGeneration.Write(plan);
            var ignore = Path.Combine(_source, ".chezmoiignore");
            _machine.WithFile(ignore, File.ReadAllText(ignore));
        }

        const string original = "profiles: {work: {apps: [cask:dropbox, cask:firefox, cask:slack]}}";
        const string changed = """
            profiles:
              work:
                apps: [cask:dropbox, cask:firefox, {id: cask:slack, setup-check: verify-slack}]
                settings: {macos: {keyboard-repeat-delay-standard: true}}
            """;
        Save(original);
        Generate(original);
        var assignment = await MachineAssignment.PlanAsync(_machine, _source, "work");
        await MachineAssignment.SaveAsync(_machine, assignment, assignment.Review);
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        var before = await StatusForAsync(original, "work");
        await before.OpenCompositionAsync(true, null, CancellationToken.None);
        var calls = _machine.Calls;
        var snapshot = _machine.Files[Fleet];
        Save(changed);
        var paused = await StatusForAsync(changed, "work");
        await Assert.ThrowsAsync<InvalidDataException>(() => paused.RestoreCompositionAsync(before.CaptureHistory(), CancellationToken.None));
        paused.Items.Should().OnlyContain(i => i.Result == null);
        paused.Find(Delay)!.Summary.Should().Contain("K to review settings pins");
        paused.CheckedAgo.Should().Be("never checked");

        _machine.FileWritten = (path, text) =>
        {
            if (path == Path.Combine(_source, ProfileSettings.FileName) || path == Path.Combine(_source, ".chezmoiignore"))
            {
                File.WriteAllText(path, text);
            }
            // Simulate the generated files already being current when the pin review returns.
            if (resume == "pin" && path == Path.Combine(_source, ProfileSettings.FileName))
            {
                Generate(changed);
            }
        };
        var shell = new ShellViewModel(paused, () => { });
        await shell.ShowSpecAsync(SpecLoader.FileName);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('K'));
        shell.Overlay.Should().Be(Overlay.Question);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('y'));
        paused.Message.Should().Contain("Saved settings pins");
        var after = paused;
        if (resume != "pin")
        {
            paused.Message.Should().Contain("Review generate");
            paused.Items.Should().OnlyContain(i => i.Result == null);
            Generate(changed);
            if (resume == "check")
            {
                await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('['));
                paused.Select(paused.Find("apps.cask:dropbox")!);
                await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('r'));
                paused.Message.Should().Contain("1 checked");
            }
            else
            {
                after = await StatusForAsync(changed, "work");
                await after.RestoreCompositionAsync(paused.CaptureHistory(), CancellationToken.None);
            }
        }
        after.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
        after.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
        after.Find("apps.cask:slack")!.Result.Should().BeNull();
        after.Find(Delay)!.Result.Should().BeNull();
        after.CheckedAgo.Should().StartWith("checked ");
        if (resume == "check")
        {
            var extra = _machine.Calls.Skip(calls.Count).ToArray();
            extra.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
            extra.Should().OnlyContain(c => c.Executable == "brew" || c.Arguments.Contains("brew"));
        }
        else
        {
            _machine.Calls.Should().Equal(calls);
        }
        _machine.Files[Fleet].Should().Be(snapshot);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Failed_profile_load_after_a_pane_fix_preserves_only_untouched_checks(bool declined)
    {
        const string original = "profiles: {work: {apps: [cask:dropbox, cask:firefox]}}";
        const string changed = "profiles: {work: {apps: [cask:dropbox, cask:firefox, cask:slack]}}";
        Save(original);
        ProfileGeneration.Write(ProfileGeneration.Plan(_source, original, "work", _machine.Target.Os));
        var assignment = await MachineAssignment.PlanAsync(_machine, _source, "work");
        await MachineAssignment.SaveAsync(_machine, assignment, assignment.Review);
        var active = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        var before = await StatusForAsync(original, "work");
        await before.OpenCompositionAsync(true, null, CancellationToken.None);
        var calls = _machine.Calls;
        var snapshot = _machine.Files[Fleet];

        Save(changed);
        var paused = await StatusForAsync(changed, "work");
        string[]? attempted = declined ? null : ["firefox"];
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => paused.OpenCompositionAsync(true, null,
            CancellationToken.None, fixReview: active.Review, history: before.CaptureHistory(), attemptedFix: attempted));
        error.Message.Should().Contain("Review generate");
        paused.Items.Should().OnlyContain(i => i.Result == null);

        ProfileGeneration.Write(ProfileGeneration.Plan(_source, changed, "work", _machine.Target.Os));
        var after = await StatusForAsync(changed, "work");
        await after.RestoreCompositionAsync(paused.CaptureHistory(), CancellationToken.None);
        after.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
        (after.Find("apps.cask:firefox")!.Result?.State).Should().Be(declined ? ItemState.Missing : null);
        after.Find("apps.cask:slack")!.Result.Should().BeNull();
        _machine.Calls.Should().Equal(calls);
        _machine.Files[Fleet].Should().Be(snapshot);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Retrying_an_invalid_editor_load_revalidates_checks_from_before_the_error(bool interruptedFix)
    {
        Save(Apps);
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        await using var window = await XamlHost.Open(() => Open(), 150, 34);
        var shell = (ShellWindow)window.Window;
        await window.WaitFor("Fleet snapshot up to date");
        var calls = _machine.Calls;
        var snapshot = _machine.Files[Fleet];
        if (interruptedFix)
        {
            await XamlHost.Ui(() =>
            {
                var status = shell.Shell!.Status;
                status.Select(status.Find("apps.cask:firefox")!);
                shell.Work.PaneTurnedOff = () => false;
                shell.Work.Command = (_, _) => ("/bin/sh", ["-c", "exit 7"]);
            });
            await KeyPress('f');
            await window.WaitFor("exited 7");
            Save("apps: invalid");
            await XamlHost.Ui(() => window.Console.Press(Key.Escape));
            await window.WaitFor(_ => XamlHost.Ui(() => shell.Shell is null).Result, "editor load failed");
        }
        else
        {
            Save("apps: invalid");
            await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
            await XamlHost.Ui(() => shell.Shell.Should().BeNull());
        }

        Save(interruptedFix ? "apps: [cask:dropbox, cask:firefox, cask:slack]"
            : "apps: [cask:dropbox, {id: cask:firefox, setup-check: verify-firefox}, cask:slack]");
        await KeyPress('r');
        await window.WaitFor("Unchecked (2)");
        await XamlHost.Ui(() =>
        {
            var after = shell.Shell!.Status;
            after.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
            after.Find("apps.cask:firefox")!.Result.Should().BeNull();
            after.Find("apps.cask:slack")!.Result.Should().BeNull();
        });
        _machine.Calls.Should().Equal(calls);
        _machine.Files[Fleet].Should().Be(snapshot);
    }

    [TestMethod]
    public async Task Reload_invalidates_a_changed_manual_tick_without_rechecking_the_other_step()
    {
        const string yaml = "manual: {login: Sign in, backup: Back up}";
        Save(yaml);
        var before = await StatusForAsync(yaml);
        await before.OpenCompositionAsync(true, null, CancellationToken.None);
        before.Find("manual.login")!.Result!.State.Should().Be(ItemState.Manual);
        var fleet = (await FleetFile.LoadAsync(_machine, _source)).State!;
        var updated = FleetFile.Serialize(fleet.Tick("manual.login", new DateOnly(2026, 1, 1)));
        _machine.WithFile(Fleet, updated);

        var after = await StatusForAsync(yaml);
        await after.RestoreCompositionAsync(before.CaptureHistory(), CancellationToken.None);
        after.Find("manual.login")!.Result.Should().BeNull();
        after.Find("manual.backup")!.Result!.State.Should().Be(ItemState.Manual);
        _machine.Files[Fleet].Should().Be(updated);
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Switching_off_brew_during_the_check_discards_results_before_recording_or_display()
    {
        Save(Apps);
        var status = await StatusForAsync(Apps);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var brew = new TaskCompletionSource<CliResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _machine.Hold(c => c.Arguments is ["bundle", "check", ..], _ =>
        {
            started.SetResult();
            return brew.Task;
        });

        var checking = status.OpenCompositionAsync(true, null, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await status.SetDisabledBackendsAsync(["brew"]);
        brew.SetResult(Results.Ok());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => checking);
        error.Message.Should().Contain("Backend settings changed");
        status.Items.Should().OnlyContain(i => i.Result == null && !i.IsBusy);
        status.IsChecking.Should().BeFalse();
        _machine.Files.Should().NotContainKey(Fleet);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Plain_fix_uses_the_probed_target_and_keeps_unchanged_checks_after_pin_review(bool pending)
    {
        var yaml = Apps + (pending ? "settings: {macos: {keyboard-repeat-delay-standard: true}}\n" : "");
        Save(yaml);
        var target = _machine.Target;
        async Task<StatusViewModel> EditAsync()
        {
            _machine.Target = target with { Session = SessionKind.Headless, SessionDetail = "Not probed", TempDirectory = "" };
            var editor = await StatusForAsync(yaml);
            _machine.Target = target;
            return editor;
        }

        var status = await EditAsync();
        _machine.Expect("/usr/bin/defaults", ["read", "NSGlobalDomain", "InitialKeyRepeat"], Results.Ok("25"));
        ReviewedChecks? checks = null;
        var shell = new ShellViewModel(status, () => { })
        {
            StartReviewedFix = (_, captured, _) => { checks = captured; return Task.CompletedTask; },
        };
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        await status.OpenCompositionAsync(true, null, CancellationToken.None);
        var initialCalls = _machine.Calls;
        initialCalls.Should().ContainSingle(c => c.Executable == "brew" && c.Arguments.Contains("bundle"));
        if (pending)
        {
            _machine.FileWritten = (path, text) =>
            {
                if (path == Path.Combine(_source, ProfileSettings.FileName) || path == Path.Combine(_source, ".chezmoiignore"))
                {
                    File.WriteAllText(path, text);
                }
            };
            var plan = await ProfileSettings.PlanAsync(_machine, _source);
            await ProfileSettings.AcceptAsync(_machine, _source, plan.ReviewHash!);
            _machine.Files.Should().NotContainKey(Fleet);
        }
        var snapshot = _machine.Files.GetValueOrDefault(Fleet);
        status.Select(status.Find("apps.cask:firefox")!);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('f'));
        checks.Should().NotBeNull(status.Message);
        var verified = new ReviewedFixResult(checks!.Review, "firefox", ItemState.Ok, checks.At.AddSeconds(1));
        var env = TuiHost.ChildEnvironment(new TuiStart(_source, FixResult: verified, PreviousChecks: checks), "request");
        string? Take(string key) => env.Remove(key, out var value) ? value : null;
        var reopened = await EditAsync();
        await reopened.OpenCompositionAsync(true, null, CancellationToken.None,
            TuiHost.TakeFixResult(Take), checks.Review, TuiHost.TakePreviousChecks(Take));

        reopened.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
        reopened.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Ok);
        if (pending)
        {
            reopened.Find(Delay)!.Result!.State.Should().Be(ItemState.Ok);
        }
        _machine.Calls.Should().Equal(initialCalls, "pin acceptance and the restart must not run more commands");
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(snapshot);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Restart_explains_failure_without_passing_command_output_to_the_child(bool snapshot)
    {
        Save(Apps);
        var status = await StatusForAsync(Apps);
        ReviewedChecks? checks = null;
        var shell = new ShellViewModel(status, () => { })
        {
            StartReviewedFix = (_, captured, _) => { checks = captured; return Task.CompletedTask; },
        };
        var first = true;
        _machine.Expect("brew", ["bundle", "check"], _ =>
        {
            if (!first)
            {
                return Results.Fail("→ Cask firefox needs to be installed.");
            }
            first = false;
            return Results.Fail("Error: permission denied for PRIVATE-SUMMARY\nPRIVATE-DETAIL");
        });
        var firefox = status.Find("apps.cask:firefox")!;
        var dropbox = status.Find("apps.cask:dropbox")!;
        await status.CheckAsync(snapshot ? null : [dropbox]);
        dropbox.Result!.State.Should().Be(ItemState.CheckFailed);
        await status.CheckAsync([firefox]);
        _machine.Files.ContainsKey(Fleet).Should().Be(snapshot);
        status.Select(firefox);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('f'));
        checks.Should().NotBeNull(status.Message);
        var env = TuiHost.ChildEnvironment(new TuiStart(_source, PreviousChecks: checks), "request");
        env.Values.Should().OnlyContain(s => !s.Contains("PRIVATE") && !s.Contains("permission denied"));
        string? Take(string key) => env.Remove(key, out var value) ? value : null;
        var reopened = await StatusForAsync(Apps);
        await reopened.OpenCompositionAsync(true, null, CancellationToken.None, fixReview: checks!.Review,
            previousChecks: TuiHost.TakePreviousChecks(Take));
        var failed = reopened.Find(dropbox.Id)!.Result!;
        failed.State.Should().Be(ItemState.CheckFailed);
        failed.Summary.Should().StartWith("Last checked ").And.Contain("permission denied");
        failed.Detail.Should().Contain("permission denied").And.Contain("Press r").And.NotContain("PRIVATE");
        _machine.Calls.Count(c => c.Arguments.Contains("bundle")).Should().Be(2);
    }

    [TestMethod]
    [DataRow(CliFailure.NotStarted, CheckFailureReason.NotStarted, "couldn't start")]
    [DataRow(CliFailure.TimedOut, CheckFailureReason.TimedOut, "didn't answer in time")]
    [DataRow(CliFailure.Canceled, CheckFailureReason.Cancelled, "check was cancelled")]
    public async Task Multi_version_failures_survive_two_plain_terminal_restarts(
        CliFailure failure, CheckFailureReason reason, string explanation)
    {
        const string yaml = Apps + "toolchains: {python: {via: mise, versions: ['3.13', '3.14'], default: '3.14'}}";
        Save(yaml);
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        _machine.Expect(c => c.Arguments is ["ls", "--global", "--json"], CliResult.Failed(failure, "", "PRIVATE"));
        var status = await StatusForAsync(yaml);
        await status.OpenCompositionAsync(true, null, CancellationToken.None);
        var toolchain = status.Find("toolchains.python")!.Result!;
        toolchain.State.Should().Be(ItemState.CheckFailed);
        toolchain.Detail!.Split('\n').Should().HaveCount(2);
        var calls = _machine.Calls;
        for (var restart = 0; restart < 2; restart++)
        {
            ReviewedChecks? checks = null;
            var shell = new ShellViewModel(status, () => { })
            {
                StartReviewedFix = (_, captured, _) => { checks = captured; return Task.CompletedTask; },
            };
            status.Select(status.Find("apps.cask:firefox")!);
            await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('f'));
            checks.Should().NotBeNull(status.Message);
            checks!.Failures!.Values.Should().Equal(reason);
            var env = TuiHost.ChildEnvironment(new TuiStart(_source, PreviousChecks: checks), "request");
            env.Values.Should().OnlyContain(value => !value.Contains("PRIVATE"));
            string? Take(string key) => env.Remove(key, out var value) ? value : null;
            status = await StatusForAsync(yaml);
            await status.OpenCompositionAsync(true, null, CancellationToken.None, fixReview: checks.Review,
                previousChecks: TuiHost.TakePreviousChecks(Take));
            var failed = status.Find("toolchains.python")!.Result!;
            failed.State.Should().Be(ItemState.CheckFailed);
            failed.Summary.Should().Contain(explanation);
            failed.Detail.Should().Contain(explanation).And.Contain("Press r");
        }
        _machine.Calls.Should().Equal(calls);
    }

    [TestMethod]
    public async Task Restart_rejects_a_changed_tick_even_when_the_review_and_other_rows_match()
    {
        const string yaml = Apps + "manual: {login: Sign in}";
        Save(yaml);
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        var status = await StatusForAsync(yaml);
        ReviewedChecks? checks = null;
        var shell = new ShellViewModel(status, () => { })
        {
            StartReviewedFix = (_, captured, _) => { checks = captured; return Task.CompletedTask; },
        };
        await status.CheckAsync([.. status.Items]);
        _machine.Files.Should().NotContainKey(Fleet);
        status.Select(status.Find("apps.cask:firefox")!);
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('f'));
        checks!.States.Should().Equal(ItemState.Ok, ItemState.Missing, ItemState.Manual);
        var ticked = new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname)).Tick("manual.login", new DateOnly(2026, 1, 1));
        _machine.WithFile(Fleet, FleetFile.Serialize(ticked));
        var reopened = await StatusForAsync(yaml);
        await reopened.OpenCompositionAsync(true, null, CancellationToken.None, fixReview: checks.Review, previousChecks: checks);
        reopened.Find("manual.login")!.Result.Should().BeNull();
        reopened.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Restart_filters_the_verified_fix_by_backend_even_without_carried_checks(bool disabled)
    {
        Save(Apps);
        var active = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        var fix = new ReviewedFixResult(active.Review, "firefox", ItemState.Ok, DateTimeOffset.UtcNow);
        var reopened = await StatusForAsync(Apps);
        if (disabled)
        {
            await reopened.SetDisabledBackendsAsync(["brew"]);
        }
        await reopened.OpenCompositionAsync(true, null, CancellationToken.None, fix, active.Review);
        (reopened.Find("apps.cask:firefox")!.Result?.State).Should().Be(disabled ? null : ItemState.Ok);
        _machine.Calls.Should().BeEmpty();
        _machine.Files.Should().NotContainKey(Fleet);
    }

    [TestMethod]
    [DataRow("edit")]
    [DataRow("remove")]
    [DataRow("host")]
    [DataRow("backend")]
    public async Task Reload_keeps_only_checks_with_the_same_inputs(string change)
    {
        Save(Apps);
        var prefs = CompositionShellTests.Preferences();
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        await using var window = await XamlHost.Open(() => new ShellWindow(_machine, _source, prefs), 150, 34);
        await window.WaitFor("Fleet snapshot up to date");
        var shell = (ShellWindow)window.Window;
        var calls = _machine.Calls.Count;
        switch (change)
        {
            case "edit":
                Save("apps: [{id: cask:dropbox, setup-check: unsafe}, cask:firefox]\n");
                break;
            case "remove":
                Save("apps: [cask:firefox]\n");
                break;
            case "host":
                _machine.Target = _machine.Target with { Hostname = "other-mac" };
                break;
            case "backend":
                prefs.Current.Status.DisabledBackends = ["brew"];
                await XamlHost.Ui(() => shell.Shell!.Status.SetDisabledBackendsAsync(["brew"])).Unwrap();
                await XamlHost.Ui(() => shell.Shell!.Status.CountOf(DisplayGroup.Missing).Should().Be(1));
                break;
        }
        await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
        await XamlHost.Ui(() =>
        {
            var status = shell.Shell!.Status;
            status.Find("apps.cask:dropbox")?.Result.Should().BeNull();
            if (change is "host" or "backend")
            {
                status.Find("apps.cask:firefox")!.Result.Should().BeNull();
                status.CheckedAgo.Should().Be("never checked");
            }
            else
            {
                status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
                if (change == "remove")
                {
                    status.Find("apps.cask:dropbox").Should().BeNull();
                }
            }
        });
        _machine.Calls.Should().HaveCount(calls);
    }

    [TestMethod]
    public async Task Reload_compares_script_contents_and_never_reuses_the_approval()
    {
        const string setting = "settings.macos.dock";
        const string scripts = "settings: {macos: {dock: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}}}\n";
        Put(".hermitcrab/settings/check.sh", "echo original");
        Put(".hermitcrab/settings/change.sh", "echo apply");
        Save(Apps);
        _machine.Expect("brew", ["bundle", "check"], Results.Ok());
        _machine.Expect(c => c.Arguments.Any(a => a.Contains("check.sh")), Results.Ok());
        await using var window = await XamlHost.Open(() => Open(), 150, 34);
        var shell = (ShellWindow)window.Window;
        await window.WaitFor("Fleet snapshot up to date");
        var snapshot = _machine.Files[Fleet];
        Save(Apps + scripts);
        await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
        await KeyPress('[');
        await window.WaitFor("Ok (2)");
        await XamlHost.Ui(() => shell.Shell!.Status.Select(shell.Shell.Status.Find(setting)!));
        await window.WaitFor("r to review the check command");
        await KeyPress('r');
        var review = Dialog(await window.WaitFor("Check dock?"), "Check dock?", "custom");
        review.Should().Contain("/bin/sh '.hermitcrab/settings/check.sh'").And.Contain("echo original")
            .And.NotContain("change.sh").And.NotContain("echo apply");
        await KeyPress('y');
        await window.WaitFor("Ok (3)");
        var calls = _machine.Calls.Count;
        Save(scripts + Apps);
        await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
        await XamlHost.Ui(() => shell.Shell!.Status.CountOf(DisplayGroup.Ok).Should().Be(3));
        Put(".hermitcrab/settings/check.sh", "echo replacement");
        await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
        await KeyPress('[');
        await window.WaitFor("Ok (2)");
        await XamlHost.Ui(() =>
        {
            var item = shell.Shell!.Status.Find(setting)!;
            item.Result.Should().BeNull();
            shell.Shell.Status.Select(item);
        });
        await KeyPress('r');
        await window.WaitFor("Check dock?");
        await KeyPress('n');
        _machine.Calls.Should().HaveCount(calls);
        _machine.Files[Fleet].Should().Be(snapshot);
    }

    [TestMethod]
    public async Task Plain_dotfiles_and_fonts_survive_package_edits_but_not_their_own_source_changes()
    {
        const string assets = "dotfiles: [.gitconfig]\nfonts: [fonts/Test.ttf]\n";
        Save(assets);
        Put("dot_gitconfig", "original");
        Put("fonts/Test.ttf", "original font");
        _machine.Expect(c => c.Arguments.Contains("status"), Results.Ok());
        await using var window = await XamlHost.Open(() => Open(), 150, 34);
        await window.WaitFor("Fleet snapshot up to date");
        var shell = (ShellWindow)window.Window;
        var calls = _machine.Calls.Count;

        Save(Apps + assets);
        await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
        await XamlHost.Ui(() =>
        {
            var status = shell.Shell!.Status;
            status.Find("dotfiles..gitconfig")!.Result!.State.Should().Be(ItemState.Ok);
            status.Find("fonts.fonts/Test.ttf")!.Result!.State.Should().Be(ItemState.Missing);
            status.CountOf(DisplayGroup.Unchecked).Should().Be(2);
        });
        Put("dot_gitconfig", "changed");
        await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
        await XamlHost.Ui(() =>
        {
            var status = shell.Shell!.Status;
            status.Find("dotfiles..gitconfig")!.Result.Should().BeNull();
            status.Find("fonts.fonts/Test.ttf")!.Result!.State.Should().Be(ItemState.Missing);
        });
        Put("fonts/Test.ttf", "new font");
        await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
        await XamlHost.Ui(() => shell.Shell!.Status.CountOf(DisplayGroup.Unchecked).Should().Be(4));
        _machine.Calls.Should().HaveCount(calls);
    }

    [TestMethod]
    public async Task Repairing_startup_and_retrying_still_checks_the_saved_source()
    {
        Save(Apps);
        var path = Path.Combine(_source, "preferences.json");
        File.WriteAllText(path, "{");
        _machine.Expect("brew", ["bundle", "check"], Results.Ok());
        await using var window = await XamlHost.Open(() => new ShellWindow(_machine, null,
            () => CompositionShellTests.Preferences(_source)), 150, 34);
        await window.WaitFor("Cannot read the saved source");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { status = new { specRepo = _source } }));
        await KeyPress('r');
        await window.WaitFor("Fleet snapshot up to date");
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
    }

    [TestMethod]
    public async Task Saved_casks_check_on_launch_show_progress_results_and_time_then_reopen_from_fleet()
    {
        Save(Apps);
        var brew = new TaskCompletionSource<CliResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _machine.Hold(c => c.Arguments is ["bundle", "check", ..], _ => brew.Task);
        await using (var window = await XamlHost.Open(() => Open(), 160, 36))
        {
            var screen = await window.WaitFor("checking…");
            screen.Find("Unchecked (2)").Should().NotBeNull();
            var shell = ((ShellWindow)window.Window).Shell!;
            await XamlHost.Ui(() =>
            {
                shell.Status.Items.Should().OnlyContain(i => i.IsBusy);
                shell.Status.CountOf(DisplayGroup.CantCheck).Should().Be(0);
            });
            var manifest = _machine.Calls.Single(c => c.Arguments.Contains("bundle")).Arguments.Last()["--file=".Length..];
            _machine.Files[manifest].Should().Be("cask \"dropbox\"\ncask \"firefox\"\n");
            brew.SetResult(Results.Fail("→ Cask dropbox needs to be installed."));
            screen = await window.WaitFor("Fleet snapshot up to date");
            foreach (var text in new[] { "Missing (1)", "Ok (1)", "r check item", "R check all", "S set up machine", "s ago" })
            {
                screen.Find(text).Should().NotBeNull(screen.Dump());
            }
            screen.Find("never checked").Should().BeNull();
            await XamlHost.Ui(() =>
            {
                shell.Overlay.Should().Be(Overlay.None);
                shell.Status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Missing);
                shell.Status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Ok);
                shell.Status.Items.Should().OnlyContain(i => !i.IsBusy);
            });
            await KeyPress('R');
            await window.WaitFor(_ => _machine.Calls.Count(c => c.Arguments.Contains("bundle")) == 2, "second check without review");
        }

        var calls = _machine.Calls.Count;
        await using var reopened = await XamlHost.Open(() => Open(false), 150, 34);
        await reopened.WaitFor("Missing (1)");
        await reopened.WaitFor("s ago");
        _machine.Calls.Should().HaveCount(calls);
    }

    [TestMethod]
    public async Task Off_starts_unchecked_and_r_checks_only_one_without_replacing_the_snapshot()
    {
        Save(Apps);
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("Error: unavailable"));
        await using var window = await XamlHost.Open(() => Open(false), 150, 34);
        await window.WaitFor("Unchecked (2)");
        await window.WaitFor("never checked");
        _machine.Calls.Should().BeEmpty();
        await KeyPress('r');
        await window.WaitFor("Fleet snapshot unchanged");
        await window.WaitFor("Unchecked (1)");
        await window.WaitFor("Can't check here (1)");
        await window.WaitFor("s ago");
        _machine.Files.Should().NotContainKey(Fleet);
        await KeyPress('v');
        await window.WaitFor("⊘ 1 · Unchecked 1");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Disabled_brew_skips_only_its_own_saved_rows(bool check)
    {
        const string yaml = """
            apps: [cask:firefox]
            settings: {macos: {dock: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}}}
            """;
        Put(".hermitcrab/settings/check.sh", "echo check");
        Put(".hermitcrab/settings/change.sh", "echo apply");
        Save(yaml);
        var snapshot = FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname))
        {
            CheckedAt = DateTimeOffset.UtcNow.AddHours(-1),
            Results = new Dictionary<string, RecordedResult>
            {
                ["firefox"] = new(ItemState.Missing), ["dock"] = new(ItemState.Ok),
            },
        });
        _machine.WithFile(Fleet, snapshot);
        var editor = await Workspace.LoadForEditingAsync(_machine, _source, yaml);
        var status = new StatusViewModel(editor.Workspace!, ImmediateDispatcher.Instance, TimeProvider.System);
        await status.SetDisabledBackendsAsync(["brew"]);
        await status.OpenCompositionAsync(check, null, CancellationToken.None);

        (status.Find("apps.cask:firefox")!.Result?.State).Should().Be(check ? ItemState.CantCheckHere : null);
        status.Find("settings.macos.dock")!.Result!.State.Should().Be(ItemState.Ok);
        status.CheckedAgo.Should().NotBe("never checked");
        _machine.Calls.Should().BeEmpty();
        _machine.Files[Fleet].Should().Be(snapshot);
    }

    [TestMethod]
    public async Task Disabled_brew_reports_the_reason_without_running_or_handing_over()
    {
        Save(Apps);
        await using var window = await XamlHost.Open(() => Open(true, "brew"));
        await window.WaitFor("Can't check here (2)");
        await KeyPress('S');
        await window.WaitFor("Turn on brew");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Consent_shows_controls_and_following_script_lines_in_save_details_and_check_review()
    {
        const string yaml = """
            settings:
              macos:
                dock-autohide: true
                custom: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}
            """;
        Put(".hermitcrab/settings/check.sh", "#\u001b]\r\n\techo visible-after-control\r\n#\u202eend\rtail");
        Put(".hermitcrab/settings/change.sh", "echo separate-apply");
        await PrepareSettingsAsync(yaml, null);
        await using var window = await XamlHost.Open(() => Open(false));
        await window.WaitFor("Unchecked (2)");
        await SelectFromItemsAsync(window, "settings.macos.custom");
        await KeyPress('r');
        await window.WaitFor("Save setting instructions?");
        await KeyPress('i');
        var details = Dialog(await window.WaitFor("i less"), "Save setting instructions?", "controls-save");
        details.Should().Contain("echo separate-apply");
        await KeyPress('y');
        var check = Dialog(await window.WaitFor("Check custom?"), "Check custom?", "controls-check");
        check.Should().NotContain("echo separate-apply");
        foreach (var dialog in new[] { details, check })
        {
            dialog.Should().Contain("#<U+001B>]").And.Contain("    echo visible-after-control")
                .And.Contain("#<U+202E>end<U+000D>tail").And.NotContain("<U+0009>");
            dialog.Split("<U+000D>").Should().HaveCount(2, "only the lone carriage return needs a marker");
        }
        await KeyPress('n');
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Single_custom_check_wraps_and_scrolls_without_other_scripts_or_templates()
    {
        Save("""
            settings:
              macos:
                dock: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}
            dotfiles: [~/.zshrc]
            """);
        Put("dot_zshrc.tmpl", "unrelated template");
        Put(".hermitcrab/settings/check.sh", "echo " + new string('x', 120) + " wrapped-end\n" +
            string.Concat(Enumerable.Repeat("echo line\n", 6)) + "echo last-command");
        Put(".hermitcrab/settings/change.sh", "echo unwanted");
        await using var window = await XamlHost.Open(() => Open(false), 100, 14);
        await window.WaitFor(_ => XamlHost.Ui(() => ((ShellWindow)window.Window).Shell?.Status.Find("settings.macos.dock") != null).Result,
            "custom setting loaded");
        await SelectFromItemsAsync(window, "settings.macos.dock");
        await KeyPress('r');
        var review = Dialog(await window.WaitFor("Check dock?"), "Check dock?", "long");
        review.Should().Contain("wrapped-end").And.NotContain("last-command");
        await XamlHost.Ui(() =>
        {
            var lines = ((ShellWindow)window.Window).Shell!.Question!.Review;
            string.Join('\n', lines).Should().NotContain("unrelated template").And.NotContain("unwanted");
            window.Console.Press(Key.PageDown);
        });
        await window.WaitFor("last-command");
        await KeyPress('n');
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Checking_one_plain_dotfile_reviews_other_templates_but_no_setting_scripts()
    {
        const string yaml = """
            dotfiles: [~/.gitconfig, ~/.zshrc]
            settings: {macos: {dock: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}}}
            """;
        Save(yaml);
        Put("dot_gitconfig", "plain");
        Put("dot_zshrc.tmpl", "template body");
        Put(".hermitcrab/settings/check.sh", "echo unrelated");
        Put(".hermitcrab/settings/change.sh", "echo apply");
        var status = await StatusForAsync(yaml);
        var shell = new ShellViewModel(status, () => { });
        await status.CheckAsync([status.Items.Single(i => i.Item.Item.Path == "~/.gitconfig")]);
        shell.Question!.Title.Should().Be("Check ~/.gitconfig?");
        string.Join('\n', shell.Question.Review).Should().Contain("dot_zshrc.tmpl").And.Contain("template body")
            .And.Contain("Templates can run commands").And.NotContain("echo unrelated").And.NotContain("echo apply");
        Put("dot_zshrc.tmpl", "changed");
        await shell.HandleKeyAsync(HermitCrab.Ui.Shell.KeyPress.Of('y'));
        status.Message.Should().Contain("Review the selection again");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Mixed_launch_reads_only_the_trusted_preference_and_keeps_command_review_scoped()
    {
        const string yaml = SavedApps + """
            settings:
              macos:
                dock-autohide: true
                keyboard-repeat-delay-standard: true
                custom: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}
            """;
        Put(".hermitcrab/settings/check.sh", "echo check-custom");
        Put(".hermitcrab/settings/change.sh", "echo change-custom");
        await PrepareSettingsAsync(yaml, yaml);
        var path = Path.Combine(_source, ProfileSettings.FileName);
        var changed = _machine.Files[path].Replace("defaults read com.apple.dock", "echo review-me && defaults read com.apple.dock");
        Put(ProfileSettings.FileName, changed);
        await using var window = await XamlHost.Open(() => Open(true, "brew"), 160, 38);
        await window.WaitFor("3 of 5 items checked");
        var shell = ((ShellWindow)window.Window).Shell!;
        await XamlHost.Ui(() =>
        {
            shell.Overlay.Should().Be(Overlay.None);
            shell.Status.Find(Delay)!.Result!.State.Should().Be(ItemState.Ok);
            shell.Status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.CantCheckHere);
            shell.Status.Find("settings.macos.dock-autohide")!.Result.Should().BeNull();
            shell.Status.Find("settings.macos.custom")!.Result.Should().BeNull();
        });
        _machine.Calls.Should().ContainSingle().Which.Executable.Should().Be("/usr/bin/defaults");
        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find("settings.macos.custom")!));
        await KeyPress('r');
        await window.WaitFor("Check custom?");
        await XamlHost.Ui(() => string.Join('\n', shell.Question!.Review).Should().Contain("check-custom")
            .And.NotContain("review-me").And.NotContain("InitialKeyRepeat").And.NotContain("change-custom"));
        await KeyPress('n');
        await window.WaitFor("Nothing changed.");
        await KeyPress('R');
        await window.WaitFor("Check all 5 items?");
        await XamlHost.Ui(() => string.Join('\n', shell.Question!.Review).Should().Contain("check-custom")
            .And.Contain("review-me").And.Contain("InitialKeyRepeat").And.NotContain("change-custom"));
        await KeyPress('n');
        await window.WaitFor("Nothing changed.");
        _machine.Calls.Should().ContainSingle();
        _machine.Files[path].Should().Be(changed);
        _machine.Files.Should().NotContainKey(Fleet);
    }

    [TestMethod]
    public async Task Safe_checks_in_a_mixed_source_never_stage_or_run_commands_or_templates()
    {
        Save("""
            apps: [cask:dropbox, {id: cask:firefox, setup-check: verify-browser, setup-launch: start-browser}]
            dotfiles: [~/.zshrc]
            settings:
              macos:
                dock: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/change.sh}
            """);
        Directory.CreateDirectory(Path.Combine(_source, ".hermitcrab/settings"));
        foreach (var file in new[] { "dot_zshrc.tmpl", ".hermitcrab/settings/check.sh", ".hermitcrab/settings/change.sh" })
        {
            File.WriteAllText(Path.Combine(_source, file), "echo sentinel");
            _machine.WithFile(_source + "/" + file, "echo sentinel");
        }
        string[] staged = [];
        _machine.Expect("brew", ["bundle", "check"], request =>
        {
            staged = [.. _machine.Files.Keys.Where(k => k.StartsWith(request.WorkingDirectory!, StringComparison.Ordinal))];
            return Results.Ok();
        });
        await using var window = await XamlHost.Open(() => Open(), 150, 34);
        await window.WaitFor("1 of 4 items checked");
        staged.Should().NotBeEmpty().And.OnlyContain(path => path.EndsWith("Brewfile") || path.EndsWith(".chezmoiignore"));
        _machine.Files.Should().NotContainKey(Fleet);
        await window.WaitFor("Unchecked (3)");
        await KeyPress('R');
        var review = Dialog(await window.WaitFor("Check all 4 items?"), "Check all 4 items?", "mixed");
        review.Should().Contain("Templates can run commands").And.Contain("dot_zshrc.tmpl")
            .And.Contain("verify-browser").And.Contain("check.sh").And.Contain("echo sentinel")
            .And.NotContain("start-browser").And.NotContain("change.sh");
        await KeyPress('n');
        _machine.Calls.Should().OnlyContain(c => c.Executable == "brew" || c.Executable == "/bin/sh" && c.Arguments.Contains("brew"));
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
        await KeyPress('R');
        await window.WaitFor("Check all 4 items?");
        await KeyPress('y');
        await window.WaitFor("Fleet snapshot up to date");
        _machine.Calls.Should().Contain(c => c.Arguments.Any(a => a.Contains("verify-browser")));
        _machine.Calls.Should().Contain(c => c.Arguments.Any(a => a.Contains("check.sh")));
        _machine.Calls.Should().NotContain(c => c.Arguments.Any(a => a.Contains("start-browser") || a.Contains("change.sh")));
    }

    [TestMethod]
    [DataRow("profiles: {first: {cli: [git]}, work: {cli: [ripgrep]}}")]
    [DataRow("groups: {common: {cli: [ripgrep]}}\nprofiles: {first: {cli: [git]}, work: {includes: [common]}}")]
    public async Task Launch_uses_the_assignment_and_browsing_never_probes(string yaml)
    {
        Save(yaml);
        ProfileGeneration.Write(ProfileGeneration.PlanEdit(_source, yaml, yaml));
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Formula ripgrep needs to be installed."));
        await using (var unassigned = await XamlHost.Open(() => Open()))
        {
            await unassigned.WaitFor("cli.git");
            _machine.Calls.Should().BeEmpty();
        }
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "work");
        await MachineAssignment.SaveAsync(_machine, plan, plan.Review);
        await using var window = await XamlHost.Open(() => Open());
        await window.WaitFor("Missing (1)");
        await window.WaitFor("cli.ripgrep");
        var calls = _machine.Calls.Count;
        await KeyPress('P');
        await window.WaitFor("Preview profile");
        await KeyPress('1');
        await window.WaitFor("cli.git");
        await KeyPress('R');
        await window.WaitFor("differs from this preview");
        _machine.Calls.Should().HaveCount(calls);
    }

    [TestMethod]
    public async Task A_source_change_during_launch_discards_results_and_blocks_setup()
    {
        Save(Apps);
        _machine.Expect("brew", ["bundle", "check"], _ =>
        {
            _machine.WithFile(Spec, Apps + "# changed");
            return Results.Ok();
        });
        await using var window = await XamlHost.Open(() => Open());
        await window.WaitFor("Checks paused");
        await window.WaitFor("Unchecked (2)");
        await KeyPress('S');
        await window.WaitFor("Save or reload");
        _machine.Files.Should().NotContainKey(Fleet);
    }

    [TestMethod]
    public async Task Profile_setup_releases_the_editor_to_the_pane_and_returns_to_status()
    {
        const string yaml = "profiles: {work: {manual: {login: Sign in}}}";
        Save(yaml);
        ProfileGeneration.Write(ProfileGeneration.PlanEdit(_source, yaml, yaml));
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "work");
        await MachineAssignment.SaveAsync(_machine, plan, plan.Review);
        await using var window = await CompositionShellTests.OpenAdvanced(() => Open(false), 140, 34);
        var shell = (ShellWindow)window.Window;
        HandoffRequest? request = null;
        await XamlHost.Ui(() =>
        {
            shell.Work.PaneTurnedOff = () => false;
            shell.Work.Command = (path, result) =>
            {
                request = HandoffFile.Take(path).Request;
                PaneResultFile.Write(result, new TuiStart(_source, "Setup declined."));
                return ("/bin/sh", ["-c", "exit 1"]);
            };
        });
        await KeyPress('[');
        await window.WaitFor("Active profile unchanged · work");
        await KeyPress('a');
        await window.WaitFor("c Check");
        await KeyPress('a');
        await window.WaitFor("y Confirm");
        await KeyPress('y');
        await window.WaitFor("exited 1");
        request!.SetupReview.Should().NotBeNullOrEmpty();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Setup declined.");
        await window.WaitFor("manual.login");
        shell.Shell!.View.Should().Be(ShellView.Status);
    }

    [TestMethod]
    public async Task A_stale_fix_review_after_restart_loads_the_saved_snapshot_without_applying_the_returned_result()
    {
        Save(Apps);
        var assignment = await MachineAssignment.PlanAsync(_machine, _source);
        var old = await ProfileProvisioning.ReviewAsync(_machine, assignment);
        var saved = FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname))
        {
            CheckedAt = DateTimeOffset.UtcNow.AddHours(-1),
            Results = new Dictionary<string, RecordedResult>
            {
                ["firefox"] = new(ItemState.Missing), ["dropbox"] = new(ItemState.Ok),
            },
        });
        _machine.WithFile(Fleet, saved);
        var changed = Apps + "# edited while the pane was open\n";
        Save(changed);
        var editor = await Workspace.LoadForEditingAsync(_machine, _source, changed);
        var status = new StatusViewModel(editor.Workspace!, ImmediateDispatcher.Instance, TimeProvider.System);
        var result = new ReviewedFixResult(old.Review, "firefox", ItemState.Ok, DateTimeOffset.UtcNow);
        await status.OpenCompositionAsync(true, null, CancellationToken.None, result, old.Review);
        status.Find("apps.cask:firefox")!.Result!.State.Should().Be(ItemState.Missing);
        status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
        _machine.Calls.Should().BeEmpty();
        _machine.Files[Fleet].Should().Be(saved);
    }

    [TestMethod]
    [DataRow("cancel")]
    [DataRow("success")]
    [DataRow("older")]
    [DataRow("newer")]
    [DataRow("changed")]
    [DataRow("unverified")]
    [DataRow("other-user")]
    [DataRow("mixed-times")]
    public async Task Plain_terminal_fixes_keep_only_current_checks_across_restart(string outcome)
    {
        const string yaml = "apps: [cask:firefox, {id: cask:dropbox, setup-check: verify-dropbox}, cask:slack]";
        Save(yaml);
        void SaveFleet(DateTimeOffset at, ItemState dropbox = ItemState.Ok) =>
            _machine.WithFile(Fleet, FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname))
            {
                CheckedAt = at,
                Results = new Dictionary<string, RecordedResult>
                {
                    ["firefox"] = new(ItemState.Ok), ["dropbox"] = new(dropbox), ["slack"] = new(ItemState.Missing),
                },
            }));
        if (outcome is "older" or "mixed-times")
        {
            SaveFleet(DateTimeOffset.UtcNow.AddDays(-3));
        }
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        HandoffRequest request;
        await using (var window = await XamlHost.Open(() => Open(true), 150, 34))
        {
            await window.WaitFor("2 of 3 items checked");
            var shell = (ShellWindow)window.Window;
            await XamlHost.Ui(() =>
            {
                var status = shell.Shell!.Status;
                if (outcome == "older")
                {
                    status.Find("apps.cask:dropbox")!.Result!.Summary.Should().Be("Last checked 3d ago.");
                }
                status.Select(status.Find("apps.cask:firefox")!);
                shell.Work.PaneTurnedOff = () => true;
            });
            await KeyPress('f');
            request = (await XamlHost.Ui(() => TuiHost.Requested))!;
        }

        request.Fix!.Source.Should().Be(_source);
        var review = request.Fix.Review!;
        var checks = request.PreviousChecks!;
        checks.Review.Should().Be(review);
        if (outcome is not ("older" or "mixed-times"))
        {
            _machine.Files.Should().NotContainKey(Fleet);
        }
        if (outcome == "mixed-times")
        {
            // Newer than the carried Dropbox row, older than the fresh built-in cask checks.
            SaveFleet(checks.At.AddHours(-1), ItemState.Missing);
        }
        if (outcome is "newer" or "changed" or "unverified")
        {
            SaveFleet(checks.At.AddHours(outcome == "newer" ? 1 : -1));
        }
        var snapshot = _machine.Files.GetValueOrDefault(Fleet);
        var current = outcome == "changed" ? yaml + "\n# edited" : yaml;
        Save(current);
        if (outcome == "other-user")
        {
            _machine.Target = _machine.Target with { User = "other" };
        }
        var verified = outcome == "success" ? new ReviewedFixResult(review, "firefox", ItemState.Ok, checks.At.AddSeconds(1)) : null;
        var start = new TuiStart(_source, FixResult: verified, FixReview: review, PreviousChecks: checks,
            UnverifiedItems: outcome == "unverified" ? ["firefox"] : null);
        var env = TuiHost.ChildEnvironment(start, "request");
        var expected = env.Keys.ToArray();
        var reads = new List<string>();
        string? Take(string key)
        {
            reads.Add(key);
            return env.Remove(key, out var value) && value.Length > 0 ? value : null;
        }

        await using var child = await XamlHost.Open(() =>
            TuiHost.RunChild(_source, TuiHost.TakeDiscovery(Take), Take, () => Open(true)), 150, 34);
        try
        {
            reads.Should().BeEquivalentTo(expected, "each child variable must be consumed exactly once");
            env.Should().BeEmpty();
            await child.WaitFor(outcome switch
            {
                "other-user" => "Unchecked (3)",
                "mixed-times" => "Missing (2)",
                "success" or "unverified" => "Ok (2)",
                _ => "Missing (1)",
            });
            var shell = (ShellWindow)child.Window;
            var useFleet = outcome is "newer" or "changed";
            ItemState? firefox = outcome is "unverified" or "other-user" ? null
                : useFleet || verified is not null ? ItemState.Ok : ItemState.Missing;
            ItemState? slack = outcome == "other-user" ? null : useFleet ? ItemState.Missing : ItemState.Ok;
            void AssertRows()
            {
                var status = shell.Shell!.Status;
                (status.Find("apps.cask:firefox")!.Result?.State).Should().Be(firefox);
                (status.Find("apps.cask:slack")!.Result?.State).Should().Be(slack);
                var dropbox = status.Find("apps.cask:dropbox")!.Result;
                (dropbox?.State).Should().Be(snapshot is null ? null : outcome == "mixed-times" ? ItemState.Missing : ItemState.Ok);
                if (outcome == "older")
                {
                    dropbox!.Summary.Should().Be("Last checked 3d ago.");
                }
            }
            await XamlHost.Ui(AssertRows);

            Save(current + "\nmanual: {task: Read}\n");
            await XamlHost.Ui(() => shell.Shell!.ReloadSpec!()).Unwrap();
            await XamlHost.Ui(AssertRows);
        }
        finally
        {
            // The headless windows share a process. Clear child state before releasing the window.
            await XamlHost.Ui(() => TuiHost.RunChild(null, null, _ => null, () => 0));
        }
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(snapshot);
    }

    [TestMethod]
    [DataRow(false, "full")]
    [DataRow(true, "full")]
    [DataRow(false, "none")]
    [DataRow(true, "none")]
    [DataRow(true, "older")]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Missing_firefox_goes_straight_to_the_pane_and_never_replays_launch_checks(bool cancel, string snapshotKind)
    {
        Save(snapshotKind == "full" ? Apps :
            "apps: [cask:dropbox, cask:firefox, {id: cask:slack, setup-check: verify-slack}]");
        if (snapshotKind == "older")
        {
            _machine.WithFile(Fleet, FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname))
            {
                CheckedAt = DateTimeOffset.UtcNow.AddHours(-2),
                Results = new Dictionary<string, RecordedResult>
                {
                    ["firefox"] = new(ItemState.Ok), ["dropbox"] = new(ItemState.Missing), ["slack"] = new(ItemState.Ok),
                },
            }));
        }
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask firefox needs to be installed."));
        await using var window = await XamlHost.Open(() => Open(true), 150, 34);
        await window.WaitFor(snapshotKind == "full" ? "Fleet snapshot up to date" : "2 of 3 items checked");
        var snapshot = _machine.Files.GetValueOrDefault(Fleet);
        var shell = (ShellWindow)window.Window;
        var status = shell.Shell!.Status;
        HandoffFix? sent = null;
        var lead = cancel ? "Cancelled. Nothing changed." : "Firefox installed and verified.";
        await XamlHost.Ui(() =>
        {
            status.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
            var firefox = status.Find("apps.cask:firefox")!;
            firefox.Result!.State.Should().Be(ItemState.Missing);
            status.Select(firefox);
            shell.Work.PaneTurnedOff = () => false;
            shell.Work.Command = (path, result) =>
            {
                sent = HandoffFile.Take(path).Request!.Fix!;
                var verified = cancel ? null : new ReviewedFixResult(sent.Review!, "firefox", ItemState.Ok, DateTimeOffset.UtcNow);
                PaneResultFile.Write(result, new TuiStart(_source, lead, FixResult: verified, FixDeclined: cancel));
                return ("/bin/sh", ["-c", cancel ? "exit 1" : "exit 0"]);
            };
        });
        await KeyPress('f');
        var screen = await window.WaitFor(cancel ? "exited 1" : "exited 0");
        screen.Find("Install Firefox").Should().NotBeNull(screen.Dump());
        sent!.Source.Should().Be(_source);
        sent.Items.Should().Equal("firefox");
        sent.Review.Should().NotBeNullOrEmpty();
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor(lead);
        await window.WaitFor(cancel ? "Missing (1)" : "Ok (2)");
        await XamlHost.Ui(() =>
        {
            var returned = shell.Shell!.Status;
            returned.Find("apps.cask:firefox")!.Result!.State.Should().Be(cancel ? ItemState.Missing : ItemState.Ok);
            returned.Find("apps.cask:dropbox")!.Result!.State.Should().Be(ItemState.Ok);
            if (snapshotKind != "full")
            {
                (returned.Find("apps.cask:slack")!.Result?.State).Should().Be(snapshotKind == "older" ? ItemState.Ok : null);
            }
        });
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
        _machine.Files.GetValueOrDefault(Fleet).Should().Be(snapshot);
    }

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(true, false, true)]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Fix_returns_the_verified_state_without_replaying_commands_or_replacing_the_snapshot(
        bool guarded, bool stale, bool declined)
    {
        Save(guarded ? "apps: [{id: cask:dropbox, setup-check: verify-browser}]" : "apps: [cask:dropbox]");
        var snapshot = FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname))
        {
            CheckedAt = DateTimeOffset.UtcNow.AddHours(-2),
            Results = new Dictionary<string, RecordedResult> { ["dropbox"] = new(ItemState.Missing) },
        });
        _machine.WithFile(Fleet, snapshot);
        await using var window = await XamlHost.Open(() => Open(check: guarded), 150, 34);
        await window.WaitFor("Missing (1)");
        var shell = (ShellWindow)window.Window;
        await XamlHost.Ui(() =>
        {
            shell.Work.PaneTurnedOff = () => false;
            shell.Work.Command = (path, result) =>
            {
                var fix = HandoffFile.Take(path).Request!.Fix!;
                var verified = declined ? null : new ReviewedFixResult(stale ? "old" : fix.Review!, fix.Items.Single(),
                    ItemState.Ok, DateTimeOffset.UtcNow);
                PaneResultFile.Write(result, new TuiStart(_source, "Returned from fix.", FixResult: verified, FixDeclined: declined));
                return ("/bin/sh", ["-c", declined ? "exit 1" : "exit 0"]);
            };
        });
        await KeyPress('f');
        if (guarded)
        {
            await window.WaitFor("Fix apps.cask:dropbox?");
            await KeyPress('y');
        }
        await window.WaitFor(declined ? "exited 1" : "exited 0");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("Returned from fix.");
        await window.WaitFor(declined ? "Missing (1)" : stale ? "Unchecked (1)" : "Ok (1)");
        _machine.Files[Fleet].Should().Be(snapshot);
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("decline")]
    [DataRow("stop")]
    [DataRow("error")]
    [DataRow("finish")]
    [DataRow("fix")]
    [DataRow("fix-interrupted")]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Reviewed_actions_use_the_pane_and_return_to_the_same_status(string outcome)
    {
        Save(Apps);
        _machine.Expect("brew", ["bundle", "check"], Results.Fail("→ Cask dropbox needs to be installed."));
        await using var window = await XamlHost.Open(() => Open(), 150, 34);
        await window.WaitFor("Missing (1)");
        var shell = (ShellWindow)window.Window;
        var expected = await ProfileProvisioning.ReviewAsync(_machine, await MachineAssignment.PlanAsync(_machine, _source));
        HandoffRequest? request = null;
        var fixing = outcome is "fix" or "fix-interrupted";
        var script = outcome switch
        {
            "fix-interrupted" => "exit 7",
            "stop" => "trap 'exit 143' TERM; echo ready; read -r answer",
            "error" => "exit 4",
            "decline" => "echo 'Check before setup?'; read -r answer; exit 1",
            _ => "exit 0",
        };
        await XamlHost.Ui(() =>
        {
            shell.Work.PaneTurnedOff = () => false;
            shell.Work.Command = (path, result) =>
            {
                request = HandoffFile.Take(path).Request;
                if (outcome is not ("stop" or "error" or "fix-interrupted"))
                {
                    PaneResultFile.Write(result, new TuiStart(_source, outcome == "decline" ? "Nothing changed." : "Finished."));
                }
                return ("/bin/sh", ["-c", script]);
            };
        });
        if (fixing)
        {
            await KeyPress('f');
            await window.WaitFor("Install Dropbox");
        }
        else
        {
            await KeyPress('S');
        }
        if (outcome == "stop")
        {
            await window.WaitFor("ready");
            await XamlHost.Ui(() => window.Console.Press(Key.None));
            await window.WaitFor("stop it? y stops it");
            await KeyPress('y');
        }
        if (outcome == "decline")
        {
            await window.WaitFor("Check before setup?");
            await KeyPress('n');
            await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        }
        var screen = await window.WaitFor("exited ");
        if (fixing)
        {
            request!.Fix!.Review.Should().Be(expected.Review);
            request.Fix.Items.Should().Equal("dropbox");
        }
        else
        {
            screen.Find("Set up this machine").Should().NotBeNull();
            request!.SetupReview.Should().Be(expected.Review);
            request.SetupSource.Should().Be(_source);
        }
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor(outcome switch
        {
            "error" => "exit code 4",
            "fix-interrupted" => "exit code 7",
            "stop" => "stopped",
            "decline" => "Nothing changed.",
            _ => "Finished.",
        });
        if (fixing)
        {
            // The pane exited without a verified result. Only the untouched row is known.
            await window.WaitFor("Unchecked (1)");
            await window.WaitFor("Ok (1)");
            await XamlHost.Ui(() => shell.Shell!.Status.Find("apps.cask:dropbox")!.Result.Should().BeNull());
            _machine.Calls.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
        }
        else
        {
            await window.WaitFor("Missing (1)");
        }
        await KeyPress(']');
        await window.WaitFor("[2] hermitcrab.yaml");
    }
}
