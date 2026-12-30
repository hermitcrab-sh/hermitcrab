using HermitCrab.Engine.Backends;
using HermitCrab.Ui.Settings;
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

    private static async Task<(SettingsViewModel Settings, StatusViewModel Status, HermitCrabPreferences Prefs)> Build()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var prefs = new HermitCrabPreferences();
        var settings = new SettingsViewModel(prefs, "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found));
        await settings.LoadAsync();
        return (settings, rig.Status, prefs);
    }

    [TestMethod]
    public async Task Loading_inserts_the_backends_and_keeps_the_selected_row()
    {
        var (settings, _, _) = await Build();

        settings.Rows.Where(r => r.Kind == SettingKind.Backend).Select(r => r.Label).Should().Equal("chezmoi", "brew", "winget");
        settings.Selected.Label.Should().Be("Group status by", "the selection stays where it was while the backends loaded");
    }

    /// <summary>Turning "show ok items expanded" off closes Ok, which takes a selected Ok item off the list; the
    /// selection then still pointed at it, so the detail and the commands acted on a hidden item (cubic's review of
    /// #6). It moves to Ok's header, as <c>h</c> would.</summary>
    [TestMethod]
    public async Task Closing_ok_from_settings_moves_a_selected_ok_item_to_its_header()
    {
        var rig = StatusRig.Build(options: new StatusOptions(ShowOkExpanded: true));
        await rig.Status.CheckAsync();
        var prefs = new HermitCrabPreferences();
        prefs.Status.ShowOkExpanded = true;
        var settings = new SettingsViewModel(prefs, "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found));
        var git = rig.Status.Items.Single(i => i.Id == "git");
        rig.Status.Select(git);
        rig.Status.Rows.Should().Contain(git, "Ok is open");

        settings.SelectedIndex = settings.Rows.ToList().FindIndex(r => r.Label == "Show ok items expanded");
        settings.Activate();

        prefs.Status.ShowOkExpanded.Should().BeFalse();
        rig.Status.Rows.Should().NotContain(git, "Ok is closed");
        rig.Status.Selected.Should().BeOfType<GroupViewModel>().Which.Group.Should().Be(DisplayGroup.Ok);
        rig.Status.Rows.Should().Contain(rig.Status.Selected!);
        rig.Status.SelectedItem.Should().BeNull("nothing hidden is selected");
    }

    [TestMethod]
    public async Task Toggles_change_the_preferences_and_apply_to_the_status_screen_at_once()
    {
        var (settings, status, prefs) = await Build();

        settings.SelectedIndex = settings.Rows.ToList().FindIndex(r => r.Label == "Confirm before Fix all");
        settings.Activate();
        prefs.Status.ConfirmFixAll.Should().BeFalse();
        status.Options.ConfirmFixAll.Should().BeFalse("Fix all stops asking straight away");

        settings.Move(1);
        settings.Activate();
        prefs.Status.CommitTicks.Should().BeTrue();
        status.Options.CommitTicks.Should().BeTrue();

        settings.Move(1);
        settings.Activate();
        prefs.Status.ShowOkExpanded.Should().BeTrue();
        status.Groups.Single(g => g.Group == DisplayGroup.Ok).IsExpanded.Should().BeTrue();
    }

    /// <summary>Library updates start on; ␣ turns them off, and off is what's saved.</summary>
    [TestMethod]
    public async Task Library_updates_start_on_and_space_turns_them_off_in_the_saved_preferences()
    {
        var (settings, _, prefs) = await Build();
        prefs.Status.LibraryUpdates.Should().BeTrue("on by default");

        settings.Selected = settings.Rows.Single(r => r.Label == SettingsViewModel.LibraryUpdatesLabel);
        settings.Selected.IsToggle.Should().BeTrue();
        settings.Selected.IsOn.Should().BeTrue();
        settings.Activate();

        prefs.Status.LibraryUpdates.Should().BeFalse();
        // As PreferencesService writes and reads it.
        var options = new System.Text.Json.JsonSerializerOptions
        {
            TypeInfoResolver = HermitCrabPreferences.JsonResolver,
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };
        var json = System.Text.Json.JsonSerializer.Serialize(prefs, options);
        json.Should().Contain("\"libraryUpdates\": false");
        System.Text.Json.JsonSerializer.Deserialize<HermitCrabPreferences>(json, options)!.Status.LibraryUpdates.Should().BeFalse();
        System.Text.Json.JsonSerializer.Deserialize<HermitCrabPreferences>("{\"status\":{}}", options)!.Status.LibraryUpdates
            .Should().BeTrue("a file that doesn't say gets the default");
    }

    [TestMethod]
    public async Task Enter_edits_the_spec_repo_and_escape_abandons_the_edit()
    {
        var (settings, _, prefs) = await Build();
        settings.Selected = settings.Rows.Single(r => r.Label == "Spec repo");

        settings.Activate();
        foreach (var c in "~/dotfiles")
        {
            settings.Type(c);
        }

        settings.Commit();
        prefs.Status.SpecRepo.Should().Be("~/dotfiles");

        settings.Activate();
        settings.Type('x');
        settings.CancelEdit();
        prefs.Status.SpecRepo.Should().Be("~/dotfiles", "esc throws the edit away");
        settings.Editing.Should().BeNull();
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

    [TestMethod]
    public void Settings_shows_the_machines_profile_and_it_cant_be_edited_there()
    {
        var rig = StatusRig.Build(profile: "standard", repoProfiles: ["standard", "minimal-dev"]);
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found));

        var row = settings.Rows.Single(r => r.Label == "This machine's profile");
        row.Text.Should().Be("standard");

        settings.Selected = row;
        settings.Activate();
        settings.Editing.Should().BeNull("the active profile is read-only");
    }

    [TestMethod]
    public void A_repo_without_profiles_has_no_profile_row()
    {
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", StatusRig.Build().Status, _ => Task.FromResult(Found));

        settings.Rows.Should().NotContain(r => r.Label == "This machine's profile");
        settings.Rows.Should().NotContain(r => r.Label == "Add a profile" || r.Label == "Enable profiles");
    }

    [TestMethod]
    [DataRow(true, null, true)]
    [DataRow(true, "2026.12.0", false)]
    [DataRow(false, null, false)]
    public async Task Mise_is_missing_only_when_applicable_and_not_found(bool applies, string? version, bool missing)
    {
        var status = StatusRig.Build().Status;
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", status,
            _ => Task.FromResult<IReadOnlyList<BackendStatus>>([new("mise", applies, version, "")]));
        await settings.LoadAsync();

        settings.MiseMissing.Should().BeFalse();
        settings.Selected = settings.Rows.Single(r => r.Label == "mise");
        settings.MiseMissing.Should().Be(missing);
    }

    [TestMethod]
    [DataRow("brew", "Homebrew is one of HermitCrab's prerequisites")]
    [DataRow("chezmoi", "It's one of HermitCrab's prerequisites")]
    [DataRow("winget", "App Installer from the Microsoft Store")]
    public async Task Each_missing_backend_says_how_to_get_it(string name, string says)
    {
        var status = StatusRig.Build().Status;
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", status,
            _ => Task.FromResult<IReadOnlyList<BackendStatus>>([new(name, true, null, "not found")]));

        await settings.LoadAsync();

        settings.Rows.Single(r => r.Label == name).Help.Should().Contain(says).And.NotContain("put it on PATH");
    }
}
