using Avalonia.Input;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class CompositionStatusTests
{
    private const string Apps = "apps: [cask:dropbox, cask:firefox]\n";
    private readonly string _source = Directory.CreateTempSubdirectory("hc-status-").FullName;
    private readonly FakeTransport _machine = new();
    private string Spec => Path.Combine(_source, SpecLoader.FileName);
    private string Fleet => FleetFile.PathFor(_source, _machine.Target);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_source, true);

    private void Save(string yaml)
    {
        File.WriteAllText(Spec, yaml);
        _machine.WithFile(Spec, yaml);
    }

    private ShellWindow Open(bool? check = null, params string[] disabled)
    {
        var prefs = CompositionShellTests.Preferences(check: check);
        prefs.Current.Status.DisabledBackends = disabled;
        return new ShellWindow(_machine, _source, prefs);
    }

    private static Task KeyPress(char key) => XamlHost.Ui(() => XamlHost.Console.Type(key));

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
        await window.WaitFor("Run check commands or templates?");
        await KeyPress('n');
        _machine.Calls.Should().OnlyContain(c => c.Executable == "brew" || c.Executable == "/bin/sh" && c.Arguments.Contains("brew"));
        _machine.Calls.Should().ContainSingle(c => c.Arguments.Contains("bundle"));
        await KeyPress('R');
        await window.WaitFor("Run check commands or templates?");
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
    [DataRow("cancel")]
    [DataRow("success")]
    [DataRow("older")]
    [DataRow("newer")]
    [DataRow("changed")]
    public async Task Plain_terminal_fixes_keep_only_current_checks_across_restart(string outcome)
    {
        const string yaml = "apps: [cask:firefox, {id: cask:dropbox, setup-check: verify-dropbox}, cask:slack]";
        Save(yaml);
        void SaveFleet(DateTimeOffset at) =>
            _machine.WithFile(Fleet, FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname))
            {
                CheckedAt = at,
                Results = new Dictionary<string, RecordedResult>
                {
                    ["firefox"] = new(ItemState.Ok), ["dropbox"] = new(ItemState.Ok), ["slack"] = new(ItemState.Missing),
                },
            }));
        if (outcome == "older")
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
        if (outcome != "older")
        {
            _machine.Files.Should().NotContainKey(Fleet);
        }
        if (outcome is "newer" or "changed")
        {
            SaveFleet(checks.At.AddHours(outcome == "newer" ? 1 : -1));
        }
        var snapshot = _machine.Files.GetValueOrDefault(Fleet);
        var current = outcome == "changed" ? yaml + "\n# edited" : yaml;
        Save(current);
        var verified = outcome == "success" ? new ReviewedFixResult(review, "firefox", ItemState.Ok, checks.At.AddSeconds(1)) : null;
        var start = new TuiStart(_source, FixResult: verified, FixReview: review, PreviousChecks: checks);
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
            await child.WaitFor(verified is null ? "Missing (1)" : "Ok (2)");
            await XamlHost.Ui(() =>
            {
                var reopened = ((ShellWindow)child.Window).Shell!.Status;
                var useFleet = outcome is "newer" or "changed";
                reopened.Find("apps.cask:firefox")!.Result!.State.Should().Be(useFleet || verified is not null ? ItemState.Ok : ItemState.Missing);
                reopened.Find("apps.cask:slack")!.Result!.State.Should().Be(useFleet ? ItemState.Missing : ItemState.Ok);
                var dropbox = reopened.Find("apps.cask:dropbox")!.Result;
                (dropbox?.State).Should().Be(snapshot is null ? null : ItemState.Ok);
                if (outcome == "older")
                {
                    dropbox!.Summary.Should().Be("Restored from the previous session.");
                }
            });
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
                PaneResultFile.Write(result, new TuiStart(_source, lead, FixResult: verified));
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
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Fix_returns_the_verified_state_without_replaying_commands_or_replacing_the_snapshot(bool guarded, bool stale)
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
                var verified = new ReviewedFixResult(stale ? "old" : fix.Review!, fix.Items.Single(), ItemState.Ok, DateTimeOffset.UtcNow);
                PaneResultFile.Write(result, new TuiStart(_source, "Returned from fix.", FixResult: verified));
                return ("/bin/sh", ["-c", "exit 0"]);
            };
        });
        await KeyPress('f');
        if (guarded)
        {
            await window.WaitFor("Fix apps.cask:dropbox?");
            await KeyPress('y');
        }
        await window.WaitFor("exited 0");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("Returned from fix.");
        await window.WaitFor(stale ? "Missing (1)" : "Ok (1)");
        _machine.Files[Fleet].Should().Be(snapshot);
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("decline")]
    [DataRow("stop")]
    [DataRow("error")]
    [DataRow("finish")]
    [DataRow("fix")]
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
        var script = outcome switch
        {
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
                if (outcome is not ("stop" or "error"))
                {
                    PaneResultFile.Write(result, new TuiStart(_source, outcome == "decline" ? "Nothing changed." : "Finished."));
                }
                return ("/bin/sh", ["-c", script]);
            };
        });
        if (outcome == "fix")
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
        if (outcome == "fix")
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
            "stop" => "stopped",
            "decline" => "Nothing changed.",
            _ => "Finished.",
        });
        await window.WaitFor("Missing (1)");
        await KeyPress(']');
        await window.WaitFor("[2] hermitcrab.yaml");
    }
}
