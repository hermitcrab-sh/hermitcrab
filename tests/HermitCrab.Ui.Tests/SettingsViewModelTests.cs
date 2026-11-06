using Avalloy.Preferences;
using HermitCrab.Engine.Backends;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class SettingsViewModelTests
{
    private static readonly IReadOnlyList<BackendStatus> Found =
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, "4.4.2", "/opt/homebrew/bin/brew"),
        new("winget", false, null, "not used on macOS"),
    ];

    private static async Task<(ShellViewModel Shell, HermitCrabPreferences Prefs)> Build()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var prefs = new HermitCrabPreferences();
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(prefs, "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found)),
        };
        return (shell, prefs);
    }

    [TestMethod]
    public async Task Comma_opens_settings_with_the_backends_found_and_escape_goes_back()
    {
        var (shell, _) = await Build();

        await shell.HandleKeyAsync(KeyPress.Of(','));

        shell.View.Should().Be(ShellView.Settings);
        var settings = shell.Settings!;
        settings.Rows.Where(r => r.Kind == SettingKind.Backend).Select(r => r.Label).Should().Equal("chezmoi", "brew", "winget");
        settings.Selected.Label.Should().Be("Run all checks on launch", "the selection stays where it was while the backends loaded");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        shell.View.Should().Be(ShellView.Status);
    }

    [TestMethod]
    public async Task Toggles_change_the_preferences_and_apply_to_the_status_screen_at_once()
    {
        var (shell, prefs) = await Build();
        await shell.HandleKeyAsync(KeyPress.Of(','));
        var settings = shell.Settings!;

        settings.SelectedIndex = settings.Rows.ToList().FindIndex(r => r.Label == "Confirm before Fix all");
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        prefs.Status.ConfirmFixAll.Should().BeFalse();
        shell.Status.Options.ConfirmFixAll.Should().BeFalse("Fix all stops asking straight away");

        await shell.HandleKeyAsync(KeyPress.Of('j'));
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        prefs.Status.ShowOkExpanded.Should().BeTrue();
        shell.Status.Groups.Single(g => g.Group == DisplayGroup.Ok).IsExpanded.Should().BeTrue();
    }

    [TestMethod]
    public async Task Enter_edits_the_spec_repo_and_escape_abandons_the_edit()
    {
        var (shell, prefs) = await Build();
        await shell.HandleKeyAsync(KeyPress.Of(','));
        shell.Settings!.SelectedIndex = shell.Settings.Rows.Count - 1;

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        foreach (var c in "~/dotfiles")
        {
            await shell.HandleKeyAsync(KeyPress.Of(c));
        }

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        prefs.Status.SpecRepo.Should().Be("~/dotfiles");
        shell.View.Should().Be(ShellView.Settings, "q and esc typed into the field don't leave");

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await shell.HandleKeyAsync(KeyPress.Of('x'));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        prefs.Status.SpecRepo.Should().Be("~/dotfiles", "esc throws the edit away");
        shell.Settings.Editing.Should().BeNull();
    }

    [TestMethod]
    public void Preferences_round_trip_through_avalloys_preferences_json()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hermitcrab-prefs-{Guid.NewGuid():N}");
        try
        {
            using (var service = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver))
            {
                service.Initialize();
                service.Current.Status.CheckOnLaunch.Should().BeTrue("a first run gets the defaults");
                service.Current.Status.ConfirmFixAll = false;
                service.Current.Status.SpecRepo = "~/dotfiles";
                service.SaveNow();
            }

            File.ReadAllText(Path.Combine(dir, "preferences.json")).Should().Contain("\"confirmFixAll\": false");

            using var again = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver);
            again.Initialize();
            again.Current.Status.ConfirmFixAll.Should().BeFalse();
            again.Current.Status.SpecRepo.Should().Be("~/dotfiles");
            again.LastLoadError.Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void A_file_saved_before_the_source_generated_resolver_still_loads()
    {
        // What Avalloy 0.19.2's reflection-based service wrote: users upgrading must keep their settings.
        var dir = Path.Combine(Path.GetTempPath(), $"hermitcrab-prefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "preferences.json"), """
                {
                  "status": {
                    "checkOnLaunch": false,
                    "confirmFixAll": true,
                    "showOkExpanded": true,
                    "specRepo": "~/dotfiles"
                  }
                }
                """);

            using var service = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver);
            service.Initialize();
            service.LastLoadError.Should().BeNull();
            service.Current.Status.CheckOnLaunch.Should().BeFalse();
            service.Current.Status.ShowOkExpanded.Should().BeTrue();
            service.Current.Status.SpecRepo.Should().Be("~/dotfiles");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
