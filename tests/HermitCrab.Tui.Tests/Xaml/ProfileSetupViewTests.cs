using Avalonia.Input;
using Avalonia.Input.Raw;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Shell;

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

    private ShellWindow Open() => new(_machine, _source, () => throw new InvalidOperationException("No preferences"));

    [TestMethod]
    [DataRow(50, 22)]
    [DataRow(150, 36)]
    public async Task Browsing_office_on_personal_keeps_active_status_and_never_checks(int width, int height)
    {
        var plan = await MachineAssignment.PlanAsync(_machine, _source, "personal");
        await MachineAssignment.SaveAsync(_machine, plan, plan.Review);
        var before = _machine.Files;
        await using var window = await XamlHost.Open(Open, checked((ushort)width), checked((ushort)height));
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
    public async Task First_run_requires_plain_confirmation_then_explicit_checks()
    {
        var before = _machine.Files;
        await using var window = await XamlHost.Open(Open, 98, 30);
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
}
