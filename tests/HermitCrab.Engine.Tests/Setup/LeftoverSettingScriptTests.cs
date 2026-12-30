using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>A setting's chezmoi script goes with the setting, so chezmoi stops running it on machines that haven't run it
/// yet, and adding it again isn't stuck on one a removal left. What a script is, HermitCrab's or the person's, is told by
/// what it holds and whether an item names it, never by its file name.</summary>
[TestClass]
public sealed class LeftoverSettingScriptTests
{
    private const string Spec = "/repo/hermitcrab.yaml";

    // A library setting with more than one published version. Not the keyboard repeat ones, which may stop being offered.
    private const string DragLock = "trackpad-draglock";

    private static readonly Tweak Newest = TweakCatalog.For(TargetOs.MacOS).Single(t => t.Id == DragLock);
    private static readonly Tweak Oldest = LibraryLoader.BuiltIn.Settings.Where(t => t.Id == DragLock && t.Os == "macos").MinBy(t => t.Version)!;

    private static string RepoScript(string id, TargetOs os = TargetOs.MacOS) =>
        $"/repo/.chezmoiscripts/run_onchange_{id}.{(os == TargetOs.Windows ? "ps1" : "sh")}.tmpl";

    // The script HermitCrab writes for a version of a library setting: what was there saved first, then the set command.
    private static string LibraryScript(Tweak tweak, TargetOs os) =>
        RepoActions.SetScript((tweak.Undo is { } undo ? SettingUndo.SaveScript(undo, os) + "\n" : "") + tweak.Set.Trim(), os);

    private static FakeTransport Mac(string spec = "items: []\n")
    {
        var transport = new FakeTransport().WithFile(Spec, spec);
        transport.Target = transport.Target with { Os = TargetOs.MacOS, HomeDirectory = "/Users/t" };
        return transport;
    }

