using Avalonia.Input;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;

using static HermitCrab.Tui.Tests.Xaml.StartupViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Switching this machine's profile and adding one to the repo, from Settings in a real <see cref="ShellWindow"/> over a
/// <see cref="FakeTransport"/> whose chezmoi keeps the profile <c>init --promptChoice</c> answers: the picker, the
/// question, chezmoi's question answered again, and the repo loaded again with the new profile's Brewfile.
/// </summary>
[TestClass]
public sealed class ProfileSettingsViewTests
{
    private const string Template = ".chezmoi.toml.tmpl";

    private static FakeTransport Repo() => new FakeTransport()
        .WithFile($"/repo/{Template}", Profiles.Template(["standard", "minimal-dev"]))
        .WithFile("/repo/hermitcrab.yaml", "items: []\n")
        .WithFile("/repo/Brewfile", "brew \"git\"\n")
        .WithFile("/repo/Brewfile.standard", "cask \"slack\"\n")
        .WithFile("/repo/Brewfile.minimal-dev", "brew \"docker\"\n")
        .WithChezmoiProfiles(saved: "standard");

    /// <summary>Settings, on its last row (Add a profile) and then <paramref name="up"/> rows above it.</summary>
    private static async Task OpenSettingsAtEnd(XamlHost.OpenWindow window, int up)
    {
        await window.WaitFor("test-mac · standard profile");
        await XamlHost.Ui(() => window.Console.Type(','));
        await window.WaitFor("Add a profile");
        await XamlHost.Ui(() =>
        {
            window.Console.Press(Key.End);
            for (var i = 0; i < up; i++)
            {
                window.Console.Press(Key.Up);
            }
        });
    }

    private static Task Press(XamlHost.OpenWindow window, string keys) => XamlHost.Ui(() =>
    {
        foreach (var key in keys)
        {
            if (key == '\r')
            {
                window.Console.Press(Key.Enter, '\r');
            }
            else
            {
                window.Console.Type(key);
            }
        }
    });

    [TestMethod]
    public async Task Switching_answers_chezmois_question_again_and_loads_the_new_profiles_brewfile()
    {
        var fake = Repo();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 140, rows: 40);
        await OpenSettingsAtEnd(window, up: 1);
        await window.WaitFor("↵ switch");

        await Press(window, "\r");
        var screen = await window.WaitFor("standard · this machine's");
        screen.Find("minimal-dev").Should().NotBeNull();
        await Press(window, "2");
        screen = await window.WaitFor("Make this machine the minimal-dev profile?");
        screen.Find("Stops checking slack; starts checking docker.").Should().NotBeNull();
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("init"), "nothing is saved before the yes");
        await Press(window, "y");

        screen = await window.WaitFor("This machine is the minimal-dev profile now.");
        screen.Find("test-mac · minimal-dev profile").Should().NotBeNull("the repo was loaded again");
        fake.Calls.Last(c => c.Arguments.Contains("init")).Arguments.Should()
            .Equal("--source", "/repo", "--no-tty", "init", "--prompt", "--promptChoice", "Which profile is this machine=minimal-dev");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains("bundle") && !c.Arguments.Contains("check"),
            "nothing is installed");
    }

    [TestMethod]
    public async Task Adding_a_profile_edits_the_template_and_offers_it_back_on_settings()
    {
        var fake = Repo();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 140, rows: 40);
        await OpenSettingsAtEnd(window, up: 0);

        await Press(window, "\r");
        await window.WaitFor(_ => XamlHost.Ui(() => Avalonia.Controls.TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is Avalonia.Controls.TextBox).Result,
            "focus in the field");
        await Press(window, "kiosk\r");

        var screen = await window.WaitFor("Added the kiosk profile to .chezmoi.toml.tmpl.");
        screen.Find("Add a profile").Should().NotBeNull("back on Settings");
        fake.Files[$"/repo/{Template}"].Should().Be(Profiles.Template(["standard", "minimal-dev", "kiosk"]));
        fake.Files.Should().NotContainKey("/repo/Brewfile.kiosk");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("commit") || c.Arguments.Contains("init"));

        // Settings opens again on its first general row: down to the end, then up to the profile.
        await XamlHost.Ui(() =>
        {
            window.Console.Press(Key.End);
            window.Console.Press(Key.Up);
        });
        await window.WaitFor("↵ switch");
        await Press(window, "\r");
        screen = await window.WaitFor("standard · this machine's");
        screen.Rows.Should().Contain(r => r.Contains("3") && r.Contains("kiosk") && !r.Contains("Added"), "the picker offers it");

        // The Spec view's p filter offers it too: all, every machine, standard, minimal-dev, then kiosk, which has nothing
        // of its own yet.
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await Press(window, "]");
        await window.WaitFor("r reread");
        await Press(window, "pppp");
        await window.WaitFor("Nothing in the spec repo is for kiosk alone");
    }
}
