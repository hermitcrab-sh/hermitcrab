using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileEditorTests
{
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
    [DataRow("/parent", true)]
    [DataRow("/parent/dots", true)]
    [DataRow("/parent/dots/.git", true)]
    [DataRow("/parent/dots/hermitcrab.yaml", true)]
    [DataRow("/parent/dots/hermitcrab.yaml", false)]
    [DataRow("/parent/dots/Brewfile", false)]
    public async Task Missing_source_stays_missing_through_review_and_rechecks_at_save(string path, bool link)
    {
        const string source = "/parent/dots";
        var draft = new ProfileEditor(ProfileEditor.Sample);
        var fake = new FakeTransport();
        await draft.VerifySourceAsync(fake, source, null);
        (await fake.GetPathKindAsync(source)).Should().Be(PathKind.None);
        if (link)
        {
            fake.WithLink(path);
        }
        else
        {
            fake.WithFile(path, "keep");
        }
        var before = fake.Files;
        await Assert.ThrowsAsync<InvalidOperationException>(() => draft.SaveAsync(fake, source, null));
        fake.Files.Should().BeEquivalentTo(before);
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
    [DataRow(TargetOs.MacOS, false)]
    [DataRow(TargetOs.MacOS, true)]
    [DataRow(TargetOs.Windows, false)]
    [DataRow(TargetOs.Windows, true)]
    public async Task Linked_or_unc_sources_are_rejected_before_reading(TargetOs os, bool withGit)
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

        fake.FailRead = _ => true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProfileEditor.InspectStartupAsync(fake, source, os));

        fake.WithFile(source + separator + SpecLoader.FileName, Yaml);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProfileEditor.InspectStartupAsync(fake, source, os));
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

    private static ProfilePreview Preview(ProfileEditor draft, string profile) =>
        ProfileComposer.Preview(draft.Yaml, profile, TargetOs.MacOS);
}
