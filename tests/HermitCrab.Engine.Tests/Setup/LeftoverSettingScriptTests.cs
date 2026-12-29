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

    [TestMethod]
    public async Task A_script_another_item_names_stays_for_it()
    {
        const string apply = ".chezmoiscripts/run_onchange_dock.sh.tmpl";
        var yaml = Setting(Setting("items: []\n", "dock", "true", TargetOs.MacOS, apply), "dock-too", "true", TargetOs.MacOS, apply);
        var transport = Mac(yaml).WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x y", TargetOs.MacOS));

        var result = await Actions(transport).RemoveAsync(InSpec(transport, "dock"));

        result.Summary.Should().Be($"Removed dock from hermitcrab.yaml. The setting stays as it is on this machine. Its script {apply} stays in the repo, for dock-too.");
        transport.Files.Should().ContainKey(RepoScript("dock"));
        RepoActions.ScriptOnRemove(InSpec(Mac(yaml), "dock").Item, SpecLoader.Parse(yaml).Spec!.Items)
            .Should().BeEquivalentTo(new SettingScriptFate(apply, false, ["dock-too"]), "the question says the same before the yes");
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

        again.Problem.Should().Be($".chezmoiscripts/run_onchange_{DragLock}.sh.tmpl already exists, and it isn't the script HermitCrab writes for {DragLock}: "
            + "it was changed, or it's your own. Nothing was written. Delete or rename it if nothing needs it, then add this again.");
        transport.Files[RepoScript(DragLock)].Should().Be(changed);
        transport.Files[Spec].Should().Be("items: []\n");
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
    public async Task A_setting_with_its_own_set_command_replaces_hermitcrabs_wrapper_but_not_a_persons_script()
    {
        var leftover = Mac().WithFile(RepoScript("dock"), RepoActions.SetScript("defaults write x old", TargetOs.MacOS));
        var replaced = await Actions(leftover).AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x new");
        replaced.Summary.Should().EndWith("It replaced the old .chezmoiscripts/run_onchange_dock.sh.tmpl, which no item used.");
        leftover.Files[RepoScript("dock")].Should().Be(RepoActions.SetScript("defaults write x new", TargetOs.MacOS));

        var mine = Mac().WithFile(RepoScript("dock"), "#!/bin/sh\ndefaults write x mine\n");
        (await Actions(mine).AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x new")).Problem.Should().Be(
            ".chezmoiscripts/run_onchange_dock.sh.tmpl already exists, and it isn't a script HermitCrab wrote: it was changed, or it's your own. "
            + "Nothing was written. Delete or rename it if nothing needs it, then add this again.");
        mine.Files[RepoScript("dock")].Should().Be("#!/bin/sh\ndefaults write x mine\n");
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
            Warning(".chezmoiscripts/run_onchange_dock.sh.tmpl"),
            Warning(".chezmoiscripts/run_onchange_sticky-work.ps1.tmpl"),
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
