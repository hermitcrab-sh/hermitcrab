using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Tui.Views.Spec;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class ProfilePreviewViewTests
{
    private const string Yaml = """
        groups:
          development:
            toolchains:
              node: { via: fnm, versions: ["20", "24"], default: "24" }
          work:
            settings:
              macos:
                show-hidden-files: true
            manual:
              vpn-login: Sign in to the company VPN
            wishes:
              vpn-automation: Automate VPN setup
        profiles:
          personal:
            includes: [development]
          office:
            includes: [development, work]
            overrides:
              toolchains:
                node: { via: fnm, versions: ["22"] }
        """;

    private static ShellWindow Preview(FakeTransport fake) =>
        new(fake, "/repo", () => throw new InvalidOperationException("Preview must not initialize preferences."));

    [TestMethod]
    public async Task Selecting_each_tab_opens_the_corresponding_profile_view()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", Yaml);
        await using var window = await XamlHost.Open(() => Preview(fake));
        await window.WaitFor("Preview · personal");
        await XamlHost.Ui(() =>
        {
            var view = (ProfilePreviewView)window.Window.FindControl<ContentControl>("Preview")!.Content!;
            var tabs = view.FindControl<TabStrip>("Views")!;
            var model = (ProfilePreviewViewModel)view.DataContext!;
            var expected = new[] { ShellView.Status, ShellView.Spec, ShellView.Log, ShellView.Settings };
            tabs.ItemCount.Should().Be(expected.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                tabs.SelectedIndex = i;
                model.View.Should().Be(expected[i]);
            }
        });
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Explicit_source_opens_Spec_before_machine_setup_and_browsing_never_runs_a_command()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", Yaml).WithChezmoiProfiles("personal");
        var before = fake.Files;
        await using (var window = await XamlHost.Open(() => Preview(fake), 150, 36))
        {
            var screen = await window.WaitFor("Preview · personal");
            screen.Find("20, 24 via fnm (default 24)").Should().NotBeNull();
            foreach (var label in new[] { "Status", "Spec", "Log", "Settings", "p Profiles", "g Groups", "f Files", "test-mac", "Membership" })
            {
                screen.Find(label).Should().NotBeNull($"{label} should be visible:\n{screen.Dump()}");
            }

            screen.Rows.Should().Contain(r => r.Contains("personal") && r.Contains("office"));
            screen.Rows.Should().Contain(r => r.Contains("development") && r.Count(c => c == '✓') == 2);
            await XamlHost.Ui(() => window.Console.Press(Key.Right));
            screen = await window.WaitFor("Override · office");
            screen.Find("From development").Should().NotBeNull();
            screen.Find("22 via fnm (implicit default 22)").Should().NotBeNull();
            screen.Find("24").Should().NotBeNull();
            await XamlHost.Ui(() => window.Console.Type('['));
            await window.WaitFor("Active profile unchanged");
            await XamlHost.Ui(() => window.Console.Type(']'));
            await window.WaitFor("Override · office");
            await XamlHost.Ui(() => window.Console.Type('f'));
            screen = await window.WaitFor("[2] hermitcrab.yaml");
            screen.Find("1   groups:").Should().NotBeNull();
            foreach (var key in "earx:")
            {
                await XamlHost.Ui(() => window.Console.Type(key));
            }

            (await window.Settled()).Find("[2] hermitcrab.yaml").Should().NotBeNull();
        }

        fake.Files.Should().BeEquivalentTo(before);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Compact_checklist_opens_group_contents_in_place_and_Escape_returns_to_the_same_group()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", Yaml);
        await using var window = await XamlHost.Open(() => Preview(fake), 50, 24);
        var screen = await window.WaitFor("[ ] work");
        screen.Find("[x] development").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Type('l'));
        await window.WaitFor("[x] work");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        screen = await window.WaitFor("Used by office");
        screen.Find("show-hidden-files").Should().NotBeNull();
        screen.Find("Tasks · Manual").Should().NotBeNull();
        screen.Find("Tasks · Wish").Should().NotBeNull();
        screen.Find("Sign in to the company VPN").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("Groups · 2");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("Used by office");
        await XamlHost.Ui(() => window.Console.Type('f'));
        await window.WaitFor("[1] Files");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("[2] hermitcrab.yaml");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Ctrl_shortcuts_neither_quit_nor_scroll_the_focused_preview()
    {
        var tasks = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"      step-{i:D2}: Instruction {i:D2}"));
        var yaml = $"groups:\n  base:\n    manual:\n{tasks}\nprofiles: {{ personal: {{ includes: [base] }} }}";
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml);
        await using var window = await XamlHost.Open(() => Preview(fake), 120, 28);
        await window.WaitFor("Instruction 01");
        await XamlHost.Ui(() => window.Console.Type('2'));
        await window.WaitFor(_ => XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement()
            is ScrollViewer { Name: "Scroller" }).Result, "focus in the preview details");
        await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        await window.WaitFor("Instruction 10");
        var page = await window.Settled();
        page.Find("Instruction 01").Should().BeNull();

        foreach (var key in new[] { Key.G, Key.K, Key.Q })
        {
            await XamlHost.Ui(() => window.Console.Press(key, '\0', RawInputModifiers.Control));
            var screen = await window.Settled();
            (await XamlHost.Ui(() => window.Window.IsVisible)).Should().BeTrue();
            screen.Rows.Should().Equal(page.Rows);
        }

        await XamlHost.Ui(() => window.Console.Press(Key.PageUp));
        await window.WaitFor("Instruction 01");
    }

    [TestMethod]
    public async Task Broken_composition_opens_read_only_diagnostics_without_machine_setup()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", "groups:\n  base: { cli: [git");
        await using var window = await XamlHost.Open(() => Preview(fake), 120, 28);
        await window.WaitFor("diagnostics");
        await XamlHost.Ui(() => window.Console.Type('L'));
        await window.WaitFor("error");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Unknown_group_is_a_preview_diagnostic_and_the_file_stays_available()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", Yaml.Replace("includes: [development]", "includes: [absent]"));
        await using var window = await XamlHost.Open(() => Preview(fake), 120, 28);
        await window.WaitFor("absent");
        await XamlHost.Ui(() => window.Console.Type('L'));
        var screen = await window.WaitFor(s => s.Find("Membership") is null && s.Find("absent") is not null, "the diagnostic in Log");
        screen.Find("error").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Type('f'));
        await window.WaitFor("[2] hermitcrab.yaml");
        fake.Calls.Should().BeEmpty();
    }
}
