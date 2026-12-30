using System.Text;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>A library setting Windows lets only a person change (the Copilot key): HermitCrab checks it, says what to
/// choose and opens Settings. It writes no script, and reports the remaining manual step.</summary>
[TestClass]
public sealed class ByHandSettingTests
{
    private const string Page = "ms-settings:personalization-textinput-copilot-hardwarekey";
    private const string Choose = "In Settings › Bluetooth & devices › Keyboard › Customize Copilot key on keyboard, choose Right control.";

    private static readonly Tweak RightControl = LibraryLoader.BuiltIn.Settings.Single(t => t.Id == "windows-copilot-key-right-control");

    private static FakeTransport Windows()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        return transport;
    }

    private static CheckContext Context(FakeTransport transport) => new(transport, transport.Target, "/repo", new FleetState("t")) { Profile = "office" };

    private static async Task<CatalogItem> ResolvedAsync()
    {
        var result = await ProfileSettingFixture.ResolveAsync(RightControl);
        result.Files.Should().BeEmpty();
        return ItemCatalog.Build(new MachineSpec(result.Items), [], "office", TargetOs.Windows, LibraryLoader.BuiltIn).Items.Single();
    }

    private static FakeTransport Answering(CliResult check) => Windows().Expect("pwsh", [], check);

    [TestMethod]
    public void The_copilot_key_has_both_choices_in_one_slot_and_compares_the_value_windows_stores()
    {
        var choices = TweakCatalog.For(TargetOs.Windows).Where(t => t.Slot == "windows-copilot-key").ToList();

        choices.Select(t => t.Choice).Should().BeEquivalentTo("Right control", "Context menu");
        foreach (var (choice, value) in choices.Select(t => (t, t.Choice == "Context menu" ? "ContextMenu" : "RightControl")))
        {
            choice.HasScript.Should().BeFalse();
            choice.Check.Should().Contain(@"\Shell\BrandedKey', 'BrandedKeyChoiceType'").And.Contain($"'{value}'");
            choice.ByHand!.Page.Should().Be(Page);
            choice.ByHand.Instructions.Should().EndWith($"choose {choice.Choice}.");
        }
    }

    [TestMethod]
    public async Task A_profile_pins_the_check_and_manual_instructions_without_a_script()
    {
        var item = await ResolvedAsync();

        (item.Item.Tweak, item.Item.TweakVersion).Should().Be((RightControl.Id, RightControl.Version));
        item.Item.Check.Should().Be(RightControl.Check);
        item.Item.Apply.Should().BeNull();
        item.Item.SetupWait.Should().BeTrue();
        item.ByHand!.Instructions.Should().Be(Choose);
        item.SetupLaunch.Should().Be($"Start-Process '{Page}'");
    }

    [TestMethod]
    public async Task Until_its_chosen_its_manual_and_says_what_to_choose()
    {
        var item = await ResolvedAsync();

        var result = (await new SettingBackend().CheckAsync([item], Context(Answering(Results.Fail(""))))).Single();

        (result.State, result.Summary).Should().Be((ItemState.Manual, Choose));
        var plan = await new Fixer().PlanAsync([result], Context(Windows()));
        (plan.IsEmpty, plan.Refused.Count).Should().Be((true, 0), "there's nothing for a fix to do or to refuse");
    }

    [TestMethod]
    public async Task Once_chosen_its_in_place_and_a_check_that_cant_run_is_neither()
    {
        var item = await ResolvedAsync();

        (await new SettingBackend().CheckAsync([item], Context(Answering(Results.Ok())))).Single().State.Should().Be(ItemState.Ok);
        (await new SettingBackend().CheckAsync([item], Context(Answering(Results.TimedOut())))).Single().State.Should().Be(ItemState.CheckFailed);
    }

    [TestMethod]
    public async Task After_a_full_apply_setup_offers_to_open_settings_and_reports_the_manual_step()
    {
        var transport = Answering(Results.Fail(""));
        var item = await ResolvedAsync();
        var waiting = new ItemResult(item, ItemState.Manual, Choose);
        var host = new Host(q => q.StartsWith("Open ", StringComparison.Ordinal));

        var outcome = await MachineSetup.FinishAsync(new Workspace(Context(transport), [item], []), new(true, "Applied.", ""), [waiting], host, default, afterFullApply: true);

        host.Asked.Should().HaveCount(2);
        host.Said.Should().Contain($"Start-Process '{Page}'");
        transport.Calls.Should().Contain(c => c.Arguments.Any(a => a.Contains(Page)));
        outcome.PausedFor.Should().BeNull();
        outcome.Ok.Should().BeTrue();
        outcome.Manual.Should().ContainSingle();
    }

    [TestMethod]
    public async Task A_setting_with_its_own_script_is_not_a_by_hand_choice()
    {
        var item = await ResolvedAsync();
        TweakCatalog.ByHandFor(item.Item with { Apply = "mine.ps1" }, TargetOs.Windows).Should().BeNull();
    }

    [TestMethod]
    public async Task Updating_the_pin_changes_the_check_and_settings_page_without_a_script()
    {
        var repo = new FakeTransport();
        await ProfileSettingFixture.ResolveAsync(RightControl, repo);
        var second = RightControl with
        {
            Version = 2, Check = RightControl.Check.Replace("'RightControl'", "'RightCtrl'", StringComparison.Ordinal),
            ByHand = RightControl.ByHand! with { Page = "ms-settings:keyboard-page" },
        };

        var updated = await ProfileSettingFixture.ResolveAsync(second, repo);
        var moved = updated.Items.Single();
        (moved.TweakVersion, moved.Check).Should().Be((2, second.Check));
        moved.SetupLaunch.Should().Be("Start-Process 'ms-settings:keyboard-page'");
        updated.Files.Should().BeEmpty();
    }

    /// <summary>The page is run on people's machines, so a library can name a page and nothing else.</summary>
    [TestMethod]
    [DataRow("ms-settings:x-y", "", "windows", true)]
    [DataRow("ms-settings:x'; calc; '", "", "windows", false)]
    [DataRow("ms-settings:x&calc", "", "windows", false)]
    [DataRow("ms-settings:x\\n", "", "windows", false)]
    [DataRow("https://example.com", "", "windows", false)]
    [DataRow("ms-settings:x-y", "exit 0", "windows", false)]
    [DataRow("ms-settings:x-y", "", "macos", false)]
    public void A_library_entry_can_only_name_a_windows_settings_page(string page, string set, string os, bool valid)
    {
        var json = $$$"""
            {"format": 1, "serial": 1, "recipes": [], "settings": [{"id": "key", "version": 1, "os": "{{{os}}}", "category": "c", "title": "t", "description": "d",
             "tested": null, "check": "exit 0", "set": "{{{set}}}", "byHand": {"slot": "key", "page": "{{{page}}}", "instructions": "Choose it."}}]}
            """;

        var library = LibraryFile.Parse(Encoding.UTF8.GetBytes(json)).Library!;

        library.Settings.Should().HaveCount(valid ? 1 : 0);
        library.Skipped.Should().HaveCount(valid ? 0 : 1);
    }

    [TestMethod]
    public async Task Opening_the_page_starts_it_on_the_desktop_and_not_over_ssh()
    {
        var desktop = Windows().Expect("cmd", [], Results.Ok());
        (await SettingsPage.OpenAsync(desktop, desktop.Target with { Session = SessionKind.Desktop }, Page)).Should().StartWith("Opened Windows Settings.");
        desktop.Calls.Single().Arguments.Should().Equal("/c", "start", "", Page);

        var far = Windows();
        (await SettingsPage.OpenAsync(far, far.Target with { Session = SessionKind.Ssh }, Page)).Should().Contain("on the PC itself");
        far.Calls.Should().BeEmpty();
    }

    private sealed class Host(Func<string, bool> answer) : ISetupHost
    {
        public List<string> Said { get; } = [];
        public List<string> Asked { get; } = [];
        public void Say(string text) => Said.Add(text);

        public bool Confirm(string question)
        {
            Asked.Add(question);
            return answer(question);
        }

        public string? Choose(string question, IReadOnlyList<string> choices) => null;
        public string? Path { get; set; }
        public bool HasTerminal => true;
    }
}
