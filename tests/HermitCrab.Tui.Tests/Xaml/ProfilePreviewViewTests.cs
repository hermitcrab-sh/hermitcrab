using Avalonia.Input;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class ProfilePreviewViewTests
{
    private const string Yaml = """
        groups:
          development:
            toolchains:
              node: { version: "24", via: fnm }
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
                node: { version: "22", via: fnm }
        """;

    private static ShellWindow Preview(FakeTransport fake) =>
        new(fake, "/repo", () => throw new InvalidOperationException("Preview must not initialize preferences."));

    [TestMethod]
    public async Task Explicit_source_opens_Spec_before_machine_setup_and_browsing_never_runs_a_command()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", Yaml).WithChezmoiProfiles("personal");
        var before = fake.Files;
        await using (var window = await XamlHost.Open(() => Preview(fake), 150, 36))
        {
            var screen = await window.WaitFor("Preview · personal");
            ((ShellWindow)window.Window).Shell.Should().BeNull();
            foreach (var label in new[] { "Status", "Spec", "Log", "Settings", "p Profiles", "g Groups", "f Files", "test-mac", "Membership" })
            {
                screen.Find(label).Should().NotBeNull($"{label} should be visible:\n{screen.Dump()}");
            }

            screen.Rows.Should().Contain(r => r.Contains("personal") && r.Contains("office"));
            screen.Rows.Should().Contain(r => r.Contains("development") && r.Count(c => c == '✓') == 2);
            await XamlHost.Ui(() => window.Console.Press(Key.Right));
            screen = await window.WaitFor("Override · office");
            screen.Find("From development").Should().NotBeNull();
            screen.Find("22").Should().NotBeNull();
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
