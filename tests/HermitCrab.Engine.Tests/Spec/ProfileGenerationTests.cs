using System.Security.Cryptography;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileGenerationTests
{
    private const string Yaml = """
        groups:
          base:
            apps: [vscode, chrome, {id: slack, stage: 20, setup-check: check, setup-wait: true}]
            cli: [git, {id: ripgrep, stage: 10}, "brew:git", "winget:Git.Git"]
            manual: {vpn: Log in}
            wishes: {vpn: Automate it}
          tools:
            toolchains:
              node: {via: fnm, versions: ["22", "24"], default: "24"}
              python: {via: mise, versions: ["3.13", "3.14"], default: "3.14"}
              dotnet: {via: official, versions: ["10"]}
            folders: {documents: 'C:\Work\Documents', dropbox: 'C:\Work\Dropbox'}
        profiles:
          office: {includes: [base, tools]}
          small: {includes: [base], excludes: [apps.chrome]}
        """;

    private readonly string root = Directory.CreateTempSubdirectory().FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, recursive: true);

    private void Put(string path, string text)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private ProfileGenerationPlan Plan(string yaml = Yaml, string profile = "office", TargetOs os = TargetOs.MacOS)
    {
        Put("hermitcrab.yaml", yaml);
        return ProfileGeneration.Plan(root, yaml, profile, os);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Profile_recipe_example_resolves_the_flat_cask_without_pasted_commands(bool wait)
    {
        var yaml = Fixtures.Fixture.Read("tailscale-profile.yaml");
        if (wait)
        {
            yaml = yaml.TrimEnd() + "\n    setup-wait: true\n";
        }
        ProfileComposer.IsFlat(yaml).Should().BeTrue();
        Put(SpecLoader.FileName, yaml);
        var preview = ProfileComposer.Preview(yaml, null, TargetOs.MacOS);
        var plan = ProfileGeneration.PlanLocal(root, yaml, preview, TargetOs.MacOS);
        plan.HasErrors.Should().BeFalse(string.Join("\n", plan.Diagnostics));
        var item = ItemCatalog.Build(plan.Spec, plan.Sources, null, TargetOs.MacOS).Items.Single();
        item.Id.Should().Be("tailscale-app");
        item.Native!.Subtype.Should().Be("cask");
        item.Item.Recipe.Should().Be(new LibraryRef("tailscale", 1));
        item.Item.SetupWait.Should().Be(wait);
        item.Item.SetupCheck.Should().BeNull();
        item.Item.SetupLaunch.Should().BeNull();
        item.SetupCheck.Should().NotBeNullOrEmpty();
        item.SetupLaunch.Should().Be("open -a Tailscale");
    }

    [TestMethod]
    [DataRow("setup-launch: launch")]
    [DataRow("setup-wait: true")]
    public void Profile_recipe_diagnostic_names_both_setup_sources(string field)
    {
        var preview = ProfileComposer.Preview($"apps: [{{id: slack, {field}}}]", null, TargetOs.MacOS);
        preview.Diagnostics.Should().Contain(d => d.Message.Contains("setup-check or a pinned recipe", StringComparison.Ordinal));
    }

    private static string FileText(ProfileGenerationPlan plan, string path) =>
        plan.Files.Single(f => f.Path == $"{plan.OutputDirectory}/{path}").Content;

    [TestMethod]
    public void Windows_checkout_line_endings_do_not_count_as_edits_but_content_and_concurrent_changes_do()
    {
        var plan = Plan(os: TargetOs.Windows);
        ProfileGeneration.Write(plan);
        foreach (var file in plan.Files)
        {
            Put(file.Path, file.Content.ReplaceLineEndings("\r\n"));
        }

        var checkout = Plan(os: TargetOs.Windows);
        checkout.IsCurrent.Should().BeTrue(string.Join("\n", checkout.Diagnostics));
        var package = plan.Files.Single(f => f.Path == plan.OutputDirectory + "/configuration.dsc.yaml");
        Put(package.Path, package.Content);
        Action stale = () => ProfileGeneration.Write(checkout);
        stale.Should().Throw<IOException>().WithMessage("*Stale*");
        Put(package.Path, package.Content + "# manual change\r\n");
        Plan(os: TargetOs.Windows).Diagnostics.Should().Contain(d => d.Message.Contains("Edited generated file"));
        var retired = Plan(Yaml.Replace("includes: [base, tools]", "includes: []"), os: TargetOs.Windows);
        retired.Diagnostics.Should().Contain(d => d.Message.Contains("cannot be retired"));
    }

    [TestMethod]
    public void Legacy_whole_ignore_file_hash_upgrades_after_a_crlf_checkout()
    {
        const string ignore = ".chezmoiignore";
        const string manifest = ".hermitcrab/generated/manifest.tsv";
        Put(ignore, "my-rule\n");
        var plan = Plan(os: TargetOs.Windows);
        ProfileGeneration.Write(plan);
        var path = Path.Combine(root, ignore);
        var legacyHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        foreach (var file in plan.Files)
        {
            var content = file.Content;
            if (file.Path == manifest)
            {
                var lines = content.Split('\n');
                var index = Array.FindIndex(lines, line => line.EndsWith("\t" + ignore, StringComparison.Ordinal));
                index.Should().BeGreaterThan(0);
                lines[index] = legacyHash + "\t" + ignore;
                content = string.Join('\n', lines);
            }
            Put(file.Path, content.ReplaceLineEndings("\r\n"));
        }

        var upgrade = Plan(os: TargetOs.Windows);
        upgrade.CanWrite.Should().BeTrue(string.Join("\n", upgrade.Diagnostics));
        upgrade.Files.Where(f => f.Changed).Select(f => f.Path).Should().Equal(manifest);
        ProfileGeneration.Write(upgrade);
        File.ReadAllText(path).Should().StartWith("my-rule\r\n");
        File.AppendAllText(path, "another-rule\r\n");
        Plan(os: TargetOs.Windows).IsCurrent.Should().BeTrue();
    }

    [TestMethod]
    public void Ignore_rules_surrounding_the_owned_block_are_preserved_and_do_not_make_outputs_stale()
    {
        Put(".chezmoiignore", "first\r\n");
        ProfileGeneration.Write(Plan());
        var path = Path.Combine(root, ".chezmoiignore");
        File.AppendAllText(path, "README.md\r\n");
        Plan().IsCurrent.Should().BeTrue();
        var renamed = Yaml.Replace("small:", "personal:");
        var update = Plan(renamed);
        update.CanWrite.Should().BeTrue();
        File.AppendAllText(path, "last\n");
        Action stale = () => ProfileGeneration.Write(update);
        stale.Should().Throw<IOException>();
        ProfileGeneration.Write(Plan(renamed));
        var saved = File.ReadAllText(path);
        saved.Should().StartWith("first\r\n").And.EndWith("README.md\r\nlast\n").And.Contain("personal");
        Put(".chezmoiignore", saved.Replace("fonts/**", "modified"));
        Plan(renamed).Diagnostics.Should().Contain(d => d.Message.Contains("Edited generated file .chezmoiignore"));
        Put(".chezmoiignore", saved.Replace("# END HermitCrab", "# removed"));
        Plan(renamed).CanWrite.Should().BeFalse();
    }

    [TestMethod]
    public void Plan_is_read_only_native_and_order_independent()
    {
        var first = Plan();
        first.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        Directory.GetFileSystemEntries(root).Should().HaveCount(1);
        FileText(first, "Brewfile").Should().Contain("cask \"visual-studio-code\"").And.Contain("brew \"fnm\"");
        FileText(first, "prerequisites/Brewfile").Should().Contain("brew \"mise\"");
        FileText(first, "config.toml").Should().Contain("python = [\"3.14\", \"3.13\"]");
        var fnm = FileText(first, "scripts/run_onchange_after_install-node-fnm.sh.tmpl");
        fnm.Should().Contain("fnm install").And.Contain("fnm default").And.Contain("items.json");
        first.Spec.Items.Should().ContainSingle(i => i.Id == "git");
        first.Spec.Items.Single(i => i.Id == "slack").SetupWait.Should().BeTrue();
        first.Spec.Items.Where(i => i.Stage.HasValue).Select(i => i.Stage!.Value).Should().Equal(10, 20);
        first.Spec.Items.Should().ContainSingle(i => i.Default && i.Runtime == "node" && i.Version == "24");
        first.Spec.Items.Should().Contain(i => i.Id == "manual.vpn").And.Contain(i => i.Id == "wishes.vpn");
        first.Spec.Items.Should().NotContain(i => i.Kind == ItemKind.Folder);
        var reordered = Plan(Yaml.Replace("base, tools", "tools, base").Replace("\"3.13\", \"3.14\"", "\"3.14\", \"3.13\""));
        reordered.Files.Should().Equal(first.Files);
    }

    [TestMethod]
    [DataRow(TargetOs.Windows, "configuration.dsc.yaml", "SlackTechnologies.Slack")]
    [DataRow(TargetOs.MacOS, "Brewfile", "slack")]
    public void Package_stage_reads_the_generated_file_and_only_the_selected_stage(TargetOs os, string name, string id)
    {
        var plan = Plan(os: os);
        var catalog = ItemCatalog.Build(plan.Spec, plan.Sources, "office", os);
        var staged = catalog.Items.Single(i => i.Item.Stage == 20);
        staged.Native!.File.Should().Be($"{plan.OutputDirectory}/{name}");
        var text = plan.Files.Single(f => f.Path == staged.Native.File).Content;
        var subset = os == TargetOs.Windows ? PackageStage.Winget(text, [id]) : PackageStage.Brew(text, [id]);
        subset.Should().Contain(id).And.NotContain("chrome").And.NotContain("Chrome").And.NotContain("fnm");
    }

    [TestMethod]
    public void Windows_and_profiles_are_isolated_and_regeneration_is_empty()
    {
        var plan = Plan(os: TargetOs.Windows);
        plan.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        FileText(plan, "configuration.dsc.yaml").Should().Contain("Microsoft.VisualStudioCode")
            .And.Contain("Microsoft.DotNet.SDK.10").And.Contain("Schniz.fnm");
        plan.Spec.Items.Should().Contain(i => i.Folder == "documents").And.Contain(i => i.Folder == "dropbox");
        plan.Sources.Single(s => s.Kind == NativeSourceKind.WingetConfiguration).Entries.Should().Contain(i => i.Id == "Git.Git");
        FileText(plan, "scripts/run_onchange_after_windows-folders.ps1.tmpl").Should().Contain("dropbox");
        ProfileGeneration.Write(plan);
        Plan(os: TargetOs.Windows).IsCurrent.Should().BeTrue();
        var small = Plan(profile: "small");
        FileText(small, "Brewfile").Should().NotContain("chrome").And.NotContain("fnm");
        ProfileGeneration.Write(small);
        Plan(os: TargetOs.Windows).IsCurrent.Should().BeTrue();
        Plan(profile: "small").Files.Should().OnlyContain(f => f.Diff == "");
    }

    [TestMethod]
    public void Existing_file_and_edited_output_are_protected()
    {
        var path = ".hermitcrab/generated/office/macos/Brewfile";
        Put(path, "private data");
        var plan = Plan();
        plan.CanWrite.Should().BeFalse();
        plan.Files.Should().NotContain(f => f.Diff.Contains("private data"));
        var save = () => ProfileGeneration.Write(plan);
        save.Should().Throw<InvalidOperationException>();
        File.ReadAllText(Path.Combine(root, path)).Should().Be("private data");
        File.Delete(Path.Combine(root, path));
        ProfileGeneration.Write(Plan());
        Put(path, "edited");
        var drift = Plan();
        drift.CanWrite.Should().BeFalse();
        drift.Files.Single(f => f.Path == path).Diff.Should().Contain("-edited");
    }

    [TestMethod]
    public void Save_reviews_yaml_together_with_outputs_and_checks_for_stale_data()
    {
        Put(".chezmoiignore", "mine\n");
        var plan = ProfileGeneration.PlanEdit(root, null, Yaml);
        plan.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        plan.Files.Should().Contain(f => f.Path == "hermitcrab.yaml");
        ProfileGeneration.Write(plan);
        File.ReadAllText(Path.Combine(root, ".chezmoiignore")).Should().StartWith("mine\n");
        var repeat = ProfileGeneration.PlanEdit(root, Yaml, Yaml);
        repeat.Files.Should().OnlyContain(f => !f.Changed);
        var next = ProfileGeneration.PlanEdit(root, Yaml, Yaml.Replace("vscode", "teams"));
        Put("hermitcrab.yaml", "# concurrent change");
        var save = () => ProfileGeneration.Write(next);
        save.Should().Throw<IOException>();
        File.ReadAllText(Path.Combine(root, "hermitcrab.yaml")).Should().Be("# concurrent change");
        File.ReadAllText(Path.Combine(root, ".hermitcrab/generated/office/macos/Brewfile")).Should().Contain("visual-studio-code");
    }

    [TestMethod]
    public void Failed_publish_restores_yaml_payloads_and_manifest_then_removal_is_scoped()
    {
        var first = ProfileGeneration.PlanEdit(root, null, Yaml);
        ProfileGeneration.Write(first);
        var draft = Yaml.Replace("includes: [base, tools]", "includes: []");
        var update = ProfileGeneration.PlanEdit(root, Yaml, draft);
        update.Files.Should().Contain(f => f.Remove && f.Path.EndsWith("office/macos/Brewfile"));
        update.Files.Should().NotContain(f => f.Remove && f.Path.Contains("/small/"));
        var save = () => ProfileGeneration.Write(update, path =>
        {
            if (path.EndsWith("manifest.tsv", StringComparison.Ordinal))
            {
                throw new IOException("Simulated write failure");
            }
        });
        save.Should().Throw<IOException>().WithMessage("*Simulated*");
        ProfileGeneration.PlanEdit(root, Yaml, Yaml).IsCurrent.Should().BeTrue();
        Directory.EnumerateFiles(root, ".hc-*", SearchOption.AllDirectories).Should().BeEmpty();
        ProfileGeneration.Write(update);
        File.Exists(Path.Combine(root, ".hermitcrab/generated/office/macos/Brewfile")).Should().BeFalse();
        ProfileGeneration.PlanEdit(root, draft, draft).IsCurrent.Should().BeTrue();
    }

    [TestMethod]
    public void Machine_exclusion_cannot_silently_reintroduce_a_required_manager()
    {
        var yaml = Yaml.Replace("cli: [git,", "cli: [fnm, git,");
        Put("hermitcrab.yaml", yaml);
        var preview = ProfileComposer.PreviewForMachine(yaml, "office", TargetOs.Windows, ["cli.fnm"], "");
        var local = ProfileGeneration.PlanLocal(root, yaml, preview, TargetOs.Windows);
        local.Diagnostics.Should().Contain(d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Schniz.fnm"));
    }

    [TestMethod]
    public async Task Missing_lock_blocks_generation_and_reviewed_pin_supplies_typed_setting()
    {
        const string yaml = """
            groups: {a: {settings: {windows: {show-file-extensions: true}}}}
            profiles: {office: {includes: [a]}}
            """;
        var blocked = Plan(yaml, os: TargetOs.Windows);
        blocked.CanWrite.Should().BeFalse();
        blocked.Diagnostics.Should().Contain(d => d.Message.Contains("pin"));
        var proposed = await ProfileSettings.PlanAsync(new LocalTransport(), root);
        proposed.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        Put("hermitcrab.lock.json", proposed.LockJson!);
        var pinned = Plan(yaml, os: TargetOs.Windows);
        pinned.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        pinned.Spec.Items.Single().Tweak.Should().Be("windows-file-extensions-shown");
        ProfileGeneration.Write(pinned);
        Plan(yaml, os: TargetOs.Windows).IsCurrent.Should().BeTrue();
    }

    [TestMethod]
    public void Custom_settings_scripts_are_reviewed_guarded_and_never_run()
    {
        const string yaml = """
            groups:
              shared: {dotfiles: [scripts/backup.sh]}
              a:
                settings:
                  macos:
                    dock:
                      check: .hermitcrab/settings/probe.sh
                      apply: .hermitcrab/settings/set.sh
            profiles:
              office: {includes: [shared, a]}
              other: {includes: [shared]}
            """;
        Put("scripts/backup.sh", "exit 99");
        Put(".hermitcrab/settings/probe.sh", "exit 81");
        Put(".hermitcrab/settings/set.sh", "echo \"hermitcrab.yaml\"\nexit 82");
        var plan = Plan(yaml);
        plan.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        plan.Scripts.Values.Should().Contain("exit 81");
        var path = plan.Spec.Items.Single(i => i.Kind == ItemKind.Setting).Apply!;
        plan.Files.Single(f => f.Path == path).Content.Should().Contain("hasKey").And.Contain("active.json");
        FileText(plan, "scripts/" + Path.GetFileName(path)).Should().Contain("exit 82").And.Contain("\"hermitcrab.yaml\"");
        var other = Plan(yaml, "other");
        other.Assets.Keys.Should().Equal("scripts/backup.sh");
        other.Files.Should().NotContain(f => f.Content.Contains("exit 82"));
        Put(".hermitcrab/settings/probe.sh", "exit 83");
        var save = () => ProfileGeneration.Write(plan);
        save.Should().Throw<IOException>();
    }

    [TestMethod]
    public void Assets_are_selected_explicitly_and_rechecked_at_write()
    {
        const string yaml = """
            groups:
              a: {dotfiles: [.config/.sample], fonts: ["fonts/My Family"]}
              b: {dotfiles: [scripts/backup.sh]}
            profiles: {office: {includes: [a]}, other: {includes: [b]}}
            """;
        Plan(yaml).CanWrite.Should().BeFalse();
        Put("dot_config/dot_sample", "secret material");
        Put("fonts/My Family/Regular/A.ttf", "font");
        Put("fonts/Other.ttf", "other");
        var plan = Plan(yaml);
        plan.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        plan.Assets["dot_config/dot_sample"].Should().Be(".config/.sample");
        plan.Files.Should().NotContain(f => f.Content.Contains("secret material"));
        FileText(plan, "ignore").Should().Contain("scripts/backup.sh").And.NotContain(".sample");
        FileText(plan, "fonts.json").Should().Contain("Regular/A.ttf").And.NotContain("Other");
        Put("dot_config/dot_sample", "updated");
        var save = () => ProfileGeneration.Write(plan);
        save.Should().Throw<IOException>();
        Directory.Exists(Path.Combine(root, ".hermitcrab")).Should().BeFalse();
    }

    [TestMethod]
    public void Refuses_linked_output_ancestor_even_after_review()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // creating symlinks may require elevation
        }
        var plan = Plan();
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(root, ".hermitcrab"), other);
        var save = () => ProfileGeneration.Write(plan);
        save.Should().Throw<IOException>();
        Plan().CanWrite.Should().BeFalse();
        Directory.GetFileSystemEntries(other).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("apps: [unknown]")]
    [DataRow("apps: ['brew:$(touch bad)']")]
    [DataRow("dotfiles: [../secrets]")]
    [DataRow("cli: [{id: git, stage: -1}]")]
    [DataRow("cli: [{id: git, stage: '2'}]")]
    [DataRow("cli: [{id: git, stage: 1.5}]")]
    [DataRow("cli: [{id: git, stage: 2147483648}]")]
    [DataRow("apps: [{id: slack, setup-wait: 'false'}]")]
    [DataRow("apps: [{id: slack, setup-wait: true}]")]
    [DataRow("apps: [{id: slack, setup-launch: launch}]")]
    [DataRow("toolchains: {dotnet: {via: official, versions: ['10.0']}}")]
    public void Unsafe_or_invalid_entries_block_generation(string field)
    {
        Plan($"groups: {{a: {{{field}}}}}\nprofiles: {{office: {{includes: [a]}}}}", os: TargetOs.Windows)
            .CanWrite.Should().BeFalse();
    }

    [TestMethod]
    public void Ambiguous_overrides_are_rejected_after_filtering_by_os()
    {
        const string yaml = """
            groups: {base: {cli: [git]}}
            profiles:
              office:
                includes: [base]
                overrides: {cli: [{id: git, stage: 1}, {id: git, os: windows, stage: 2}]}
            """;
        Plan(yaml).Spec.Items.Single().Stage.Should().Be(1);
        Plan(yaml, os: TargetOs.Windows).Diagnostics.Should().Contain(d => d.Message.Contains("Conflicting overrides"));
        var local = ProfileComposer.PreviewForMachine(yaml, "office", TargetOs.MacOS, [],
            "cli: [{id: git, stage: 1}, {id: git, stage: 2}]");
        local.Diagnostics.Should().Contain(d => d.Message.Contains("Conflicting overrides"));
    }

    [TestMethod]
    public void Machine_exceptions_resolve_conflicts_before_validation_and_cannot_write()
    {
        const string yaml = """
            groups:
              a: {toolchains: {node: {via: mise, versions: ["24"]}}}
              b: {toolchains: {node: {via: fnm, versions: ["22"]}}}
            profiles: {office: {includes: [a, b]}}
            """;
        const string local = "toolchains: {node: {via: fnm, versions: ['20']}}";
        ProfilePreview Machine(string[] excludes, string overrides) =>
            ProfileComposer.PreviewForMachine(yaml, "office", TargetOs.MacOS, excludes, overrides);
        Plan(yaml).CanWrite.Should().BeFalse();
        var preview = Machine([], local);
        preview.Diagnostics.Should().BeEmpty();
        preview.Items.Single().Override.Should().Contain("machine").And.Contain("mise");
        preview.Items.Single().Locations.Should().HaveCount(3);
        var plan = ProfileGeneration.PlanLocal(root, yaml, preview, TargetOs.MacOS);
        plan.HasErrors.Should().BeFalse();
        plan.Spec.Items.Should().Contain(i => i.Runtime == "node" && i.Version == "20" && i.Default);
        var save = () => ProfileGeneration.Write(plan);
        save.Should().Throw<InvalidOperationException>();
        Machine(["toolchains.node"], "{}").Items.Should().BeEmpty();
        Machine(["toolchains.node"], local).Diagnostics.Should().Contain(d => d.Severity == DiagnosticSeverity.Error);
        Machine(["cli.unknown"], "").Diagnostics.Should().Contain(d => d.Severity == DiagnosticSeverity.Error);
    }
}