    private static RepoActions Actions(FakeTransport transport) =>
        new(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [], []));

    private static CatalogItem InSpec(FakeTransport transport, string id) =>
        new(SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single(i => i.Id == id), null) { InSpec = true };

    private static string Setting(string yaml, string id, string check, TargetOs os, string? apply, string? tweak = null) =>
        RepoActions.WithItem(yaml, ItemKind.Setting, id, null, check, os, apply, tweak);

    private static Task<SetupResult> AddDragLockAsync(FakeTransport transport) =>
        Actions(transport).AddItemAsync(ItemKind.Setting, DragLock, null, Newest.Check, Newest.Set, tweak: DragLock);

    [TestMethod]
    public void The_setting_here_has_an_older_version_whose_script_differs()
    {
        Oldest.Version.Should().BeLessThan(Newest.Version);
        LibraryScript(Oldest, TargetOs.MacOS).Should().NotBe(LibraryScript(Newest, TargetOs.MacOS));
    }

    // ---- Remove ----

    [TestMethod]
    public async Task Removing_a_setting_takes_out_the_script_HermitCrab_wrote_for_it()
    {
        var transport = Mac();
        (await AddDragLockAsync(transport)).Problem.Should().BeNull();
        transport.Files.Should().ContainKey(RepoScript(DragLock));

        var result = await Actions(transport).RemoveAsync(InSpec(transport, DragLock));

        result.Summary.Should().Be($"Removed {DragLock} from hermitcrab.yaml. Also took out its script .chezmoiscripts/run_onchange_{DragLock}.sh.tmpl, "
            + "so chezmoi won't run it on machines that haven't run it yet. The setting stays as it is on this machine.");
        transport.Files.Should().NotContainKey(RepoScript(DragLock));
        transport.Files[Spec].Should().Be("items: []\n");
        transport.Calls.Should().BeEmpty("nothing on the machine changes");
    }

    /// <summary>A library setting's script goes only when it's exactly a published version's: an edited command inside
    /// HermitCrab's wrapper keeps it, since the library says what the command was.</summary>
    [TestMethod]
    public async Task A_library_settings_script_with_its_command_edited_stays()
    {
        var transport = Mac();
        await AddDragLockAsync(transport);
        var edited = LibraryScript(Newest, TargetOs.MacOS).Replace("-bool \"true\"", "-bool \"false\"", StringComparison.Ordinal);
        edited.Should().NotBe(LibraryScript(Newest, TargetOs.MacOS), "the test's replace has to have had something to replace");
        RepoActions.IsSettingScript(edited, TargetOs.MacOS).Should().BeTrue("it's still HermitCrab's wrapper, so only the library check keeps it");
        transport.WithFile(RepoScript(DragLock), edited);

        var removed = await Actions(transport).RemoveAsync(InSpec(transport, DragLock));

        removed.Summary.Should().Be($"Removed {DragLock} from hermitcrab.yaml. The setting stays as it is on this machine. Its script .chezmoiscripts/run_onchange_{DragLock}.sh.tmpl "
            + "stays in the repo: it isn't one HermitCrab writes, so it was changed or it's your own. chezmoi still runs it on machines that haven't run it yet.");
        transport.Files[RepoScript(DragLock)].Should().Be(edited);
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task An_older_versions_untouched_script_still_goes()
    {
        const string apply = $".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl";
        var transport = Mac(Setting("items: []\n", DragLock, Oldest.Check, TargetOs.MacOS, apply, Oldest.Ref.ToString()))
            .WithFile(RepoScript(DragLock), LibraryScript(Oldest, TargetOs.MacOS));

        var removed = await Actions(transport).RemoveAsync(InSpec(transport, DragLock));

        removed.Summary.Should().Contain($"Also took out its script {apply},");
        transport.Files.Should().NotContainKey(RepoScript(DragLock));
    }

    [TestMethod]
    public async Task A_script_another_item_names_stays_for_it()
    {
        const string apply = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        var yaml = Setting(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply), "dock-too", "true", TargetOs.MacOS, apply);
        var transport = Mac(yaml).WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS));

        var result = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));

        result.Summary.Should().Be($"Removed dock from hermitcrab.yaml. The setting stays as it is on this machine. Its script {apply} stays in the repo, for dock-too.");
        transport.Files.Should().ContainKey(RepoScript("dock"));
        RepoActions.ScriptOnRemove(InSpec(Mac(yaml), "dock").Item, SpecLoader.Parse(yaml).Spec!.Items, transport.Files[RepoScript("dock")])
            .Should().BeEquivalentTo(new SettingScriptFate(apply, false, ["dock-too"]), "the question says the same before the yes");
    }

    // ---- One script, however its path is spelled ----

    [TestMethod]
    [DataRow("./.chezmoiscripts/run_onchange_dock.sh.tmpl")]
    [DataRow(".chezmoiscripts\\run_onchange_dock.sh.tmpl")]
    [DataRow("././.chezmoiscripts/Run_Onchange_Dock.sh.tmpl")]
    public async Task A_script_an_item_names_another_way_is_still_in_use(string spelled)
    {
        const string apply = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        var hermits = RepoActions.SetScript("defaults write x y", TargetOs.MacOS);
        var yaml = Setting(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply), "dock-too", "true", TargetOs.MacOS, spelled);
        var transport = Mac(yaml).WithFile(RepoScript("dock"), hermits);

        // The remove question and the removal: it stays for dock-too.
        RepoActions.ScriptOnRemove(InSpec(transport, "dock").Item, SpecLoader.Parse(yaml).Spec!.Items, hermits)
            .Should().BeEquivalentTo(new SettingScriptFate(apply, false, ["dock-too"]));
        var removed = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));
        removed.Summary.Should().EndWith($"Its script {apply} stays in the repo, for dock-too.");
        transport.Files[RepoScript("dock")].Should().Be(hermits);

        // The load warning: dock-too names it.
        (await WarningsAsync(transport)).Should().BeEmpty();

        // Add: dock-too uses it, so adding dock again is refused and nothing is written.
        var spec = transport.Files[Spec];
        (await Actions(transport).AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x y")).Problem.Should().Be(
            $"{apply} already exists, and dock-too in hermitcrab.yaml uses it. Nothing was written. Remove dock-too first, or give this setting a different id.");
        transport.Files[Spec].Should().Be(spec);
    }

    [TestMethod]
    [DataRow("./.chezmoiscripts/run_onchange_dock.sh.tmpl")]
    [DataRow(".chezmoiscripts\\run_onchange_dock.sh.tmpl")]
    public async Task A_setting_naming_its_own_script_another_way_takes_it_out(string spelled)
    {
        var transport = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, spelled))
            .WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS));

        var removed = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));

        removed.Summary.Should().Contain($"Also took out its script {spelled},");
        transport.Files.Should().NotContainKey(RepoScript("dock"));
    }

    [TestMethod]
    public async Task The_windows_picker_sees_a_script_named_with_backslashes_is_in_use()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var sticky = TweakCatalog.For(TargetOs.Windows).Single(t => t.Id == "windows-sticky-keys-on");
        var script = BackendResults.Combine("/repo", $".chezmoiscripts/run_onchange_{sticky.Id}.ps1.tmpl", transport.Target);
        var spec = BackendResults.Combine("/repo", SpecLoader.FileName, transport.Target);
        var yaml = Setting("items: []\n", "my-sticky", "1 -eq 1", TargetOs.Windows, $"./.chezmoiscripts\\run_onchange_{sticky.Id}.ps1.tmpl");
        transport.WithFile(script, LibraryScript(sticky, TargetOs.Windows)).WithFile(spec, yaml);
        var item = new CatalogItem(SpecLoader.Parse(yaml).Spec!.Items.Single(), null) { InSpec = true };

        var refused = await new RepoActions(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [item], []))
            .SaveWindowsSettingsAsync([new WindowsChoice(sticky.Ref, sticky.Title)]);

        refused.Problem.Should().Be($"Keeping .chezmoiscripts/run_onchange_{sticky.Id}.ps1.tmpl. my-sticky in hermitcrab.yaml uses it. Nothing was written. Remove my-sticky first.");
        transport.Files[spec].Should().Be(yaml);
    }

    // ---- Remove looks at what the script holds ----

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_script_that_isnt_hermitcrabs_stays_when_its_setting_goes(bool addedTo)
    {
        const string apply = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        // The person's own, or HermitCrab's with lines added after it.
        var mine = addedTo ? RepoActions.SetScript("defaults write x y", TargetOs.MacOS) + "echo added\n" : "#!/bin/sh\ndefaults write x mine\n";
        var transport = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply)).WithFile(RepoScript("dock"), mine);

        var removed = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));

        removed.Summary.Should().Be($"Removed dock from hermitcrab.yaml. The setting stays as it is on this machine. Its script {apply} stays in the repo: "
            + "it isn't one HermitCrab writes, so it was changed or it's your own. chezmoi still runs it on machines that haven't run it yet.");
        transport.Files[RepoScript("dock")].Should().Be(mine);
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_script_that_changed_after_the_question_stays()
    {
        const string apply = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        var transport = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply))
            .WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS));
        var item = InSpec(transport, "dock");
        var asked = RepoActions.ScriptOnRemove(item.Item, [], transport.Files[RepoScript("dock")])!;
        asked.Goes.Should().BeTrue();

        // Still HermitCrab's shape, so it would go on its own; but it isn't what the question saw.
        var edited = RepoActions.SetScript("defaults write x other", TargetOs.MacOS);
        transport.WithFile(RepoScript("dock"), edited);
        var removed = await Actions(transport).RemoveAsync(item, asked);

        removed.Summary.Should().Be($"Removed dock from hermitcrab.yaml. The setting stays as it is on this machine. Its script {apply} stays in the repo: "
            + "it changed after you were asked. chezmoi still runs it on machines that haven't run it yet.");
        transport.Files[RepoScript("dock")].Should().Be(edited);

        // A question that said it stays keeps it, even when it has since become one HermitCrab writes.
        var again = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply)).WithFile(RepoScript("dock"), "#!/bin/sh\nmine\n");
        var stays = RepoActions.ScriptOnRemove(item.Item, [], "#!/bin/sh\nmine\n")!;
        stays.Changed.Should().BeTrue();
        again.WithFile(RepoScript("dock"), edited);
        (await Actions(again).RemoveAsync(InSpec(again, "dock"), stays)).Summary.Should().Contain("it changed after you were asked.");
        again.Files[RepoScript("dock")].Should().Be(edited);

        // Unchanged since the question, it goes.
        var same = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply)).WithFile(RepoScript("dock"), edited);
        var seen = RepoActions.ScriptOnRemove(item.Item, [], edited)!;
        (await Actions(same).RemoveAsync(InSpec(same, "dock"), seen)).Summary.Should().Contain($"Also took out its script {apply},");
        same.Files.Should().NotContainKey(RepoScript("dock"));
    }

    [TestMethod]
    public async Task A_setting_whose_script_is_missing_removes_as_before()
    {
        const string apply = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        var transport = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply));

        RepoActions.ScriptOnRemove(InSpec(transport, "dock").Item, [], null).Should().BeEquivalentTo(new SettingScriptFate(apply, false, [], Missing: true));
        var removed = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));

        removed.Problem.Should().BeNull();
        removed.Summary.Should().Be("Removed dock from hermitcrab.yaml. The setting stays as it is on this machine.");
        transport.Files.Keys.Should().Equal(Spec);
    }

    /// <summary>What a shared script, or one somewhere HermitCrab doesn't write, holds can't change what happens to it, so
    /// it's never read: a hand-written <c>apply</c> naming a folder, or a file that can't be read, doesn't stop the remove.</summary>
    [TestMethod]
    public async Task A_script_elsewhere_or_shared_is_never_read()
    {
        const string elsewhere = ".chezmoiscripts/run_onchange_after_my-dock.sh.tmpl";
        const string ours = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        var yaml = Setting(Setting(Setting("items: []\n", "mine", "true", TargetOs.MacOS, elsewhere), "dock", "true", TargetOs.MacOS, ours),
            "dock-too", "true", TargetOs.MacOS, ours);
        var transport = Mac(yaml).WithFile("/repo/" + elsewhere, "x").WithFile(RepoScript("dock"), "x");
        var reads = new List<string>();
        transport.FailRead = path =>
        {
            reads.Add(path);
            return path.Contains(".chezmoiscripts", StringComparison.Ordinal);
        };

        var mine = await Actions(transport).RemoveAsync(InSpec(transport, "mine"));
        var dock = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));

        mine.Problem.Should().BeNull();
        mine.Summary.Should().EndWith($"Its script {elsewhere} stays in the repo: HermitCrab didn't write it there, so it may be yours.");
        dock.Problem.Should().BeNull();
        dock.Summary.Should().EndWith($"Its script {ours} stays in the repo, for dock-too.");
        reads.Should().NotContain(p => p.Contains(".chezmoiscripts", StringComparison.Ordinal));
        SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Select(i => i.Id).Should().Equal("dock-too");
    }

    [TestMethod]
    public async Task An_unreadable_script_where_hermitcrab_writes_it_stays_and_the_entry_goes()
    {
        const string apply = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        var transport = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply))
            .WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS));
        transport.FailRead = path => path == RepoScript("dock");
        var item = InSpec(transport, "dock");
        var workspace = new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [], []);

        var asked = await RepoActions.ScriptOnRemoveAsync(workspace, item);
        var removed = await new RepoActions(workspace).RemoveAsync(item, asked);

        asked.Should().BeEquivalentTo(new SettingScriptFate(apply, false, [], Unreadable: true));
        removed.Problem.Should().BeNull();
        removed.Summary.Should().Be($"Removed dock from hermitcrab.yaml. The setting stays as it is on this machine. Its script {apply} stays in the repo: "
            + "it couldn't be read, so HermitCrab can't tell it's one it wrote.");
        transport.FailRead = null;
        transport.Files[RepoScript("dock")].Should().Be(RepoActions.SetScript("defaults write x y", TargetOs.MacOS));
        transport.Files[Spec].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_script_somewhere_HermitCrab_doesnt_write_one_stays()
    {
        const string apply = ".chezmoiscripts/run_onchange_after_my-dock.sh.tmpl";
        var transport = Mac(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply))
            .WithFile("/repo/" + apply, RepoActions.SetScript("defaults write x y", TargetOs.MacOS));

        var result = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));

        result.Summary.Should().Be($"Removed dock from hermitcrab.yaml. The setting stays as it is on this machine. Its script {apply} stays in the repo: HermitCrab didn't write it there, so it may be yours.");
        transport.Files.Should().ContainKey("/repo/" + apply);
    }

    [TestMethod]
    public async Task A_failed_write_part_way_puts_the_script_back()
    {
        var transport = Mac();
        await AddDragLockAsync(transport);
        var before = new Dictionary<string, string>(transport.Files);
        transport.FailWrite = path => path == Spec;

        var result = await Actions(transport).RemoveAsync(InSpec(transport, DragLock));

        result.Problem.Should().Be($"Couldn't take {DragLock} out (Can't write {Spec}.), so every file is as it was.");
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task Removing_a_windows_setting_from_a_mac_takes_out_its_powershell_script()
    {
        const string apply = ".chezmoiscripts/run_onchange_theme.ps1.tmpl";
        var transport = Mac(Setting("items: []\n", "theme", "1 -eq 1", TargetOs.Windows, apply))
            .WithFile(RepoScript("theme", TargetOs.Windows), RepoActions.SetScript("Set-ItemProperty a b 1", TargetOs.Windows));

        var result = await Actions(transport).RemoveAsync(InSpec(transport, "theme"));

        result.Summary.Should().Be($"Removed theme from hermitcrab.yaml. Also took out its script {apply}, so chezmoi won't run it on machines that haven't run it yet. "
            + "The setting stays as it is on each Windows machine.");
        transport.Files.Should().NotContainKey(RepoScript("theme", TargetOs.Windows));
    }

    [TestMethod]
    public async Task Removing_then_adding_the_same_setting_again_works()
    {
        var transport = Mac();
        await AddDragLockAsync(transport);
        await Actions(transport).RemoveAsync(InSpec(transport, DragLock));

        var again = await AddDragLockAsync(transport);

        again.Problem.Should().BeNull();
        again.Summary.Should().Be($"Added {DragLock} to hermitcrab.yaml, with a chezmoi script that sets it.");
        transport.Files[RepoScript(DragLock)].Should().Be(LibraryScript(Newest, TargetOs.MacOS));
    }

    // ---- Add again after a hand edit ----

    [TestMethod]
    public async Task Deleting_it_by_hand_then_adding_it_again_replaces_the_script_and_says_so()
    {
        var transport = Mac();
        await AddDragLockAsync(transport);
        transport.WithFile(Spec, "items: []\n");

        var again = await AddDragLockAsync(transport);

        again.Problem.Should().BeNull();
        again.Summary.Should().Be($"Added {DragLock} to hermitcrab.yaml, with a chezmoi script that sets it. It replaced the old .chezmoiscripts/run_onchange_{DragLock}.sh.tmpl, which no item used.");
        transport.Files[RepoScript(DragLock)].Should().Be(LibraryScript(Newest, TargetOs.MacOS));
        SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single().Id.Should().Be(DragLock);
    }

    [TestMethod]
    public async Task A_script_an_older_published_version_wrote_is_recognized_and_replaced()
    {
        var transport = Mac().WithFile(RepoScript(DragLock), LibraryScript(Oldest, TargetOs.MacOS));

        var again = await AddDragLockAsync(transport);

        again.Problem.Should().BeNull();
        transport.Files[RepoScript(DragLock)].Should().Be(LibraryScript(Newest, TargetOs.MacOS));
    }

    [TestMethod]
    public async Task A_script_the_person_changed_is_kept_and_nothing_is_written()
    {
        // The same script with the value it sets changed: still HermitCrab's shape, but not what any version wrote.
        var changed = LibraryScript(Oldest, TargetOs.MacOS).Replace("-bool \"true\"", "-bool \"false\"", StringComparison.Ordinal);
        changed.Should().NotBe(LibraryScript(Oldest, TargetOs.MacOS));
        var transport = Mac().WithFile(RepoScript(DragLock), changed);

        var again = await AddDragLockAsync(transport);

        again.Problem.Should().Be($".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl already exists, and it runs a different command from the one you're adding. "
            + "It may be from an earlier version of this setting. Nothing was written. Delete or rename it if nothing needs it, then add this again.");
        transport.Files[RepoScript(DragLock)].Should().Be(changed);
        transport.Files[Spec].Should().Be("items: []\n");

        // Lines after HermitCrab's wrapper make it a script of the person's.
        var added = LibraryScript(Oldest, TargetOs.MacOS) + "echo mine\n";
        transport.WithFile(RepoScript(DragLock), added);
        (await AddDragLockAsync(transport)).Problem.Should().Be($".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl already exists, and it isn't the script HermitCrab writes for {DragLock}: "
            + "it was changed, or it's your own. Nothing was written. Delete or rename it if nothing needs it, then add this again.");
        transport.Files[RepoScript(DragLock)].Should().Be(added);
    }

    [TestMethod]
    public async Task A_script_an_item_names_is_refused_whoever_wrote_it()
    {
        var yaml = Setting("items: []\n", "my-drag", "true", TargetOs.MacOS, $".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl");
        var transport = Mac(yaml).WithFile(RepoScript(DragLock), LibraryScript(Newest, TargetOs.MacOS));

        var again = await AddDragLockAsync(transport);

        again.Problem.Should().Be($".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl already exists, and my-drag in hermitcrab.yaml uses it. Nothing was written. "
            + "Remove my-drag first, or give this setting a different id.");
        transport.Files[Spec].Should().Be(yaml);
    }

    [TestMethod]
    public async Task A_setting_with_its_own_set_command_replaces_only_the_script_for_that_command()
    {
        var same = Mac().WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x new", TargetOs.MacOS));
        var replaced = await Actions(same).AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x new");
        replaced.Summary.Should().EndWith("It replaced the old .chezmoiscripts/run_onchange_dock.sh.tmpl, which no item used.");
        same.Files[RepoScript("dock")].Should().Be(RepoActions.SetScript("defaults write x new", TargetOs.MacOS));

        // HermitCrab's wrapper around another command, maybe an earlier one, or the person's own: either may hold their changes.
        foreach (var (kept, why) in new[]
        {
            (RepoActions.SetScript("defaults write x old\ndefaults write x more", TargetOs.MacOS),
                "it runs a different command from the one you're adding. It may be from an earlier version of this setting."),
            ("#!/bin/sh\ndefaults write x mine\n", "it isn't the script HermitCrab writes for this set command: it was changed, or it's your own."),
        })
        {
            var transport = Mac().WithFile(RepoScript("dock"), kept);
            (await Actions(transport).AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x new")).Problem.Should().Be(
                $".chezmoiscripts/run_onchange_dock.sh.tmpl already exists, and {why} Nothing was written. Delete or rename it if nothing needs it, then add this again.");
            transport.Files[RepoScript("dock")].Should().Be(kept);
            transport.Files[Spec].Should().Be("items: []\n");
        }
    }

    [TestMethod]
    public async Task A_library_script_no_item_uses_is_replaced_by_a_setting_with_its_own_command()
    {
        var transport = Mac().WithFile(RepoScript(DragLock), LibraryScript(Oldest, TargetOs.MacOS));

        var added = await Actions(transport).AddItemAsync(ItemKind.Setting, DragLock, null, "true", "defaults write x mine");

        added.Problem.Should().BeNull();
        added.Summary.Should().EndWith($"It replaced the old .chezmoiscripts/run_onchange_{DragLock}.sh.tmpl, which no item used.");
        transport.Files[RepoScript(DragLock)].Should().Be(RepoActions.SetScript("defaults write x mine", TargetOs.MacOS));
    }

    // ---- Scripts HermitCrab wrote, met somewhere else ----

    /// <summary>Barnaby's first example: a Mac setting taken out by hand, and the same id added on Linux with the same
    /// command. The file holds the Mac wrapper, which HermitCrab wrote and nobody touched.</summary>
    [TestMethod]
    public async Task A_mac_script_left_behind_is_replaced_when_the_setting_is_added_on_linux()
    {
        var mac = Mac();
        (await Actions(mac).AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x y")).Problem.Should().BeNull();
        var macScript = mac.Files[RepoScript("dock")];
        var linux = new FakeTransport().WithFile(Spec, "items: []\n").WithFile(RepoScript("dock"), macScript);
        linux.Target = linux.Target with { Os = TargetOs.Linux, HomeDirectory = "/home/t" };

        var added = await Actions(linux).AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x y");

        added.Problem.Should().BeNull();
        added.Summary.Should().EndWith("It replaced the old .chezmoiscripts/run_onchange_dock.sh.tmpl, which no item used.");
        linux.Files[RepoScript("dock")].Should().Be(RepoActions.SetScript("defaults write x y", TargetOs.Linux)).And.NotBe(macScript);
    }

    /// <summary>Barnaby's second example: pick choice A, switch the slot to B (the id and path stay A's), take the item out
    /// by hand, then pick A again. The file holds B's script, which HermitCrab wrote and nobody touched.</summary>
    [TestMethod]
    public async Task The_windows_picker_replaces_another_choices_script_left_in_its_place()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var library = TweakCatalog.LibraryFor(TargetOs.Windows);
        var a = TweakCatalog.For(TargetOs.Windows).Single(t => t.Id == "windows-sticky-keys-on");
        var b = library.First(t => t.Slot == a.Slot && t.Id != a.Id && t.HasScript);
        var script = BackendResults.Combine("/repo", $".chezmoiscripts/run_onchange_{a.Id}.ps1.tmpl", transport.Target);
        transport.WithFile(script, LibraryScript(b, TargetOs.Windows));

        var saved = await Actions(transport).SaveWindowsSettingsAsync([new WindowsChoice(a.Ref, a.Title)]);

        saved.Problem.Should().BeNull();
        saved.Summary.Should().EndWith($"Replaced the old .chezmoiscripts/run_onchange_{a.Id}.ps1.tmpl, which no item used.");
        transport.Files[script].Should().Be(LibraryScript(a, TargetOs.Windows));
    }

    [TestMethod]
    public async Task The_windows_picker_replaces_a_script_an_older_version_left()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var newest = TweakCatalog.For(TargetOs.Windows).Single(t => t.Id == "windows-sticky-keys-on");
        var oldest = LibraryLoader.BuiltIn.Settings.Where(t => t.Id == newest.Id).MinBy(t => t.Version)!;
        var script = BackendResults.Combine("/repo", $".chezmoiscripts/run_onchange_{newest.Id}.ps1.tmpl", transport.Target);
        transport.WithFile(script, LibraryScript(oldest, TargetOs.Windows));

        var saved = await Actions(transport).SaveWindowsSettingsAsync([new WindowsChoice(newest.Ref, newest.Title)]);

        saved.Problem.Should().BeNull();
        saved.Summary.Should().EndWith($"Replaced the old .chezmoiscripts/run_onchange_{newest.Id}.ps1.tmpl, which no item used.");
        transport.Files[script].Should().Be(LibraryScript(newest, TargetOs.Windows));

        var changed = new FakeTransport();
        changed.Target = transport.Target;
        changed.WithFile(script, LibraryScript(oldest, TargetOs.Windows) + "Write-Host mine\n");
        (await Actions(changed).SaveWindowsSettingsAsync([new WindowsChoice(newest.Ref, newest.Title)])).Problem.Should().Be(
            $"Keeping .chezmoiscripts/run_onchange_{newest.Id}.ps1.tmpl. It's already there, and it isn't the script HermitCrab writes for {newest.Id}: "
            + "it was changed, or it's your own. Nothing was written. Delete or rename it if nothing needs it, then save again.");
        changed.Files.Keys.Should().Equal(script);

        // HermitCrab's wrapper around a command no published version runs.
        var other = new FakeTransport();
        other.Target = transport.Target;
        other.WithFile(script, RepoActions.SetScript("Set-ItemProperty a b 1", TargetOs.Windows));
        (await Actions(other).SaveWindowsSettingsAsync([new WindowsChoice(newest.Ref, newest.Title)])).Problem.Should().Be(
            $"Keeping .chezmoiscripts/run_onchange_{newest.Id}.ps1.tmpl. It's already there, and it runs a different command from the one HermitCrab writes for {newest.Id}. "
            + "Nothing was written. Delete or rename it if nothing needs it, then save again.");
        other.Files.Keys.Should().Equal(script);

        // A script a hand-written item names is that item's, whoever wrote it: the refusal names the item.
        var spec = BackendResults.Combine("/repo", SpecLoader.FileName, transport.Target);
        var yaml = Setting("items: []\n", "my-sticky", "1 -eq 1", TargetOs.Windows, $".chezmoiscripts/run_onchange_{newest.Id}.ps1.tmpl");
        var named = new FakeTransport();
        named.Target = transport.Target;
        named.WithFile(script, LibraryScript(oldest, TargetOs.Windows)).WithFile(spec, yaml);
        var namedItem = new CatalogItem(SpecLoader.Parse(yaml).Spec!.Items.Single(), null) { InSpec = true };
        var refused = await new RepoActions(new Workspace(new CheckContext(named, named.Target, "/repo", new FleetState("t")), [namedItem], []))
            .SaveWindowsSettingsAsync([new WindowsChoice(newest.Ref, newest.Title)]);
        refused.Problem.Should().Be($"Keeping .chezmoiscripts/run_onchange_{newest.Id}.ps1.tmpl. my-sticky in hermitcrab.yaml uses it. Nothing was written. Remove my-sticky first.");
        named.Files[spec].Should().Be(yaml);
    }

    // ---- The warning on load ----

    private static Task<IReadOnlyList<SpecDiagnostic>> WarningsAsync(FakeTransport transport) =>
        RepoActions.LeftoverSettingScriptsAsync(transport, transport.Target, "/repo", SpecLoader.Parse(transport.Files[Spec]).Spec!.Items, CancellationToken.None);

    private static string Warning(string script) =>
        $"{script} is a setting's script, but no item in hermitcrab.yaml names it. chezmoi still runs it on each machine that hasn't run it yet. "
        + "Delete it from the repo to stop that, or add the setting again.";

    // HermitCrab's wrapper around a command no library setting runs: a set command of the person's own, written by Add or
    // by hand the same way, so it only looks like HermitCrab's.
    private static string LooksLike(string script) =>
        $"{script} looks like a script HermitCrab writes for a setting, but no item in hermitcrab.yaml uses it. chezmoi still runs it on each machine that hasn't run it yet. "
        + "If it isn't your own, delete it from the repo to stop that, or add the setting again.";

    /// <summary>The warning says what's known: a library setting's exact script is a setting's script; a command of the
    /// person's own in the same wrapper only looks like one, and may be theirs.</summary>
    [TestMethod]
    public async Task The_warning_calls_only_a_library_script_a_settings_script()
    {
        var transport = Mac()
            .WithFile(RepoScript(DragLock), LibraryScript(Newest, TargetOs.MacOS))
            .WithFile(RepoScript("mine"), RepoActions.SetScript("defaults write com.example.mine on -bool true", TargetOs.MacOS));

        (await WarningsAsync(transport)).Select(w => w.Message).Should().Equal(
            LooksLike(".chezmoiscripts/run_onchange_mine.sh.tmpl"),
            Warning($".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl"));
    }

    [TestMethod]
    public async Task A_leftover_setting_script_is_warned_about_and_nothing_else_is()
    {
        var node = RuntimeCatalog.Find("node")!;
        var transport = Mac(Setting("items: []\n", "named", "true", TargetOs.MacOS, ".chezmoiscripts/run_onchange_named.sh.tmpl"))
            // Leftovers: a library setting's, one with its own set command, and a Windows one written for a profile.
            .WithFile(RepoScript(DragLock), LibraryScript(Oldest, TargetOs.MacOS))
            .WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS))
            .WithFile(RepoScript("sticky-work", TargetOs.Windows), "{{ if eq (index . \"profile\") \"work\" -}}\n"
                + RepoActions.SetScript("Set-ItemProperty a b 1", TargetOs.Windows) + "{{ end -}}\n")
            // Not leftovers: one an item names, HermitCrab's other scripts, and the person's own.
            .WithFile(RepoScript("named"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS))
            .WithFile("/repo/" + RepoSetup.PackageScriptName + ".sh.tmpl", RepoSetup.BrewScript)
            .WithFile("/repo/" + RepoSetup.PackageScriptName + ".ps1.tmpl", RepoSetup.WingetScript)
            .WithFile("/repo/" + RepoSetup.MiseScriptName + ".sh.tmpl", RepoSetup.MiseScript)
            .WithFile("/repo/" + RepoSetup.MiseScriptName + ".ps1.tmpl", RepoSetup.MiseWindowsScript)
            .WithFile("/repo/" + RepoFonts.SourcePath(TargetOs.MacOS), RepoFonts.Script(TargetOs.MacOS))
            .WithFile("/repo/" + RepoFonts.SourcePath(TargetOs.Windows), RepoFonts.Script(TargetOs.Windows))
            .WithFile("/repo/" + WindowsFolders.SourcePath, WindowsFolders.Script())
            .WithFile(RepoScript("my-own"), "#!/bin/sh\ndefaults write x mine\n")
            .WithFile(RepoScript("my-copy"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS) + "echo after\n");
        foreach (var os in new[] { TargetOs.MacOS, TargetOs.Windows })
        {
            foreach (var (path, text) in ToolchainScripts.For(node, node.Installer(ToolchainInstaller.Fnm, os)!))
            {
                transport.WithFile("/repo/" + path, text);
            }
        }

        var warnings = await WarningsAsync(transport);

        warnings.Select(w => w.Message).Should().Equal(
            LooksLike(".chezmoiscripts/run_onchange_dock.sh.tmpl"),
            LooksLike(".chezmoiscripts/run_onchange_sticky-work.ps1.tmpl"),
            Warning($".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl"));
        warnings.Should().OnlyContain(w => w.Severity == DiagnosticSeverity.Warning);
        transport.Files.Keys.Should().Contain(RepoScript("dock"), "nothing is deleted");
    }

    /// <summary>The person's case: blocked by the old refusal, they added the keyboard repeat settings again under new ids.
    /// The old id's script and the new one's hold the same; only the one no item names is a leftover, and removing the new
    /// item takes out its own script alone.</summary>
    [TestMethod]
    public async Task A_copy_under_a_new_id_leaves_the_old_script_the_only_leftover()
    {
        string[] ids = ["keyboard-repeat-delay-shorter-than-settings", "keyboard-key-repeat-rate-faster-than-settings"];
        var yaml = "items: []\n";
        var transport = Mac();
        foreach (var id in ids)
        {
            // Any published version will do: every one stays in the library.
            var tweak = LibraryLoader.BuiltIn.Settings.Where(t => t.Id == id && t.Os == "macos").MinBy(t => t.Version)!;
            yaml = Setting(yaml, id + "-1", tweak.Check, TargetOs.MacOS, $".chezmoiscripts/run_onchange_{id}-1.sh.tmpl", tweak.Ref.ToString());
            transport.WithFile(RepoScript(id), LibraryScript(tweak, TargetOs.MacOS)).WithFile(RepoScript(id + "-1"), LibraryScript(tweak, TargetOs.MacOS));
        }

        transport.WithFile(Spec, yaml);

        (await WarningsAsync(transport)).Select(w => w.Message).Should().Equal(
            Warning($".chezmoiscripts/run_onchange_{ids[1]}.sh.tmpl"), Warning($".chezmoiscripts/run_onchange_{ids[0]}.sh.tmpl"));

        var removed = await Actions(transport).RemoveAsync(InSpec(transport, ids[0] + "-1"));

        removed.Summary.Should().Contain($"Also took out its script .chezmoiscripts/run_onchange_{ids[0]}-1.sh.tmpl,");
        transport.Files.Should().NotContainKey(RepoScript(ids[0] + "-1"));
        transport.Files.Should().ContainKey(RepoScript(ids[0])).And.ContainKey(RepoScript(ids[1])).And.ContainKey(RepoScript(ids[1] + "-1"));
        (await WarningsAsync(transport)).Select(w => w.Message).Should().Equal(
            Warning($".chezmoiscripts/run_onchange_{ids[1]}.sh.tmpl"), Warning($".chezmoiscripts/run_onchange_{ids[0]}.sh.tmpl"));
    }

    [TestMethod]
    public void Only_hermitcrabs_exact_wrapper_reads_as_a_setting_script()
    {
        var script = RepoActions.SetScript("echo {{x}}", TargetOs.Linux);

        RepoActions.IsSettingScript(script, TargetOs.Linux).Should().BeTrue();
        RepoActions.IsSettingScript(script.Replace("\n", "\r\n", StringComparison.Ordinal), TargetOs.Linux).Should().BeTrue("line endings aren't a change");
        RepoActions.IsSettingScript(script, TargetOs.MacOS).Should().BeFalse("it runs on Linux, not a Mac");
        RepoActions.IsSettingScript(RepoActions.SetScript(" ", TargetOs.Linux), TargetOs.Linux).Should().BeFalse("it runs nothing");
        RepoActions.IsSettingScript("{{ if eq (index . \"profile\") \"work\" -}}\n" + RepoActions.SetScript("x", TargetOs.Windows), TargetOs.Windows)
            .Should().BeFalse("its profile's condition isn't closed");
    }
}
