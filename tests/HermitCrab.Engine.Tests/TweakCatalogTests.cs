using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>The settings that ship in the library (library.json). These commands end up running on people's machines, so the shape of every one is
/// checked here as well as when the file is generated.</summary>
[TestClass]
public sealed class TweakCatalogTests
{
    private static readonly IReadOnlyList<Tweak> Mac = TweakCatalog.For(TargetOs.MacOS);
    private static readonly IReadOnlyList<Tweak> Windows = TweakCatalog.For(TargetOs.Windows);

    [TestMethod]
    public void It_ships_tweaks_for_macos_and_windows_and_none_for_linux()
    {
        Mac.Should().HaveCountGreaterThan(50).And.OnlyContain(t => t.Os == "macos");
        Windows.Should().HaveCountGreaterThan(10).And.OnlyContain(t => t.Os == "windows");
        TweakCatalog.For(TargetOs.Linux).Should().BeEmpty();
    }

    [TestMethod]
    public void Ids_are_unique_and_are_valid_spec_ids()
    {
        var all = Mac.Concat(Windows).ToList();

        all.Select(t => t.Id).Should().OnlyHaveUniqueItems();
        all.Should().OnlyContain(t => !t.Id.Contains(' '));
    }

    [TestMethod]
    public void Every_macos_tweak_is_one_plain_defaults_write()
    {
        var set = new Regex("""^defaults( -currentHost)? write [\w.-]+ "[^"$`\\]+" -(bool|int|float|string) "[^"$`\\]*"( && \{ killall [A-Za-z]+ 2>/dev/null \|\| true; })?$""");
        var check = new Regex("""^defaults( -currentHost)? read [\w.-]+ "[^"$`\\]+" 2>/dev/null \| grep -qxF "[^"$`\\]*"$""");

        Mac.Should().OnlyContain(t => set.IsMatch(t.Set) && check.IsMatch(t.Check));
    }

    /// <summary>Windows lets only administrators write under a Policies key, HKCU's included, so a library setting whose
    /// script touches one fails for a normal account with "access denied". The Add screen offers none: only the built-in
    /// administrator settings, which ask Windows for approval, write one. The five published before this was known stay in
    /// the library for the specs that pin them, named here, and any other one fails.</summary>
    [TestMethod]
    public void The_add_screen_offers_no_setting_that_writes_a_policies_key_except_through_an_administrator_setting()
    {
        var policies = new Regex(@"\\Policies(\\|'|$)", RegexOptions.IgnoreCase);
        bool Writes(Tweak t) => policies.IsMatch(t.Set) || policies.IsMatch(t.Check) || (t.Undo?.Registry ?? []).Any(v => policies.IsMatch(v.Path));

        var offered = TweakCatalog.LibraryFor(TargetOs.Windows).Where(t => t.MachineSlot is null).ToList();
        offered.Should().NotBeEmpty();
        offered.Where(Writes).Select(t => t.Ref.ToString()).Should().BeEmpty();

        LibraryLoader.BuiltIn.Settings.Where(t => t.Os == "windows" && Writes(t)).Select(t => t.Ref.ToString()).Should().BeEquivalentTo(
            "windows-hide-settings-home-on@1", "windows-hide-settings-home-off@1", "windows-standby-fix-on@1", "windows-standby-fix-off@1",
            "windows-new-outlook-on@1");
        TweakCatalog.LibraryFor(TargetOs.Windows).Should().Contain(t => t.MachineSlot != null && policies.IsMatch(t.Check),
            "the pattern does find a Policies key where there is one");
    }

