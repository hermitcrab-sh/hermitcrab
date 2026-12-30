using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Spec;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class ProfileChecklistViewTests
{
    private const string Yaml = """
        groups:
          first:
            manual: { signin: Sign in to your account }
            wishes: { signin: Automate account setup }
          work:
            manual: { signin: Sign in to your account }
          empty: {}
        profiles:
          office: { includes: [first, work, empty] }
          personal: { includes: [first] }
        """;

    private static async Task<FakeTransport> MachineAsync()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", Yaml);
        var plan = await MachineAssignment.PlanAsync(fake, "/repo", "office");
        await MachineAssignment.SaveAsync(fake, plan, plan.Review);
        return fake;
    }

    [TestMethod]
    public async Task Opening_from_a_presenter_moves_focus_and_Escape_restores_the_previous_control()
    {
        var fake = await MachineAsync();
        await using var window = await XamlHost.OpenContent(() => new ContentControl
        {
            Content = new TextBox { Text = "Original profile" },
        }, new object(), 80, 24);
        await window.WaitFor("Original profile");
        var preview = await XamlHost.Ui(() => (ContentControl)window.Window.Content!);
        var original = await XamlHost.Ui(() => (TextBox)preview.Content!);
        await XamlHost.Ui(() => original.Focus());
        await (await XamlHost.Ui(() => ProfileChecklistView.ShowAsync(preview, fake, "/repo", "office")));
        await window.WaitFor("Space toggle");
        (await XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement())).Should().BeOfType<ProfileChecklistView>();
        await XamlHost.Ui(() => window.Console.Type(' '));
        await window.WaitFor("1/2 done");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("Original profile");
        (await XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement())).Should().BeSameAs(original);
    }

    [TestMethod]
    public async Task Compact_keyboard_toggles_shared_tasks_and_wishes_then_closes()
    {
        var fake = await MachineAsync();
        var model = await ProfileChecklistViewModel.OpenAsync(fake, "/repo", "office");
        var closed = false;
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new ProfileChecklistView();
            view.CloseRequested += (_, _) => closed = true;
            return view;
        }, model, 48, 24);
        var screen = await window.WaitFor("0/2 done");
        (await XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement())).Should().BeOfType<ProfileChecklistView>();
        screen.Find("Shared by first, work").Should().NotBeNull();
        screen.Find("empty · 0/0").Should().NotBeNull();
        screen.Find("Space toggle").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' ', RawInputModifiers.Control));
        await window.Settled();
        fake.Files.Should().NotContainKey("/repo/fleet/test-mac.yaml");

        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        screen = await window.WaitFor("1/2 done");
        screen.Find("first · 1/2").Should().NotBeNull();
        screen.Find("work · 1/1").Should().NotBeNull();
        screen.Rows.Count(r => r.Contains("[x] manual.signin")).Should().Be(2);
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("2/2 done");
        await XamlHost.Ui(() => window.Console.Type(' '));
        await window.WaitFor("Reopened wishes.signin");
        fake.Files["/repo/fleet/test-mac.yaml"].Should().Contain("manual.signin").And.NotContain("wishes.signin");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        (await XamlHost.Ui(() => closed)).Should().BeTrue();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Inactive_profile_is_labelled_and_cannot_save()
    {
        var fake = await MachineAsync();
        var before = fake.Files;
        var model = await ProfileChecklistViewModel.OpenAsync(fake, "/repo", "personal");
        await using var window = await XamlHost.OpenContent(() => new ProfileChecklistView(), model, 90, 20);
        var screen = await window.WaitFor("Read only · personal");
        (await XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement())).Should().BeOfType<ProfileChecklistView>();
        screen.Find("Active office").Should().NotBeNull();
        screen.Find("Space toggle").Should().BeNull();
        await XamlHost.Ui(() => window.Console.Type(' '));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        (await window.Settled()).Find("0/2 done").Should().NotBeNull();
        fake.Files.Should().BeEquivalentTo(before);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Failed_save_keeps_selection_and_progress_and_can_be_retried()
    {
        var fake = await MachineAsync();
        fake.FailWrite = _ => true;
        var model = await ProfileChecklistViewModel.OpenAsync(fake, "/repo", "office");
        await using var window = await XamlHost.OpenContent(() => new ProfileChecklistView(), model, 90, 22);
        await window.WaitFor("0/2 done");
        await XamlHost.Ui(() => window.Console.Type(' '));
        var screen = await window.WaitFor("Save failed");
        screen.Find("[ ] manual.signin").Should().NotBeNull();
        fake.Files.Should().NotContainKey("/repo/fleet/test-mac.yaml");
        fake.FailWrite = null;
        await XamlHost.Ui(() => window.Console.Type(' '));
        await window.WaitFor("1/2 done");
    }

    [TestMethod]
    public async Task Unreadable_state_explains_why_progress_is_unavailable()
    {
        var fake = await MachineAsync();
        fake.FailRead = path => path.Contains("/fleet/");
        var model = await ProfileChecklistViewModel.OpenAsync(fake, "/repo", "office");
        await using var window = await XamlHost.OpenContent(() => new ProfileChecklistView(), model, 90, 20);
        var screen = await window.WaitFor("Could not open tasks");
        screen.Find("Can't read /repo/fleet/test-mac.yaml").Should().NotBeNull();
        screen.Find("Space toggle").Should().BeNull();
    }
}
