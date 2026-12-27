using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class MachineSettingTests
{
    private sealed class Registry : IMachineRegistry
    {
        public int? Current { get; set; }
        public bool Declined { get; set; }
        public int Writes { get; private set; }

        public int? Read(MachineSetting setting) => Current;

        public Task<SetupResult> WriteAsync(MachineSetting setting, int? value)
        {
            Writes++;
            if (Declined)
            {
                return Task.FromResult(new SetupResult("Administrator approval cancelled."));
            }

            Current = value;
            return Task.FromResult(new SetupResult(null));
        }
    }

    private static FakeTransport Windows() => new()
    {
        Target = new FakeTransport().Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" },
    };

    private static SpecItem Setting(Tweak tweak) =>
        new("custom-id", ItemKind.Setting) { Tweak = tweak.Id, Check = tweak.Check, Os = [TargetOs.Windows] };

    [TestMethod]
    public async Task Each_approved_choice_is_manual_and_restores_an_absent_value()
    {
        var choices = MachineSetting.Library.ToList();
        choices.Should().HaveCount(12);
        TweakCatalog.LibraryFor(TargetOs.Windows).Select(t => t.Id).Should().OnlyHaveUniqueItems();
        TweakCatalog.LibraryFor(TargetOs.MacOS).Should().OnlyContain(t => t.MachineSlot == null);
        foreach (var choice in choices)
        {
            var target = Windows().Expect("pwsh", [], Results.Fail("not set"));
            var registry = new Registry();
            var spec = Setting(choice);
            var result = (await new SettingBackend().CheckAsync([Item(spec)], Context(target))).Single();
            result.State.Should().Be(ItemState.Manual);
            target.Calls.Single().Arguments.Last().Should().Be(choice.Check);
            var plan = await MachineSetting.PlanAsync(target, target.Target, spec, false, registry);
            plan.Command.Should().StartWith(@"reg.exe add HKLM\").And.EndWith("/f /reg:64");
            target.Files.Should().BeEmpty();
            registry.Writes.Should().Be(0);
            (await plan.Execute!()).Ok.Should().BeTrue();
            var expected = (choice.Choice is "On" or "Allowed") != (choice.MachineSlot == "windows-login-blur") ? 1 : 0;
            registry.Current.Should().Be(expected);
            choice.Check.Should().Contain(choice.Choice is "Allowed" or "Blocked" ? $", {expected})" : $"-eq {expected}");
            target.Files.Values.Single().Should().Be("absent");

            var undo = await MachineSetting.PlanAsync(target, target.Target, spec, true, registry);
            undo.Command.Should().StartWith(@"reg.exe delete HKLM\").And.Contain(" /v ");
            (await undo.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().BeNull();
            target.Files.Should().BeEmpty();
        }
    }

    [TestMethod]
    [DataRow("windows-widgets", @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests")]
    [DataRow("windows-clipboard-history", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowClipboardHistory")]
    [DataRow("windows-clipboard-sync", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowCrossDeviceClipboard")]
    public async Task Device_permissions_use_the_documented_policy_and_restore_an_explicit_value(string slot, string key, string name)
    {
        var choices = MachineSetting.Library.Where(t => t.Slot == slot).ToList();
        choices.Select(t => t.Choice).Should().BeEquivalentTo("Allowed", "Blocked");
        foreach (var choice in choices)
        {
            choice.DefaultChoice.Should().Be("Allowed");
            choice.Check.Should().Contain($@"'HKEY_LOCAL_MACHINE\{key}', '{name}'");
            choice.Set.Should().BeEmpty();
            var target = Windows();
            var desired = choice.Choice == "Allowed" ? 1 : 0;
            var registry = new Registry { Current = 1 - desired };
            var plan = await MachineSetting.PlanAsync(target, target.Target, Setting(choice), false, registry);
            plan.Command.Should().Be($@"reg.exe add HKLM\{key} /v {name} /t REG_DWORD /d {desired} /f /reg:64");
            (await plan.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().Be(desired);

            var other = choices.Single(t => t != choice);
            var undo = await MachineSetting.PlanAsync(target, target.Target, Setting(other), true, registry);
            undo.What.Should().Be($"Restore {other.Title}");
            (await undo.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().Be(1 - desired);
            target.Files.Should().BeEmpty();
        }
    }

    [TestMethod]
    public async Task Declining_a_write_keeps_the_previous_value_and_undo_can_retry()
    {
        var target = Windows();
        var spec = Setting(MachineSetting.Library.Single(t => t.Id == "windows-long-paths-on"));
        var registry = new Registry { Current = 0, Declined = true };
        Task<MachineSettingPlan> Plan(bool undo) => MachineSetting.PlanAsync(target, target.Target, spec, undo, registry);

        (await (await Plan(false)).Execute!()).Ok.Should().BeFalse();
        target.Files.Should().BeEmpty();
        (await Plan(true)).Execute.Should().BeNull();
        registry.Declined = false;
        (await (await Plan(false)).Execute!()).Ok.Should().BeTrue();
        registry.Declined = true;
        (await (await Plan(true)).Execute!()).Ok.Should().BeFalse();
        target.Files.Values.Single().Should().Be("0");
        registry.Declined = false;
        (await (await Plan(true)).Execute!()).Ok.Should().BeTrue();
        registry.Current.Should().Be(0);
        target.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Only_an_unchanged_builtin_on_a_local_desktop_can_request_elevation()
    {
        var target = Windows();
        var registry = new Registry();
        var spec = Setting(MachineSetting.Library.First());
        foreach (var other in new[] { spec with { Check = "other" }, spec with { Tweak = null }, spec with { Apply = "other" },
            spec with { SetupLaunch = "other" }, spec with { SetupWait = true }, spec with { Stage = 20 } })
        {
            (await MachineSetting.PlanAsync(target, target.Target, other, false, registry)).Execute.Should().BeNull();
        }

        foreach (var session in new[] { SessionKind.Headless, SessionKind.Ssh })
        {
            (await MachineSetting.PlanAsync(target, target.Target with { Session = session }, spec, false, registry)).Execute.Should().BeNull();
        }

        var stale = await MachineSetting.PlanAsync(target, target.Target, spec, false, registry);
        registry.Current = 1;
        (await stale.Execute!()).Ok.Should().BeFalse();
        registry.Writes.Should().Be(0);
        target.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Unsupported_registry_types_are_refused_before_confirmation_and_if_the_type_changes_afterwards()
    {
        var target = Windows();
        var registry = new Registry { Current = IMachineRegistry.UnsupportedType };
        var spec = Setting(MachineSetting.Library.Single(t => t.Id == "windows-long-paths-on"));
        Task<MachineSettingPlan> Plan() => MachineSetting.PlanAsync(target, target.Target, spec, false, registry);

        var blocked = await Plan();
        blocked.What.Should().Be("Unexpected value for Long paths. Nothing changed.");
        blocked.Execute.Should().BeNull();

        registry.Current = 0;
        var approved = await Plan();
        registry.Current = IMachineRegistry.UnsupportedType;
        (await approved.Execute!()).Ok.Should().BeFalse();
        registry.Writes.Should().Be(0);
        target.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_bad_snapshot_or_unexpected_dword_blocks_both_directions()
    {
        var target = Windows();
        var spec = Setting(MachineSetting.Library.First());
        var registry = new Registry { Current = 42 };
        Task<MachineSettingPlan> Plan(bool undo) => MachineSetting.PlanAsync(target, target.Target, spec, undo, registry);
        (await Plan(false)).Execute.Should().BeNull();
        registry.Current = null;
        (await (await Plan(false)).Execute!()).Ok.Should().BeTrue();
        target.WithFile(target.Files.Keys.Single(), "unexpected");
        (await Plan(true)).Execute.Should().BeNull();
        (await Plan(false)).Execute.Should().BeNull();
        registry.Writes.Should().Be(1);
    }
}