    [TestMethod]
    public void Local_windows_settings_share_one_dword_between_their_choices_and_a_matching_fallback()
    {
        var pairs = Windows.Where(t => t.DefaultChoice is not null && t.Check.Contains("Get-ItemProperty", StringComparison.Ordinal)).GroupBy(t => t.Undo!.Slot).ToList();
        pairs.Should().HaveCount(28);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in pairs)
        {
            pair.Count().Should().BeInRange(2, 4, pair.Key);
            pair.Select(t => t.Choice).Should().OnlyHaveUniqueItems();
            pair.Select(t => t.Set).Should().OnlyHaveUniqueItems(pair.Key);
            pair.Select(t => t.DefaultChoice).Distinct().Should().ContainSingle();
            var fallback = pair.Single(t => t.Choice == t.DefaultChoice);
            var value = fallback.Undo!.Registry!.Single();
            keys.Add($"{value.Path}\\{value.Name}").Should().BeTrue(pair.Key);
            value.Type.Should().Be("DWord");
            value.Path.Should().NotContain("Policies");
            fallback.Set.Should().Contain($"-Value {value.Original} -Type DWord");
            foreach (var choice in pair)
            {
                choice.Undo!.Registry!.Single().Should().Be(value);
                choice.Description.Should().NotBeNullOrWhiteSpace();
                choice.Title.Should().Contain(choice.Choice!);
            }
        }
    }

    /// <summary>The values each Windows 11 Settings choice writes, from the sources the pull request that added them
    /// lists. The first is the usual default, which Undo falls back to.</summary>
    [TestMethod]
    [DataRow("windows-taskbar-app-buttons", "MMTaskbarMode", "All taskbars=0;Main and window's taskbar=1;Window's taskbar only=2")]
    [DataRow("windows-taskbar-combine", "TaskbarGlomLevel", "Always=0;When full=1;Never=2")]
    [DataRow("windows-taskbar-combine-other", "MMTaskbarGlomLevel", "Always=0;When full=1;Never=2")]
    [DataRow("windows-taskbar-small-buttons", "IconSizePreference", "When full=2;Always=0;Never=1")]
    [DataRow("windows-taskbar-flashing", "TaskbarFlashing", "On=1;Off=0")]
    [DataRow("windows-taskbar-show-desktop", "TaskbarSd", "On=1;Off=0")]
    [DataRow("windows-taskbar-share-window", "TaskbarSn", "On=1;Off=0")]
    [DataRow("windows-run-dialog", "Run", "Classic=0;Modern=1")]
    [DataRow("windows-hidden-files", "Hidden", "Hidden=2;Shown=1")]
    [DataRow("windows-protected-files", "ShowSuperHidden", "Hidden=0;Shown=1")]
    public void A_windows_setting_writes_the_value_settings_writes_for_each_choice(string slot, string name, string written)
    {
        var choices = written.Split(';');
        var setting = Windows.Where(t => t.Slot == slot).ToList();
        var advanced = @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        var path = name == "Run" ? advanced + @"\TaskbarDeveloperSettings" : advanced;

        setting.Select(t => $"{t.Choice}={Written(t)}").Should().BeEquivalentTo(choices);
        setting.Should().OnlyContain(t => t.DefaultChoice == choices[0].Split('=')[0]);
        setting[0].Undo!.Registry.Should().Equal(new RegistryValue(path, name, "DWord", choices[0].Split('=')[1]));
        foreach (var choice in setting)
        {
            var value = Written(choice);
            choice.Check.Should().Be($"exit [int](-not (((Get-ItemProperty '{path}' -ErrorAction SilentlyContinue).'{name}' -eq {value})))");
            choice.Id.Should().MatchRegex("^[a-z0-9-]+$");
        }

        string Written(Tweak t) => Regex.Match(t.Set, $@"-Path '{Regex.Escape(path)}' -Name '{name}' -Value (\d+) -Type DWord").Groups[1].Value;
    }

    [TestMethod]
    [DataRow("show apps only on their screen", "windows-taskbar-app-buttons")]
    [DataRow("monitor", "windows-taskbar-app-buttons")]
    [DataRow("display window", "windows-taskbar-app-buttons")]
    [DataRow("combine labels", "windows-taskbar-combine")]
    [DataRow("run", "windows-run-dialog")]
    [DataRow("Win+R", "windows-run-dialog")]
    [DataRow("modern", "windows-run-dialog")]
    [DataRow("hidden", "windows-hidden-files")]
    [DataRow("hidden", "windows-protected-files")]
    [DataRow("system files", "windows-hidden-files")]
    [DataRow("system files", "windows-protected-files")]
    [DataRow("dotfiles", "windows-hidden-files")]
    [DataRow("copilot key", "windows-copilot-key")]
    [DataRow("right ctrl", "windows-copilot-key")]
    public void A_search_in_its_owners_words_finds_the_setting(string query, string slot) =>
        Windows.Where(t => TweakCatalog.Matches(t, query)).Select(t => t.Slot).Should().Contain(slot);

    [TestMethod]
    public void Showing_apps_on_their_own_screen_says_it_needs_the_taskbar_on_all_displays() =>
        Windows.Where(t => t.Slot is "windows-taskbar-app-buttons" or "windows-taskbar-combine-other")
            .Should().OnlyContain(t => t.Description.Contains("taskbar shows on all", StringComparison.Ordinal));

    /// <summary>Its check reads only the stored value, which an older Windows keeps but ignores, so the advice says what it needs.</summary>
    [TestMethod]
    public void The_modern_run_dialog_says_which_windows_it_needs() =>
        Windows.Where(t => t.Slot == "windows-run-dialog").Should().HaveCount(2)
            .And.OnlyContain(t => t.Description.Contains("Needs Windows 11 25H2", StringComparison.Ordinal));

    /// <summary>The value each choice writes, in the order the picker lists them: the positions of the slider in System
    /// Settings › Keyboard (in steps of 15 ms) from the sources the pull request that added them lists, then one step past
    /// its end, named as beyond Settings. The default is what macOS uses while the key isn't set.</summary>
    [TestMethod]
    [DataRow("KeyRepeat", "Slow=120;Medium=30;Standard=6;Fast=2;Faster than Settings=1")]
    [DataRow("InitialKeyRepeat", "Long=120;Medium=68;Standard=25;Short=15;Shorter than Settings=10")]
    public void A_macos_keyboard_setting_writes_the_value_of_each_slider_position(string key, string written)
    {
        var slot = $"NSGlobalDomain.{key}";
        var setting = Mac.Where(t => t.Undo!.Slot == slot).ToList();

        setting.Select(t => $"{t.Choice}={Written(t)}").Should().Equal(written.Split(';'), "the choices keep the slider's order");
        setting.Should().OnlyContain(t => t.DefaultChoice == "Standard" && t.Category == "Keyboard");
        foreach (var choice in setting)
        {
            var value = Written(choice);
            choice.Undo.Should().Be(new TweakUndo(slot, "NSGlobalDomain", key), "Undo writes back or deletes this one key, restarting nothing");
            choice.Check.Should().Be($"defaults read NSGlobalDomain \"{key}\" 2>/dev/null | grep -qxF \"{value}\"");
            choice.Title.Should().Contain($" · {choice.Choice} ({int.Parse(value, CultureInfo.InvariantCulture) * 15} ms)");
            choice.Id.Should().MatchRegex("^keyboard-[a-z0-9-]+$");
        }

        string Written(Tweak t) => Regex.Match(t.Set, $"^defaults write NSGlobalDomain \"{key}\" -int \"(\\d+)\"$").Groups[1].Value;
    }

    [TestMethod]
    public void The_key_repeat_advice_says_when_it_applies_and_points_to_press_and_hold()
    {
        var choices = Mac.Where(t => t.DefaultChoice is not null).ToList();

        choices.Select(t => t.Undo!.Slot).Distinct().Should().BeEquivalentTo("NSGlobalDomain.KeyRepeat", "NSGlobalDomain.InitialKeyRepeat");
        choices.Should().OnlyContain(t => t.Description.Contains("from the next sign-in", StringComparison.Ordinal));
        var rate = choices.Where(t => t.Undo!.Key == "KeyRepeat").ToList();
        rate.Should().OnlyContain(t => t.Description.Contains("see Key held down behavior", StringComparison.Ordinal));
        Mac.Should().ContainSingle(t => t.Title.StartsWith("Key held down behavior", StringComparison.Ordinal) && t.Undo!.Key == "ApplePressAndHoldEnabled",
            "the advice names a setting the library has");
    }

    [TestMethod]
    [DataRow("key repeat", "NSGlobalDomain.KeyRepeat")]
    [DataRow("key repeat", "NSGlobalDomain.InitialKeyRepeat")]
    [DataRow("keyboard speed", "NSGlobalDomain.KeyRepeat")]
    [DataRow("keyboard speed", "NSGlobalDomain.InitialKeyRepeat")]
    [DataRow("repeat delay", "NSGlobalDomain.InitialKeyRepeat")]
    [DataRow("repeat rate", "NSGlobalDomain.KeyRepeat")]
    public void A_search_in_its_owners_words_finds_every_choice_of_the_macos_setting(string query, string slot) =>
        Mac.Where(t => t.Undo!.Slot == slot).Should().HaveCount(5).And.OnlyContain(t => TweakCatalog.Matches(t, query));

    /// <summary>Undo puts back what the script saved, even a slider position the library doesn't offer, and takes the key
    /// out when it wasn't set (a fresh Mac) or nothing was saved, so macOS goes back to its own default.</summary>
    [TestMethod]
    [DataRow("absent\n", "defaults delete NSGlobalDomain KeyRepeat")]
    [DataRow("integer\n12\n", "defaults write NSGlobalDomain KeyRepeat -int 12")]
    [DataRow(null, "defaults delete NSGlobalDomain KeyRepeat")]
    public async Task Undoing_a_key_repeat_choice_puts_back_what_was_there(string? saved, string command)
    {
        var fast = Mac.Single(t => t.Id == "keyboard-key-repeat-rate-fast");
        var transport = new FakeTransport();
        if (saved is not null)
        {
            transport.WithFile("/Users/tester/Library/Application Support/HermitCrab/undo/NSGlobalDomain.KeyRepeat", saved);
        }

        var item = new CatalogItem(new SpecItem(fast.Id, ItemKind.Setting) { Check = fast.Check, Tweak = fast.Id }, null) { InSpec = true };
        var plan = await SettingUndo.PlanAsync(transport, transport.Target, item);

        plan!.Shown.Select(c => c.Display).Should().Equal(command);
    }

    /// <summary>The picker gives a local setting's advice two lines in an 80-column terminal.</summary>
    [TestMethod]
    public void Local_advice_fits_two_lines_of_the_picker()
    {
        foreach (var tweak in Mac.Concat(Windows).Where(t => t.DefaultChoice is not null))
        {
            var lines = 1;
            var width = 0;
            foreach (var word in tweak.Description.Split(' '))
            {
                width += (width == 0 ? 0 : 1) + word.Length;
                if (width > 72)
                {
                    lines++;
                    width = word.Length;
                }
            }

            lines.Should().BeLessThanOrEqualTo(2, tweak.Id);
        }
    }

    [TestMethod]
    public void Every_windows_tweak_stays_in_hkcu_and_its_check_sets_the_exit_code()
    {
        Windows.Should().OnlyContain(t => t.Check.StartsWith("exit [int](-not (", StringComparison.Ordinal), "a bare -eq always exits 0");
        Windows.Should().OnlyContain(t => !t.Set.Contains("HKLM", StringComparison.OrdinalIgnoreCase) && !t.Check.Contains("HKLM", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>New-Item -Force on a registry key that exists deletes the values in it.</summary>
    [TestMethod]
    public void Windows_only_creates_a_key_that_isnt_there()
    {
        var forced = new Regex(@"New-Item -Path '[^']+' -Force");

        foreach (var tweak in Windows)
        {
            forced.Matches(tweak.Set).Should().OnlyContain(m => tweak.Set.Contains($"if (-not (Test-Path '{m.Value.Split('\'')[1]}')) {{ {m.Value}", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void Every_tweak_makes_a_spec_item_that_loads()
    {
        foreach (var tweak in Mac.Concat(Windows))
        {
            var yaml = RepoActions.WithItem("items: []\n", ItemKind.Setting, tweak.Id, tweak.Description, tweak.Check, tweak.Os == "macos" ? TargetOs.MacOS : TargetOs.Windows, ".chezmoiscripts/x.sh.tmpl");

            var parsed = SpecLoader.Parse(yaml, "t");

            parsed.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error, tweak.Id);
            parsed.Spec!.Items.Single().Check.Should().Be(tweak.Check);
        }
    }

    /// <summary>Undo writes back the key the tweak's own set writes, and restarts the app it restarts.</summary>
    [TestMethod]
    public void Every_macos_tweak_has_undo_data_for_the_key_its_set_writes()
    {
        foreach (var tweak in Mac)
        {
            var undo = tweak.Undo;
            undo.Should().NotBeNull(tweak.Id);
            var host = undo!.CurrentHost ? " -currentHost" : "";
            tweak.Set.Should().StartWith($"defaults{host} write {undo.Domain} \"{undo.Key}\" ", tweak.Id);
            tweak.Check.Should().StartWith($"defaults{host} read {undo.Domain} \"{undo.Key}\"", tweak.Id);
            if (undo.Restart is { } app)
            {
                tweak.Set.Should().EndWith($" && {{ killall {app} 2>/dev/null || true; }}", tweak.Id);
            }
            else
            {
                tweak.Set.Should().NotContain("killall", tweak.Id);
            }

            undo.Slot.Should().MatchRegex("^[A-Za-z0-9._-]+$", "it names a file");
        }
    }

    /// <summary>With nobody logged in at the desktop there's no Finder or Dock, and killall exits 1: the value is written
    /// all the same, so the setting's script must succeed. A write that fails still fails it, and restarts nothing.
    /// Every set runs here as the setting's chezmoi script runs it (<c>set -e</c>), with <c>defaults</c> and <c>killall</c>
    /// stood in for by shell functions, so nothing on this machine changes.</summary>
    [TestMethod]
    [OSCondition(OperatingSystems.Linux | OperatingSystems.OSX)]
    public async Task No_macos_tweak_fails_because_the_app_it_restarts_isnt_running()
    {
        var script = new StringBuilder("""
            defaults() { return $write; }
            killall() { echo killall >> "$log"; echo "No matching processes belonging to you were found" >&2; return 1; }

            """);
        foreach (var tweak in Mac)
        {
            foreach (var write in (int[])[0, 1])
            {
                script.Append($"write={write}; log=$(mktemp); (set -e\n{tweak.Set}\n); echo \"{tweak.Id} {write} $? $(wc -l < \"$log\" | tr -d ' ')\"; rm -f \"$log\"\n");
            }
        }

        var run = await CliRunner.RunAsync("/bin/sh", null, ["-s"], timeout: TimeSpan.FromSeconds(30), stdin: script.ToString());

        run.Ok.Should().BeTrue(run.Stderr);
        var results = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')).ToList();
        results.Should().HaveCount(Mac.Count * 2);
        foreach (var tweak in Mac)
        {
            var restarts = tweak.Undo?.Restart is null ? "0" : "1";
            results.Should().ContainEquivalentOf((string[])[tweak.Id, "0", "0", restarts], "{0} is written, and its restart is tried", tweak.Id);
            results.Should().Contain(r => r[0] == tweak.Id && r[1] == "1" && r[2] != "0" && r[3] == "0", "{0}'s failed write fails it, restarting nothing", tweak.Id);
        }
    }

    [TestMethod]
    public void Every_windows_tweak_has_undo_data_for_each_value_its_set_writes()
    {
        foreach (var tweak in Windows.Where(t => t.ByHand is null))
        {
            var registry = tweak.Undo?.Registry;
            registry.Should().NotBeNullOrEmpty(tweak.Id);
            foreach (var value in registry!)
            {
                // Hide All apps snapshots the shared layout without replacing it.
                if (tweak.Id != "windows-start-all-apps-hidden" || value.Name != "AllAppsViewMode")
                {
                    tweak.Set.Should().Contain($"-ItemProperty -Path '{value.Path}' -Name '{value.Name}' ", tweak.Id);
                }
                value.Path.Should().StartWith("HKCU:", tweak.Id);
            }

            // And the other way: every value the set writes has its undo entry, so none is left unrestored.
            Regex.Matches(tweak.Set, @"(?:Set|Remove)-ItemProperty -Path '([^']+)' -Name '([^']+)' ")
                .Should().OnlyContain(m => registry.Any(value => value.Path == m.Groups[1].Value && value.Name == m.Groups[2].Value), tweak.Id);

            tweak.Undo!.Slot.Should().MatchRegex("^[A-Za-z0-9._-]+$", "it names a file");
        }
    }

    [TestMethod]
    public void A_setting_is_from_the_library_only_when_it_records_the_tweak_and_still_has_its_check()
    {
        var tweak = Mac.First();
        SpecItem Setting(string? recorded, string check) => new("x", ItemKind.Setting) { Tweak = recorded, Check = check };

        TweakCatalog.ForSetting(Setting(tweak.Id, tweak.Check), TargetOs.MacOS).Should().Be(tweak);
        TweakCatalog.ForSetting(Setting(null, tweak.Check), TargetOs.MacOS).Should().BeNull("a hand-written setting reusing a library check isn't from the library");
        TweakCatalog.ForSetting(Setting(tweak.Id, tweak.Check + " && true"), TargetOs.MacOS).Should().BeNull("its check changed, so it may not be that setting any more");
        TweakCatalog.ForSetting(Setting(tweak.Id, tweak.Check), TargetOs.Windows).Should().BeNull("it's a macOS tweak");
        TweakCatalog.ForSetting(Setting("no-such-tweak", tweak.Check), TargetOs.MacOS).Should().BeNull();
    }

    /// <summary>A slot names the file the old value is saved in, inside HermitCrab's undo folder: it must stay one plain
    /// file name there, whatever upstream calls a tweak.</summary>
    [TestMethod]
    public void No_slot_can_name_a_file_outside_the_undo_folder()
    {
        foreach (var tweak in Mac.Concat(Windows).Where(t => t.ByHand is null))
        {
            var slot = tweak.Undo!.Slot;
            slot.Should().MatchRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$", tweak.Id);
            slot.Should().NotContain("..", tweak.Id);
            foreach (var os in new[] { TargetOs.MacOS, TargetOs.Windows })
            {
                var target = new FakeTransport().Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
                var folder = SettingUndo.Folder(target);
                var file = SettingUndo.SavedFile(tweak.Undo, target);
                file.Should().StartWith(folder + (os == TargetOs.Windows ? "\\" : "/"));
                file[(folder.Length + 1)..].Should().NotContainAny("/", "\\");
            }
        }
    }

    [TestMethod]
    public void Every_word_of_a_search_must_match_somewhere()
    {
        var tweak = new Tweak("x", "macos", "Dock", "Autohide: true", "Hide it when the mouse is out", null, "c", "s");

        TweakCatalog.Matches(tweak, "DOCK mouse").Should().BeTrue();
        TweakCatalog.Matches(tweak, "dock finder").Should().BeFalse();
        TweakCatalog.Matches(tweak, "  ").Should().BeTrue();
    }
}
