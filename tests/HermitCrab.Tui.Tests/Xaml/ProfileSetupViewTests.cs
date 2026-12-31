using Avalonia.Input;
using Avalonia.Input.Raw;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class ProfileSetupViewTests
{
    private const string Yaml = """
        groups:
          home: {manual: {login: Personal account}}
          work: {manual: {login: Office account}}
        profiles:
          personal: {includes: [home]}
          office: {includes: [work]}
        """;
    private readonly string _source = Directory.CreateTempSubdirectory("hc-setup-").FullName;
    private readonly FakeTransport _machine = new();

    [TestInitialize]
    public void Prepare()
    {
        File.WriteAllText(Path.Combine(_source, SpecLoader.FileName), Yaml);
        _machine.WithFile(_source + "/" + SpecLoader.FileName, Yaml);
        ProfileGeneration.Write(ProfileGeneration.PlanEdit(_source, Yaml, Yaml));
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_source, true);

    private ShellWindow Open() => new(_machine, _source, CompositionShellTests.Preferences(check: false));

    [TestMethod]
    [DataRow(50, 22)]
    [DataRow(150, 36)]
    public async Task Browsing_office_on_personal_keeps_active_status_and_never_checks(int width, int height)
    {
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "personal");
        await MachineAssignment.SaveAsync(_machine, plan, plan.Review);
        var before = _machine.Files;
        await using var window = await CompositionShellTests.OpenAdvanced(Open, checked((ushort)width), checked((ushort)height));
        await window.WaitFor("Preview · personal");
        await XamlHost.Ui(() => window.Console.Press(Key.Right));
        await window.WaitFor("Preview · office");
        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor("Active profile unchanged · personal");
        await window.WaitFor("Personal account");
        await XamlHost.Ui(() => window.Console.Type('a'));
        await window.WaitFor("Selection · office");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("Active profile unchanged · personal");
        _machine.Files.Should().BeEquivalentTo(before);
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Profile_panel_skips_disabled_brew_checks_and_refuses_setup_after_confirmation()
    {
        var yaml = Yaml.Replace("manual: {login: Personal account}", "cli: [ripgrep]", StringComparison.Ordinal);
        ProfileGeneration.Write(ProfileGeneration.PlanEdit(_source, Yaml, yaml));
        _machine.WithFile(_source + "/" + SpecLoader.FileName, yaml)
            .Expect(c => c.Arguments is ["--version"], Results.Ok("1.0"));
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "personal");
        await MachineAssignment.SaveAsync(_machine, plan, plan.Review);
        var prefs = CompositionShellTests.Preferences(Path.Combine(_source, "prefs"), check: false);
        await using var window = await XamlHost.Open(() => new ShellWindow(_machine, _source, prefs));
        Task Type(char key) => XamlHost.Ui(() => window.Console.Type(key));
        await window.WaitFor("cli.ripgrep");
        await Type(',');
        await window.WaitFor("[x]brew");
        await Type('k');
        await Type('k');
        await Type('k');
        await window.WaitFor("┌─ brew ─");
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("[ ]brew");
        await ((ShellWindow)window.Window).Shell!.Settings!.BackendsApplied;
        var calls = _machine.Calls.Count;
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("cli.ripgrep");
        await Type(']');
        await Type('P');
        await window.WaitFor("Preview · personal");
        await Type('[');
        await window.WaitFor("Active profile unchanged · personal");
        await Type('a');
        await window.WaitFor("c Check");
        await Type('c');
        await window.WaitFor("y Confirm");
        await Type('y');
        await window.WaitFor("brew is turned off");
        var previous = await XamlHost.Ui(() => TuiHost.Requested);
        await Type('a');
        await window.WaitFor("y Confirm");
        await Type('y');
        await window.WaitFor("Turn on brew in Settings");
        (await XamlHost.Ui(() => TuiHost.Requested)).Should().Be(previous);
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        var preview = await window.WaitFor("Last explicit check");
        preview.Find("brew is turned off").Should().NotBeNull();
        _machine.Calls.Should().HaveCount(calls, "the disabled backend never runs");
    }

    [TestMethod]
    public async Task Profile_setup_checks_current_switches_and_selection_before_handoff()
    {
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "personal");
        await MachineAssignment.SaveAsync(_machine, plan, plan.Review);
        string[] disabled = ["brew"];
        var model = new ProfileSetupViewModel(_machine, _source, "personal", () => disabled);
        await model.ReviewAsync();
        (await model.ReadyAsync()).Should().BeTrue("this profile has no brew items");
        disabled = ["chezmoi"];
        (await model.ReadyAsync()).Should().BeFalse();
        model.Message.Should().Contain("Turn on chezmoi");
        disabled = [];
        (await model.ReadyAsync()).Should().BeTrue();

        var other = await MachineAssignment.PlanAsync(_machine, _source, "office");
        await MachineAssignment.SaveAsync(_machine, other, other.Review);
        await Assert.ThrowsAsync<InvalidDataException>(() => model.ReadyAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => model.CheckAsync());
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task First_run_requires_plain_confirmation_then_explicit_checks()
    {
        var before = _machine.Files;
        await using var window = await CompositionShellTests.OpenAdvanced(Open, 98, 30);
        await window.WaitFor("Preview · personal");
        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor("Active profile unchanged · unassigned");
        await XamlHost.Ui(() => window.Console.Type('a'));
        await window.WaitFor("s Assign");
        await XamlHost.Ui(() => window.Console.Press(Key.S, 's', RawInputModifiers.Control));
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor("s Assign");
        foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Alt, RawInputModifiers.Meta })
        {
            await XamlHost.Ui(() => window.Console.Type('s'));
            await window.WaitFor("y Confirm");
            await XamlHost.Ui(() => window.Console.Press(Key.Y, 'y', modifier));
            await window.WaitFor("s Assign");
        }
        await XamlHost.Ui(() => window.Console.Type('s'));
        await window.WaitFor("y Confirm");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("s Assign");
        _machine.Files.Should().BeEquivalentTo(before);
        await XamlHost.Ui(() => window.Console.Type('s'));
        await window.WaitFor("y Confirm");
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor("Assigned personal");
        await XamlHost.Ui(() => window.Console.Press(Key.C, 'c', RawInputModifiers.Control));
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.Settled();
        _machine.Files.Keys.Should().NotContain(k => k.Contains("/fleet/"));
        await XamlHost.Ui(() => window.Console.Type('c'));
        await window.WaitFor("y Confirm");
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor("1 checked");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("Last explicit check");
        await XamlHost.Ui(() => window.Console.Type('L'));
        await window.WaitFor("Assigned personal");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Output_review_is_blocked_on_errors_and_protects_concurrent_changes()
    {
        var blocked = await ShellWindow.ReviewOutputsAsync(_machine, _source, Yaml, "profiles: {");
        blocked.SaveAsync.Should().BeNull();
        var changed = Yaml.Replace("Personal account", "New instructions", StringComparison.Ordinal);
        var valid = await ShellWindow.ReviewOutputsAsync(_machine, _source, Yaml, changed);
        valid.SaveAsync.Should().NotBeNull();
        var path = Path.Combine(_source, SpecLoader.FileName);
        File.WriteAllText(path, Yaml + "\n# concurrent edit");
        await Assert.ThrowsAsync<IOException>(() => valid.SaveAsync!());
        File.ReadAllText(path).Should().EndWith("# concurrent edit");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_partial_check_keeps_the_fleet_file_byte_for_byte_and_a_complete_check_records_all_rows()
    {
        const string yaml = "manual: {login: Sign in, backup: Make a backup}\n";
        _machine.WithFile(_source + "/" + SpecLoader.FileName, yaml);
        File.WriteAllText(Path.Combine(_source, SpecLoader.FileName), yaml);
        var fleet = FleetFile.PathFor(_source, _machine.Target);
        var original = FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(_machine.Target.Hostname))
        {
            Results = new Dictionary<string, RecordedResult> { ["manual.backup"] = new(ItemState.Ok) },
        });
        _machine.WithFile(fleet, original);
        await using var window = await XamlHost.Open(Open);
        await window.WaitFor("manual.login");
        await XamlHost.Ui(() =>
        {
            var status = ((ShellWindow)window.Window).Shell!.Status;
            status.Select(status.Find("manual.login")!);
            window.Console.Type('r');
        });
        await window.WaitFor("Fleet snapshot unchanged");
        _machine.Files[fleet].Should().Be(original);
        await XamlHost.Ui(() =>
        {
            var status = ((ShellWindow)window.Window).Shell!.Status;
            status.Find("manual.login")!.Result.Should().NotBeNull();
            status.Find("manual.backup")!.Result.Should().BeNull();
            window.Console.Type('R');
        });
        await window.WaitFor("Fleet snapshot up to date");
        (await FleetFile.LoadAsync(_machine, _source)).State!.Results.Keys.Should().BeEquivalentTo("manual.login", "manual.backup");
        _machine.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("yaml")]
    [DataRow("profile")]
    [DataRow("review")]
    public async Task Changing_the_reviewed_configuration_refuses_a_check(string change)
    {
        var scripted = Yaml.Replace("home: {manual:", "home: {cli: [{id: git, setup-check: verify-git}], manual:", StringComparison.Ordinal);
        ProfileGeneration.Write(ProfileGeneration.PlanEdit(_source, Yaml, scripted));
        _machine.WithFile(_source + "/" + SpecLoader.FileName, scripted);
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "personal");
        await MachineAssignment.SaveAsync(_machine, plan, plan.Review);
        await using var window = await XamlHost.Open(Open);
        await window.WaitFor("manual.login");
        await XamlHost.Ui(() => window.Console.Type('R'));
        var review = await window.WaitFor("Profile personal · Results are saved only if every item returns one result.");
        review.Find("verify-git").Should().NotBeNull();
        if (change == "yaml")
        {
            _machine.WithFile(_source + "/" + SpecLoader.FileName, Yaml + "\n# edited");
        }
        else
        {
            var next = change == "profile"
                ? await MachineAssignment.PlanAsync(_machine, _source, "office")
                : await MachineAssignment.PlanAsync(_machine, _source, "personal", overrides: "manual: {login: Changed}");
            await MachineAssignment.SaveAsync(_machine, next, next.Review);
        }
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor("Failed:");
        _machine.Files.Keys.Should().NotContain(k => k.Contains("/fleet/"));
        _machine.Calls.Should().BeEmpty();
    }
}
