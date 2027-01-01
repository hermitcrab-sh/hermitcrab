using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileEditorTests
{
    [TestMethod]
    public void Profile_recipe_cannot_follow_a_rename_or_inherited_override_to_an_unrelated_package()
    {
        const string source = """
            groups: {base: {apps: [{id: cask:tailscale-app, recipe: tailscale@1}]}}
            profiles: {work: {includes: [base]}}
            """;
        var draft = new ProfileEditor(source);
        var field = draft.Fields("base").Single();
        var other = field with { Id = "cask:firefox" };
        Action rename = () => draft.Change("base", false, field, other);
        Action replace = () => draft.Change("work", true, null, other);
        rename.Should().Throw<InvalidOperationException>().WithMessage("*tailscale@1*cask:firefox*");
        replace.Should().Throw<InvalidOperationException>().WithMessage("*tailscale@1*cask:firefox*");
        draft.Yaml.Should().Be(source);
        draft.Change("base", false, field, field with { Id = "winget:Tailscale.Tailscale" })
            .Fields("base").Single().Recipe.Should().Be(field.Recipe);
    }

    [TestMethod]
    public void Missing_pin_must_match_the_selected_profiles_inherited_section_id_os_and_version()
    {
        const string yaml = """
            groups:
              base: {apps: [{id: cask:tailscale-app, os: macos, recipe: tailscale@999}]}
              other: {apps: [{id: cask:firefox, os: macos, recipe: tailscale@999}]}
            profiles:
              work: {includes: [base]}
              home: {includes: [other]}
            """;
        var draft = new ProfileEditor(yaml);
        var field = draft.Fields("base").Single();
        foreach (var changed in new[]
        {
            field with { Section = "cli" },
            field with { Id = "cask:firefox" },
            field with { PackageOs = null },
            field with { Recipe = new("tailscale", 998) },
            draft.Fields("other").Single(),
        })
        {
            Action replace = () => draft.Change("work", true, null, changed);
            replace.Should().Throw<InvalidOperationException>().WithMessage("*Cannot use tailscale@*");
        }
        draft.Yaml.Should().Be(yaml);
    }

    [TestMethod]
    public void Excluded_package_cannot_supply_a_missing_recipe_to_a_new_override()
    {
        const string yaml = """
            groups: {base: {apps: [{id: cask:tailscale-app, recipe: tailscale@999}]}}
            profiles: {work: {includes: [base], excludes: [apps.cask:tailscale-app]}}
            """;
        var draft = new ProfileEditor(yaml);
        var field = draft.Fields("base").Single();
        Action replace = () => draft.Change("work", true, null, field);
        replace.Should().Throw<InvalidOperationException>().WithMessage("*Cannot use tailscale@999*");
        draft.Yaml.Should().Be(yaml);
    }

    [TestMethod]
    public void Overriding_with_a_different_compatible_package_does_not_copy_custom_setup()
    {
        const string yaml = """
            groups:
              base:
                apps: [{id: cask:tailscale-app, recipe: tailscale@1, setup-check: mine, setup-launch: start, setup-wait: true}]
            profiles: {work: {includes: [base]}}
            """;
        var draft = new ProfileEditor(yaml);
        var field = draft.Fields("base").Single();
        var changed = draft.Change("work", true, null, field with { Id = "winget:Tailscale.Tailscale" });
        var entry = ProfileComposer.Preview(changed.Yaml, "work", TargetOs.Windows).Items.Single(i => i.Key == "apps.winget:Tailscale.Tailscale");
        var package = (ProfileComposer.PackageChoice)entry.Choice!;
        package.Recipe.Should().Be(field.Recipe);
        package.SetupCheck.Should().BeNull();
        package.SetupLaunch.Should().BeNull();
        package.SetupWait.Should().BeFalse();
    }

    private const string Yaml = """
        # favourite tools
        groups:
          base: # shared
            cli:
              - git # source control
              - jq
            manual:
              vpn: Sign in # instructions
          dev: {apps: [vscode], toolchains: {node: {via: fnm, versions: ["22"]}}}
        profiles:
          home:
            includes:
              - base # always
          office: {includes: [dev, base]} # workplace
        """;

    [TestMethod]
    [DataRow("cli: [{id: jq, stage: 10, setup-check: ready}, git]")]
    [DataRow("cli:\n    - id: jq\n      stage: 10\n      setup-check: ready\n    - git")]
    public void Package_mappings_keep_options_when_the_list_or_package_name_changes(string list)
    {
        var editor = new ProfileEditor($"groups:\n  tools:\n    {list.Replace("\n", "\n  ")}\nprofiles: {{office: {{includes: [tools]}}}}");
        editor = editor.Change("tools", false, null, new("cli", "mise"));
        var git = editor.Fields("tools").Single(f => f.Id == "git");
        editor = editor.Change("tools", false, git, git with { Id = "ripgrep" });
        var jq = editor.Fields("tools").Single(f => f.Id == "jq");
        editor = editor.Change("tools", false, jq, jq with { Id = "fnm" });
        editor.Yaml.Should().Contain("id: fnm").And.Contain("stage: 10").And.Contain("setup-check: ready");
        editor = editor.Change("tools", false, editor.Fields("tools").Single(f => f.Id == "fnm"), null);
        editor.Fields("tools").Select(f => f.Id).Should().Equal("ripgrep", "mise");
        editor.Yaml.Should().NotContain("stage:");
    }

    [TestMethod]
    public void Rename_toggle_remove_update_references_and_preserve_other_text()
    {
        var source = Yaml.ReplaceLineEndings("\r\n");
        var draft = new ProfileEditor(source).Rename("base", "tools", false);
        draft.Yaml.Should().Be(source.Replace("base", "tools"));
        draft = draft.Toggle("home", "dev").Rename("office", "work", true).Create("minimal", true);
        Preview(draft, "home").Profiles["home"].Should().Equal("tools", "dev");
        draft = draft.Rename("dev", null, false).Rename("minimal", null, true);
        Preview(draft, "work").Profiles["work"].Should().Equal("tools");
        draft.Yaml.Should().Contain("git # source control\r\n").And.Contain("# workplace").And.Contain("# always");
        draft.Review(source).Errors.Should().BeEmpty();
        draft = draft.Rename("tools", null, false);
        Preview(draft, "home").Groups.Should().BeEmpty();
        Preview(draft, "work").Profiles["work"].Should().BeEmpty();
        draft.Yaml.Should().Contain("# shared").And.Contain("# instructions");
    }

    [TestMethod]
    public void Every_group_section_can_be_added_changed_and_removed_in_flow_mappings()
    {
        var draft = new ProfileEditor(ProfileEditor.Blank).Create("work", false).Toggle("personal", "work");
        ProfileField[] fields =
        [
            new("apps", "chrome"), new("cli", "jq"), new("dotfiles", ".gitconfig"), new("fonts", "fonts/JetBrains Mono"),
            new("toolchains", "node", "22, 24", Via: "fnm", Default: "24"),
            new("manual", "vpn", "Sign in: don't skip #1"), new("wishes", "vpn", "Automate it"),
            new("settings", "show-hidden-files", "true", "macos"), new("folders", "documents", @"C:\Work"),
            new("settings", "my-dock", Platform: "macos", Check: ".hermitcrab/settings/check.sh", Apply: ".hermitcrab/settings/apply.sh"),
        ];
        foreach (var field in fields)
        {
            draft = draft.Change("work", false, null, field);
        }

        draft.Review(null).Errors.Should().BeEmpty();
        draft.Fields("work").Should().HaveCount(fields.Length);
        foreach (var field in draft.Fields("work"))
        {
            var edited = field.Section switch
            {
                "toolchains" => field with { Value = "24" },
                "folders" => field with { Value = @"C:\Docs" },
                "settings" when field.Check is not null => field with { Note = "Keep this" },
                "settings" => field with { Value = "false" },
                _ when field.IsList => field with { Id = field.Id + "-2" },
                _ => field with { Value = "Reworded" },
            };
            draft = draft.Change("work", false, field, edited);
            var updated = draft.Fields("work").Single(f => f.Key == edited.Key);
            updated.Should().NotBe(field);
            draft = draft.Change("work", false, updated, null);
        }

        draft.Fields("work").Should().BeEmpty();
        draft.Review(null).Errors.Should().BeEmpty();
    }

    [TestMethod]
    public void Import_block_mapping_and_override_resolve_only_the_selected_profile()
    {
        var text = ProfileEditor.AddGroup(Yaml, "other", "toolchains:\n  node: {via: mise, versions: ['24']}");
        var draft = new ProfileEditor(text).Toggle("office", "other");
        draft.Review(Yaml).Errors.Should().Contain(e => e.Contains("Conflicting installers"));
        var resolved = draft.Change("office", true, null, new("toolchains", "node", "24", Via: "fnm"));
        resolved.Review(Yaml).Affected.Should().Equal("office");
        resolved.Review(Yaml).Errors.Should().BeEmpty();
        Preview(resolved, "home").Items.Should().NotContain(i => i.Key == "toolchains.node");
        var excluded = resolved.Exclude("office", "toolchains.node");
        excluded.Review(Yaml).Errors.Should().Contain(e => e.Contains("both excludes and overrides"));
        excluded = excluded.Change("office", true, excluded.Fields("office", true).Single(), null);
        Preview(excluded, "office").Items.Should().NotContain(i => i.Key == "toolchains.node");
        excluded.Review(Yaml).Errors.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Save_rechecks_file_and_links_and_keeps_unrelated_comments_and_stable_task_id()
    {
        const string path = "/repo/hermitcrab.yaml";
        var fake = new FakeTransport().WithFile(path, Yaml);
        var draft = new ProfileEditor(Yaml);
        var task = draft.Fields("base").Single(f => f.Section == "manual");
        draft = draft.Change("base", false, task, task with { Value = "New wording" });
        draft.Review(Yaml).Affected.Should().Equal("home", "office");
        await draft.SaveAsync(fake, "/repo", Yaml);
        fake.Files[path].Should().Be(Yaml.Replace("Sign in", "'New wording'"));
        fake.FailWrite = _ => true;
        await draft.SaveAsync(fake, "/repo", draft.Yaml);
        Func<Task> stale = () => draft.SaveAsync(fake, "/repo", Yaml);
        await stale.Should().ThrowAsync<InvalidOperationException>().WithMessage("*changed outside*");
        fake.WithLink("/repo");
        Func<Task> link = () => draft.SaveAsync(fake, "/repo", draft.Yaml);
        await link.Should().ThrowAsync<InvalidOperationException>();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Fresh_source_never_replaces_occupied_paths()
    {
        var fake = new FakeTransport().WithFolder("/repo");
        (await ProfileEditor.IsFreshAsync(fake, "/repo")).Should().BeTrue();
        fake.WithFile("/repo/hermitcrab.yaml", "someone else");
        Func<Task> save = () => new ProfileEditor(ProfileEditor.Sample).SaveAsync(fake, "/repo", null);
        await save.Should().ThrowAsync<InvalidOperationException>();
        fake.Files.Values.Should().Equal("someone else");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void Reject_traversal_duplicate_names_unknown_groups_and_invalid_versions()
    {
        var draft = new ProfileEditor(Yaml);
        Action[] invalid =
        [
            () => draft.Create("../other", true),
            () => draft.Create("BASE", false),
            () => draft.Toggle("home", "missing"),
            () => draft.Change("base", false, null, new("dotfiles", "../secrets")),
            () => draft.Change("base", false, null, new("toolchains", "node", "22, 22", Via: "fnm")),
            () => draft.Change("base", false, null, new("settings", "custom", Platform: "macos",
                Check: ".hermitcrab/settings/../check", Apply: "bad")),
        ];
        foreach (var action in invalid)
        {
            action.Should().Throw<InvalidOperationException>();
        }

        draft.Yaml.Should().Be(Yaml);
    }

    [TestMethod]
    public void Multi_line_value_comments_and_repeated_includes_survive_targeted_changes()
    {
        const string text = """
            groups:
              tools:
                toolchains:
                  node:
                    via: fnm # managed
                    versions:
                      - "22" # active
                      - "24"
                    default: "22"
                cli: [git] # untouched
            profiles:
              p:
                includes:
                - tools
                - tools
                excludes: [cli.git, cli.git]
            """;
        var draft = new ProfileEditor(text).Rename("tools", "all", false);
        var node = draft.Fields("all").Single(f => f.Id == "node");
        draft = draft.Change("all", false, node, node with { Default = "24" });
        draft.Yaml.Should().Contain("# managed").And.Contain("# active").And.Contain("cli: [git] # untouched");
        draft = draft.Exclude("p", "cli.git");
        Preview(draft, "p").Items.Should().Contain(i => i.Key == "cli.git");
        draft = draft.Toggle("p", "all");
        Preview(draft, "p").Profiles["p"].Should().BeEmpty();
    }

    [TestMethod]
    public async Task Symlink_in_script_reference_is_refused_before_a_source_write()
    {
        var draft = new ProfileEditor(Yaml).Change("base", false, null, new("settings", "dock", Platform: "macos",
            Check: ".hermitcrab/settings/check", Apply: ".hermitcrab/settings/apply"));
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", Yaml).WithLink("/repo/.hermitcrab/settings");
        Func<Task> save = () => draft.SaveAsync(fake, "/repo", Yaml);
        await save.Should().ThrowAsync<InvalidOperationException>().WithMessage("*link*");
        fake.Files.Values.Should().Equal(Yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Files_read_only_known_text_assets_and_outputs_and_recheck_every_link_at_save()
    {
        const string text = """
            groups:
              base:
                dotfiles: [.gitconfig, .config/test.png]
                fonts: [fonts/MyFont.ttf]
                settings:
                  macos:
                    custom: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/apply.sh}
            profiles: {p: {includes: [base]}}
            """;
        const string output = "/repo/.hermitcrab/generated/p/macos/Brewfile";
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", text)
            .WithFile("/repo/dot_gitconfig", "[user]\n").WithFile("/repo/dot_config/test.png", "binary")
            .WithFile("/repo/fonts/MyFont.ttf", "binary").WithFile("/repo/.hermitcrab/settings/check.sh", "echo check")
            .WithFile("/repo/.hermitcrab/settings/apply.sh", "echo apply").WithFile(output, "brew 'git'")
            .WithFile("/repo/.hermitcrab/generated/p/macos/bin.exe", "binary");
        fake.FailRead = path => path.EndsWith(".ttf") || path.EndsWith(".png") || path.EndsWith(".exe");
        var editor = new ProfileEditor(text);
        var files = await editor.ReadFilesAsync(fake, "/repo", "p", TargetOs.MacOS);
        files.Should().HaveCount(4);
        var generated = files.Single(f => f.Generated);
        Func<Task> editOutput = () => editor.SaveAssetAsync(fake, "/repo", generated, "never");
        await editOutput.Should().ThrowAsync<InvalidOperationException>();
        var script = files.Single(f => f.Path.EndsWith("apply.sh"));
        fake.WithLink("/repo/.hermitcrab/settings");
        Func<Task> save = () => editor.SaveAssetAsync(fake, "/repo", script, "never");
        await save.Should().ThrowAsync<InvalidOperationException>();
        fake.Files[output].Should().Be("brew 'git'");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("/linked/repo", TargetOs.MacOS, "dot_zshrc")]
    [DataRow(@"C:\linked\repo", TargetOs.Windows, "Brewfile")]
    [DataRow(@"\\host\share\repo", TargetOs.Windows, "dot_gitconfig")]
    public async Task Populated_legacy_sources_need_no_yaml_for_linked_parents_or_shares(string source, TargetOs os, string name)
    {
        var fake = new FakeTransport().WithFile(source + (os == TargetOs.Windows ? "\\" : "/") + name, "keep");
        fake.Target = fake.Target with { Os = os };
        if (!source.StartsWith(@"\\", StringComparison.Ordinal))
        {
            fake.WithLink(os == TargetOs.Windows ? @"C:\linked" : "/linked");
        }
        var (yaml, fresh) = await ProfileEditor.InspectStartupAsync(fake, source, os, true);
        yaml.Should().BeNull();
        fresh.Should().BeFalse();
        fake.Files.Values.Should().Equal("keep");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, false)]
    [DataRow(TargetOs.MacOS, true)]
    [DataRow(TargetOs.Windows, false)]
    [DataRow(TargetOs.Windows, true)]
    public async Task Empty_linked_or_unc_sources_are_restricted_only_for_the_editor(TargetOs os, bool withGit)
    {
        var source = os == TargetOs.Windows ? @"\\host\share\repo" : "/linked/repo";
        var separator = os == TargetOs.Windows ? "\\" : "/";
        var fake = new FakeTransport().WithFolder(source);
        if (os == TargetOs.MacOS)
        {
            fake.WithLink("/linked");
        }
        if (withGit)
        {
            fake.WithFolder(source + separator + ".git");
        }

        var (yaml, fresh) = await ProfileEditor.InspectStartupAsync(fake, source, os, openEditor: false);
        yaml.Should().BeNull();
        fresh.Should().BeFalse();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProfileEditor.InspectStartupAsync(fake, source, os, openEditor: true));

        fake.WithFile(source + separator + SpecLoader.FileName, Yaml);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProfileEditor.InspectStartupAsync(fake, source, os, openEditor: false));
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Linked_roots_configuration_and_generated_folders_are_never_read()
    {
        foreach (var link in new[] { "/root", "/root/repo/hermitcrab.yaml", "/root/repo/.hermitcrab" })
        {
            var fake = new FakeTransport().WithFile("/root/repo/hermitcrab.yaml", Yaml)
                .WithFile("/root/repo/.hermitcrab/generated/home/macos/Brewfile", "brew 'jq'").WithLink(link);
            fake.FailRead = _ => true;
            Func<Task> read = () => link.EndsWith(".hermitcrab")
                ? new ProfileEditor(Yaml).ReadFilesAsync(fake, "/root/repo", "home", TargetOs.MacOS)
                : ProfileEditor.ReadSourceAsync(fake, "/root/repo", TargetOs.MacOS);
            await read.Should().ThrowAsync<InvalidOperationException>();
        }
    }

    [TestMethod]
    [DataRow("- vscode # keep\n", "[] # keep\n")]
    [DataRow("[vscode] # keep", "[] # keep")]
    [DataRow("apps: [vscode] # keep", "apps: [] # keep")]
    public void Empty_and_refilled_lists_stay_in_their_original_shape(string yaml, string empty)
    {
        var draft = new ProfileEditor(yaml);
        var field = draft.Fields(ProfileComposer.FlatGroup).Single();
        draft = draft.Change(ProfileComposer.FlatGroup, false, field, null);
        draft.Yaml.Should().Be(empty);
        draft = draft.Change(ProfileComposer.FlatGroup, false, null, field);
        draft.Yaml.Should().Be(empty.Replace("[]", "['vscode']"));
        draft.Fields(ProfileComposer.FlatGroup).Should().Equal(field);
    }

    [TestMethod]
    [DataRow("# header\r\n- vscode # keep\r\n- 'cask:foo'\r\n")]
    [DataRow("---\n[vscode, 'cask:foo'] # keep\n...\n")]
    [DataRow("[] # keep")]
    public void Adding_another_section_wraps_only_the_original_apps(string yaml)
    {
        var draft = new ProfileEditor(yaml);
        var owner = ProfileComposer.FlatGroup;
        var added = draft.Change(owner, false, null, new("cli", "git"));
        added.Fields(owner).Where(f => f.Section == "apps").Should().Equal(draft.Fields(owner));
        added.Yaml.Should().Contain("apps:").And.Contain("# keep").And.NotContain("groups:").And.NotContain("profiles:");
        if (yaml.Contains('\r'))
        {
            added.Yaml.Should().StartWith("# header\r\napps:\r\n- vscode # keep\r\n- 'cask:foo'\r\n");
        }
        draft.Yaml.Should().Be(yaml);
    }

    [TestMethod]
    [DataRow("- id: jq # name\n  note: old # explain\n  stage: 2 # early\n  os: macos\n  setup-check: ready\n  setup-launch: go\n  setup-wait: true\n")]
    [DataRow("cli: [{id: jq, stage: 2, note: old, os: macos, setup-check: ready, setup-launch: go, setup-wait: true}] # keep")]
    public void Package_edits_patch_only_changed_keys(string yaml)
    {
        var owner = ProfileComposer.FlatGroup;
        var draft = new ProfileEditor(yaml);
        var field = draft.Fields(owner).Single();
        field.Note.Should().Be("old");
        field.Stage.Should().Be(2);
        draft = draft.Change(owner, false, field, field with { Id = "new", Note = "a: #b", Stage = 3 });
        draft.Yaml.Should().Be(yaml.Replace("id: jq", "id: new").Replace("stage: 2", "stage: 3").Replace("note: old", "note: 'a: #b'"));
        field = draft.Fields(owner).Single();
        draft = draft.Change(owner, false, field, field with { Note = null, Stage = null });
        draft.Yaml.Should().NotContain("stage:").And.NotContain("note:").And.Contain("setup-wait: true");
        if (yaml.Contains("# explain"))
        {
            draft.Yaml.Should().Contain("# explain").And.Contain("# early");
        }
        ProfileComposer.Preview(draft.Yaml, null, TargetOs.Windows).Items.Should().BeEmpty();
        var choice = (ProfileComposer.PackageChoice)Preview(draft, owner).Items.Single().Choice!;
        choice.SetupCheck.Should().Be("ready");
        choice.SetupLaunch.Should().Be("go");
        choice.SetupWait.Should().BeTrue();
    }

    [TestMethod]
    public void Moving_a_bare_app_to_cli_keeps_setup_options_and_comments()
    {
        const string yaml = """
            - id: git # name
              os: macos
              note: 'version control'
              setup-check: ready
              setup-launch: start
              setup-wait: true
            - vscode # editor
            """;
        var owner = ProfileComposer.FlatGroup;
        var draft = new ProfileEditor(yaml);
        var git = draft.Fields(owner).First();
        var moved = draft.Change(owner, false, git, git with { Section = "cli", Stage = 3 });
        moved.Yaml.Should().Contain("# name").And.Contain("- vscode # editor").And.NotContain("groups:");
        var item = Preview(moved, owner).Items.Single(i => i.Key == "cli.git");
        item.Choice.Should().Be(new ProfileComposer.PackageChoice("git", 3, "version control", "ready", "start", true));
        ProfileComposer.Preview(moved.Yaml, null, TargetOs.Windows).Items.Should().ContainSingle().Which.Key.Should().Be("apps.vscode");
    }

    [TestMethod]
    public void Changing_a_custom_setting_note_preserves_the_script_fields_and_their_comments()
    {
        const string yaml = """
            settings:
              macos:
                dock:
                  check: .hermitcrab/settings/check.sh # check
                  note: original # instructions
                  apply: .hermitcrab/settings/set.sh # apply
            """;
        var draft = new ProfileEditor(yaml);
        var field = draft.Fields(ProfileComposer.FlatGroup).Single();
        draft.Change(ProfileComposer.FlatGroup, false, field, field with { Note = "new" }).Yaml
            .Should().Be(yaml.Replace("original", "'new'"));
    }

    [TestMethod]
    public void Adding_and_upgrading_packages_preserves_siblings_and_rejects_ambiguous_edits()
    {
        var owner = ProfileComposer.FlatGroup;
        var draft = new ProfileEditor("- vscode # keep\n- untouched\n");
        var field = draft.Fields(owner).First();
        draft = draft.Change(owner, false, field, field with { Note = "Editor", Stage = 2 });
        draft = draft.Change(owner, false, null, new ProfileField("apps", "added", Note: "Label") { Stage = 4 });
        draft.Yaml.Should().StartWith("- {id: vscode, stage: 2, note: 'Editor'} # keep\n- untouched\n- ");
        draft.Fields(owner).Last().Stage.Should().Be(4);
        Action badStage = () => draft.Change(owner, false, null, new ProfileField("apps", "bad") { Stage = 0 });
        badStage.Should().Throw<InvalidOperationException>();
        var duplicate = new ProfileEditor("[{id: git, os: windows}, {id: git, os: macos}]");
        Action remove = () => duplicate.Change(owner, false, duplicate.Fields(owner).First(), null);
        remove.Should().Throw<InvalidOperationException>();
    }

    [TestMethod]
    [DataRow(null, "- vscode # keep\n- {id: git, stage: 1, os: windows}\n")]
    [DataRow("base", "--- [vscode, git] # keep\n...\n")]
    [DataRow(null, "---\r\n# keep\r\napps: []\r\nsettings: {macos: {text: 'true', enabled: true, count: 2}}\r\n...\r\n")]
    [DataRow("base", "apps: [vscode] # keep\nmanual:\n  help: |-\n    first\n    second\n")]
    public async Task Opting_into_a_profile_is_a_separate_reviewable_draft(string? group, string yaml)
    {
        var flat = new ProfileEditor(yaml);
        var draft = flat.GroupAs(group, "work");
        draft.Yaml.Should().Contain("# keep").And.Contain("profiles:");
        draft.Yaml.Contains("groups:").Should().Be(group is not null);
        foreach (var os in Enum.GetValues<TargetOs>())
        {
            var expected = ProfileComposer.Preview(yaml, null, os);
            var actual = ProfileComposer.Preview(draft.Yaml, "work", os);
            actual.Diagnostics.Should().BeEmpty();
            actual.Items.Select(i => (i.Key, i.Choice)).Should().Equal(expected.Items.Select(i => (i.Key, i.Choice)));
        }
        draft.Review(yaml).Errors.Should().BeEmpty();
        flat.Yaml.Should().Be(yaml);
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml + "# external");
        await Assert.ThrowsAsync<InvalidOperationException>(() => draft.SaveAsync(fake, "/repo", yaml));
        fake.Files.Values.Should().Equal(yaml + "# external");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void Profile_local_edits_never_change_siblings_or_create_overrides()
    {
        const string yaml = """
            profiles:
              personal: {apps: [vscode]} # keep
              work:
                cli: [git]
                toolchains:
                  node:
                    via: fnm # manager
                    versions: ['22', '24'] # pinned
                    default: '22'
            """;
        var draft = new ProfileEditor(yaml);
        var node = draft.DirectFields("work").Single(f => f.Id == "node");
        draft = draft.ChangeDirect("work", node, node with { Default = "24" });
        draft.Yaml.Should().Be(yaml.Replace("default: '22'", "default: '24'"));
        draft = draft.ChangeDirect("work", null, new("settings", "show", "false", "macos"));
        draft = draft.ChangeDirect("work", draft.DirectFields("work").Single(f => f.Id == "git"), null);
        draft.Review(yaml).Affected.Should().Equal("work");
        draft.Fields("work", true).Should().BeEmpty();
        draft.Yaml.Should().Contain("personal: {apps: [vscode]} # keep").And.Contain("cli: []")
            .And.NotContain("groups:").And.NotContain("includes:").And.NotContain("overrides:");
        Preview(draft, "work").Items.Select(i => i.Key).Should().Equal("settings.macos.show", "toolchains.node");
    }

    [TestMethod]
    public void A_shared_edit_keeps_profile_specific_includes_exclusions_and_overrides()
    {
        const string yaml = """
            groups:
              common: {apps: [vscode], cli: [git]} # shared
              extra: {cli: [jq]}
            profiles:
              personal: {includes: [common], excludes: [cli.git]}
              work:
                includes: [common, extra]
                overrides: {apps: [{id: vscode, stage: 3}]}
                manual: {vpn: Connect} # local
              other: {includes: [extra]} # unrelated
            """;
        var draft = new ProfileEditor(yaml);
        var app = draft.Fields("common").Single(f => f.Id == "vscode");
        draft = draft.Change("common", false, app, app with { Stage = 1 });
        draft.Yaml.Should().Be(yaml.Replace("[vscode]", "[{id: vscode, stage: 1}]"));
        draft.Review(yaml).Affected.Should().Equal("personal", "work");
        Preview(draft, "personal").Items.Should().ContainSingle().Which.Value.Should().Be("vscode (stage 1)");
        Preview(draft, "work").Items.Single(i => i.Key == "apps.vscode").Value.Should().Be("vscode (stage 3)");
        Preview(draft, "other").Items.Should().ContainSingle().Which.Key.Should().Be("cli.jq");
        var local = draft.DirectFields("work").Single();
        var edited = draft.ChangeDirect("work", local, local with { Value = "Sign in" });
        edited.Yaml.Should().Be(draft.Yaml.Replace("Connect", "'Sign in'"));
        edited.Review(draft.Yaml).Affected.Should().Equal("work");
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, "/home/user/missing/nested", "/home/user/missing/nested/hermitcrab.yaml")]
    [DataRow(TargetOs.Windows, "C:/home/user/missing/nested", @"C:\home\user\missing\nested\hermitcrab.yaml")]
    public async Task Missing_folders_are_created_only_on_first_save(TargetOs os, string folder, string path)
    {
        var fake = new FakeTransport();
        fake.Target = fake.Target with { Os = os };
        var (yaml, fresh) = await ProfileEditor.InspectStartupAsync(fake, folder, os, true);
        yaml.Should().BeNull();
        fresh.Should().BeTrue();
        (await ProfileEditor.IsFreshAsync(fake, folder)).Should().BeTrue();
        fake.Files.Should().BeEmpty();
        var draft = new ProfileEditor("apps: []\n");
        await draft.SaveAsync(fake, folder, null);
        fake.Files[path].Should().Be(draft.Yaml);
        await Assert.ThrowsAsync<InvalidOperationException>(() => draft.SaveAsync(fake, folder, null));
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("relative/path")]
    [DataRow("/home/../repo")]
    [DataRow("/home/./repo")]
    [DataRow("/linked/new/repo")]
    [DataRow("/file/new/repo")]
    [DataRow("/")]
    public async Task Unsafe_destinations_are_refused_before_browsing_or_saving(string path)
    {
        var fake = new FakeTransport().WithLink("/linked").WithFile("/file", "keep");
        fake.FailRead = _ => true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProfileEditor.InspectStartupAsync(fake, path, TargetOs.MacOS, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ProfileEditor("[]").SaveAsync(fake, path, null));
        fake.Files.Values.Should().Equal("keep");
    }

    [TestMethod]
    [DataRow("link")]
    [DataRow("file")]
    [DataRow("unrelated")]
    public async Task First_save_rechecks_after_staging(string conflict)
    {
        var fake = new FakeTransport().WithFolder("/repo/new/.git");
        (await ProfileEditor.IsFreshAsync(fake, "/repo/new")).Should().BeTrue();
        fake.FailWrite = _ =>
        {
            if (conflict == "link")
            {
                fake.WithLink("/repo");
            }
            else
            {
                fake.WithFile("/repo/new/" + (conflict == "file" ? SpecLoader.FileName : "other"), "keep");
            }
            return false;
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ProfileEditor("[]").SaveAsync(fake, "/repo/new", null));
        fake.Files.Values.Should().NotContain("[]");
        fake.Calls.Should().BeEmpty();
    }

    private static ProfilePreview Preview(ProfileEditor draft, string profile) =>
        ProfileComposer.Preview(draft.Yaml, profile, TargetOs.MacOS);
}
