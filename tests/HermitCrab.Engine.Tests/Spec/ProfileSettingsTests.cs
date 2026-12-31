using System.Text.Json.Nodes;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileSettingsTests
{
    private const string Root = "repo";
    private static string PathOf(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
    private const string Sample = """
        groups:
          dev:
            settings:
              windows: { show-file-extensions: true }
              macos: { show-hidden-files: true }
          privacy:
            settings:
              windows: { advertising-id: false }
        profiles:
          personal: { includes: [dev, privacy] }
          work: { includes: [dev] }
          tiny: { includes: [dev], excludes: [settings.windows.show-file-extensions] }
          hidden:
            includes: [dev]
            overrides:
              settings:
                windows: { show-file-extensions: false }
        """;

    private const string Custom = """
        groups:
          support:
            settings:
              macos:
                company-dock: { check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/set.sh, note: Keep tools }
        profiles:
          work: { includes: [support] }
          home: { includes: [] }
        """;

    private static FakeTransport Repo(string yaml = Sample) => new FakeTransport()
        .WithFile(PathOf(SpecLoader.FileName), yaml);

    private static FakeTransport Scripts(string yaml = Custom) => Repo(yaml)
        .WithFile(PathOf(".hermitcrab/settings/check.sh"), "exit 1")
        .WithFile(PathOf(".hermitcrab/settings/set.sh"), "echo '{{ template }}'\nexit 23");

    private static Task<ProfileSettingsResult> Resolve(FakeTransport repo, string profile = "work",
        TargetOs os = TargetOs.Windows)
    {
        var yaml = repo.Files[PathOf(SpecLoader.FileName)];
        return ProfileSettings.ResolveAsync(repo, Root, yaml, ProfileComposer.Preview(yaml, profile, os), os);
    }

    [TestMethod]
    public async Task Profile_local_settings_contribute_pins_scripts_and_asset_checks()
    {
        const string yaml = """
            profiles:
              home: {apps: []}
              work:
                settings:
                  windows: {show-file-extensions: true}
                  macos:
                    dock: {check: .hermitcrab/settings/check.sh, apply: .hermitcrab/settings/set.sh}
            """;
        var fake = Scripts(yaml);
        var plan = await ProfileSettings.PlanAsync(fake, Root);
        plan.Diagnostics.Should().BeEmpty();
        plan.Changes.Should().ContainSingle().Which.Profiles.Should().Equal("work");
        plan.Scripts.Should().HaveCount(2);
        fake.Calls.Should().BeEmpty();

        var editor = new ProfileEditor(yaml);
        var repo = new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml)
            .WithFile("/repo/.hermitcrab/settings/check.sh", "check")
            .WithFile("/repo/.hermitcrab/settings/set.sh", "set");
        (await editor.ReadFilesAsync(repo, "/repo", "work", TargetOs.MacOS)).Should().HaveCount(2);
        repo.WithLink("/repo/.hermitcrab/settings");
        await Assert.ThrowsAsync<InvalidOperationException>(() => editor.SaveAsync(repo, "/repo", yaml));
        repo.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Review_is_read_only_and_accept_shares_the_typed_choices_preserving_ignore()
    {
        var repo = Repo().WithFile(PathOf(".chezmoiignore"), "user\r\nscripts/private");
        var review = await ProfileSettings.PlanAsync(repo, Root);
        review.Diagnostics.Should().BeEmpty();
        review.Changes.Should().HaveCount(4);
        review.Changes.Single(c => c.After.Id == "windows-file-extensions-shown").Profiles.Should().Equal("personal", "work");
        review.Changes.Single(c => c.After.Id == "windows-file-extensions-hidden").Profiles.Should().Equal("hidden");
        review.LockJson.Should().Contain("\"value\": true").And.Contain("windows-advertising-id-off");
        repo.Files.Should().HaveCount(2);
        (await Resolve(repo)).Diagnostics.Should().ContainSingle(d => d.Message.Contains("Missing pin"));

        await ProfileSettings.AcceptAsync(repo, Root, review.ReviewHash!);
        repo.Files[PathOf(".chezmoiignore")].Should().Be("user\r\nscripts/private\r\nhermitcrab.lock.json\r\n");
        repo.Files[PathOf(ProfileSettings.FileName)].Should().Be(review.LockJson);
        (await ProfileSettings.PlanAsync(repo, Root)).Changed.Should().BeFalse();
        (await Resolve(repo, "tiny")).Items.Should().BeEmpty();
        (await Resolve(repo, "hidden")).Items.Single().Tweak.Should().Be("windows-file-extensions-hidden");
        var mac = await Resolve(repo, "personal", TargetOs.MacOS);
        mac.Items.Single().Session.Should().Be(SessionRequirement.Local);
        mac.Files.Single().Value.Should().Contain("AppleShowAllFiles").And.Contain("darwin");
        repo.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Explicit_update_shows_both_versions_and_declining_preserves_exact_generation()
    {
        var repo = Repo();
        var review = await ProfileSettings.PlanAsync(repo, Root);
        await ProfileSettings.AcceptAsync(repo, Root, review.ReviewHash!);
        var original = await Resolve(repo);
        var old = review.Changes.Single(c => c.After.Id == "windows-file-extensions-shown").After;
        var next = old with { Version = old.Version + 1, Check = "new-check", Set = "new-set" };
        var library = LibraryLoader.BuiltIn with { Settings = [.. LibraryLoader.BuiltIn.Settings, next] };
        var unchanged = await ProfileSettings.PlanAsync(repo, Root, library: library with { Settings = [] });
        unchanged.Diagnostics.Should().BeEmpty();
        unchanged.LockJson.Should().Be(review.LockJson);
        var update = await ProfileSettings.PlanAsync(repo, Root, update: true, library: library);
        update.Changes.Should().ContainSingle();
        update.Changes[0].Before!.Check.Should().Be(old.Check);
        update.Changes[0].After.Should().Be(next);
        (await Resolve(repo)).Files.Should().Equal(original.Files);
        repo.Files[PathOf(ProfileSettings.FileName)].Should().Be(review.LockJson);

        await ProfileSettings.AcceptAsync(repo, Root, update.ReviewHash!, update: true, library: library);
        var resolved = await Resolve(repo);
        resolved.Items.Single().Check.Should().Be("new-check");
        resolved.Items.Single().TweakVersion.Should().Be(next.Version);
        resolved.Files.Single().Value.Should().Contain("new-set");
        (await ProfileSettings.PlanAsync(repo, Root)).LockJson.Should().Be(update.LockJson);
    }

    [TestMethod]
    public async Task Stale_review_and_failed_write_leave_the_repository_intact()
    {
        var repo = Repo();
        var review = await ProfileSettings.PlanAsync(repo, Root);
        repo.WithFile(PathOf(".chezmoiignore"), "keep");
        Func<Task> stale = () => ProfileSettings.AcceptAsync(repo, Root, review.ReviewHash!);
        await stale.Should().ThrowAsync<InvalidDataException>();
        repo.Files.Should().HaveCount(2);
        var newer = await ProfileSettings.PlanAsync(repo, Root);
        repo.FailWrite = path => path.EndsWith(ProfileSettings.FileName, StringComparison.Ordinal);
        Func<Task> failed = () => ProfileSettings.AcceptAsync(repo, Root, newer.ReviewHash!);
        await failed.Should().ThrowAsync<IOException>();
        repo.Files[PathOf(".chezmoiignore")].Should().Be("keep");
        repo.Files.Should().HaveCount(2);
    }

    [TestMethod]
    public async Task Quoted_boolean_is_a_different_choice_and_never_uses_a_boolean_pin()
    {
        var repo = Repo();
        var plan = await ProfileSettings.PlanAsync(repo, Root);
        repo.WithFile(PathOf(ProfileSettings.FileName), plan.LockJson!)
            .WithFile(PathOf(SpecLoader.FileName), Sample.Replace(": true", ": 'true'", StringComparison.Ordinal));
        var missing = await ProfileSettings.PlanAsync(repo, Root);
        missing.Diagnostics.Should().Contain(d => d.Message.Contains("\"true\""));
        missing.ReviewHash.Should().BeNull();
        (await Resolve(repo)).Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Subset_uses_group_declarations_and_merge_rejects_conflicting_or_malformed_definitions()
    {
        var json = (await ProfileSettings.PlanAsync(Repo(), Root)).LockJson!;
        var dev = ProfileSettings.Subset(Sample, "dev", json);
        dev.Should().Contain("finder-appleshowallfiles").And.NotContain("windows-file-extensions-hidden")
            .And.NotContain("advertising-id");
        ProfileSettings.Merge(json, dev).Should().Be(json);
        ProfileSettings.Merge(null, dev).Should().Be(dev);
        var parsed = JsonNode.Parse(dev)!;
        parsed["pins"]![0]!["definition"]!["check"] = "different";
        Action conflict = () => ProfileSettings.Merge(json, parsed.ToJsonString());
        conflict.Should().Throw<InvalidDataException>();
        parsed["pins"]![0]!["approval"] = "administrator";
        Action invalid = () => ProfileSettings.Merge(null, parsed.ToJsonString());
        invalid.Should().Throw<InvalidDataException>();
        Action duplicate = () => ProfileSettings.Merge(null, """{"version":1,"pins":[],"pins":[]}""");
        duplicate.Should().Throw<InvalidDataException>();
        Action missing = () => ProfileSettings.Subset(Sample, "privacy", dev);
        missing.Should().Throw<InvalidDataException>();
        var incomplete = JsonNode.Parse(dev)!;
        incomplete["pins"]![0]!["definition"]!.AsObject().Remove("version");
        Action noVersion = () => ProfileSettings.Merge(null, incomplete.ToJsonString());
        noVersion.Should().Throw<InvalidDataException>();
    }

    [TestMethod]
    public async Task Scripts_are_reviewable_but_never_run_and_are_guarded_for_one_profile_and_os()
    {
        var repo = Scripts().WithFile(PathOf("scripts/backup.sh"), "keep");
        var review = await ProfileSettings.PlanAsync(repo, Root);
        review.Scripts.Should().HaveCount(2);
        review.Changed.Should().BeFalse();
        (await Resolve(repo, "home", TargetOs.MacOS)).Files.Should().BeEmpty();
        (await Resolve(repo)).Files.Should().BeEmpty();
        var result = await Resolve(repo, "work", TargetOs.MacOS);
        result.Diagnostics.Should().BeEmpty();
        var item = result.Items.Single();
        item.Check.Should().Be("/bin/sh '.hermitcrab/settings/check.sh'");
        item.Apply.Should().StartWith(".chezmoiscripts/run_onchange_").And.EndWith("-company-dock.sh.tmpl");
        var body = result.Files[item.Apply!];
        body.Should().Contain("eq (index . \"profile\") \"work\"").And.Contain("eq .chezmoi.os \"darwin\"")
            .And.Contain("exit 23").And.NotContain("{{ template }}");
        repo.WithFile(PathOf(".hermitcrab/settings/set.sh"), "exit 24");
        (await Resolve(repo, "work", TargetOs.MacOS)).Files[item.Apply!].Should().NotBe(body);
        repo.Files.Should().HaveCount(4);
        repo.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("company-dock", "../outside")]
    [DataRow(".hermitcrab/settings/check.sh", "/tmp/check.sh")]
    [DataRow(".hermitcrab/settings/check.sh", ".hermitcrab/settings/../check.sh")]
    [DataRow(".hermitcrab/settings/check.sh", ".hermitcrab/settings/a'$(bad).sh")]
    [DataRow(".hermitcrab/settings/check.sh", ".hermitcrab/settings/AUX.sh")]
    [DataRow(".hermitcrab/settings/set.sh", ".hermitcrab/settings/set.ps1")]
    [DataRow(".hermitcrab/settings/set.sh", "scripts/backup.sh")]
    public async Task Rejects_unsafe_ids_and_script_paths(string original, string replacement)
    {
        var repo = Scripts(Custom.Replace(original, replacement, StringComparison.Ordinal));
        var result = await Resolve(repo, "work", TargetOs.MacOS);
        result.Diagnostics.Should().Contain(d => d.Severity == DiagnosticSeverity.Error);
        result.Files.Should().BeEmpty();
        repo.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(".hermitcrab")]
    [DataRow(".hermitcrab/settings")]
    [DataRow(".hermitcrab/settings/set.sh")]
    [DataRow("hermitcrab.lock.json")]
    public async Task Links_are_not_followed(string path)
    {
        var repo = Scripts().WithLink(PathOf(path));
        var result = await Resolve(repo, "work", TargetOs.MacOS);
        result.Diagnostics.Should().Contain(d => d.Severity == DiagnosticSeverity.Error);
        result.Items.Should().BeEmpty();
        repo.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Effective_machine_choice_wins_even_at_the_same_location_as_a_group_declaration()
    {
        var repo = Repo();
        var review = await ProfileSettings.PlanAsync(repo, Root);
        await ProfileSettings.AcceptAsync(repo, Root, review.ReviewHash!);
        const string local = "\n\nsettings:\n      windows: { show-file-extensions: false }";
        var preview = ProfileComposer.PreviewForMachine(Sample, "work", TargetOs.Windows, [], local);
        var sources = preview.Items.Single().Locations;
        sources.Should().HaveCount(2);
        sources[0].Should().Be(sources[1]);
        var result = await ProfileSettings.ResolveAsync(repo, Root, Sample, preview, TargetOs.Windows);
        result.Items.Single().Tweak.Should().Be("windows-file-extensions-hidden");
        (await Resolve(repo)).Items.Single().Tweak.Should().Be("windows-file-extensions-shown");
        repo.Files.Should().HaveCount(3);
    }

    [TestMethod]
    public async Task Windows_check_runs_from_repo_and_apply_is_a_guarded_powershell_template()
    {
        var yaml = Custom.Replace("macos", "windows", StringComparison.Ordinal).Replace(".sh", ".ps1", StringComparison.Ordinal);
        var repo = Repo(yaml).WithFile(PathOf(".hermitcrab/settings/check.ps1"), "exit 1")
            .WithFile(PathOf(".hermitcrab/settings/set.ps1"), "throw 'failed'");
        var result = await Resolve(repo);
        result.Items.Single().Check.Should().Contain("& './.hermitcrab/settings/check.ps1'");
        result.Files.Single().Key.Should().EndWith(".ps1.tmpl");
        result.Files.Single().Value.Should().Contain("eq .chezmoi.os \"windows\"")
            .And.Contain("throw 'failed'").And.Contain("$ErrorActionPreference = 'Stop'");
        repo.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Manual_choice_keeps_the_check_and_instructions_without_a_script()
    {
        var repo = Repo("""
            groups: { dev: { settings: { windows: { windows-copilot-key: Context menu } } } }
            profiles: { work: { includes: [dev] } }
            """);
        var review = await ProfileSettings.PlanAsync(repo, Root);
        review.Changes.Single().Approval.Should().Be("manual");
        await ProfileSettings.AcceptAsync(repo, Root, review.ReviewHash!);
        var result = await Resolve(repo);
        var item = result.Items.Single();
        item.SetupCheck.Should().Be(review.Changes.Single().After.Check);
        item.Note.Should().Contain("In Settings").And.Contain("Context menu");
        item.Expected.Should().Be(review.Changes.Single().After.Title);
        item.Session.Should().Be(SessionRequirement.Local);
        result.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Administrator_actions_keep_the_builtin_check_and_cannot_become_bulk_scripts()
    {
        var repo = Repo("""
            groups: { dev: { settings: { windows: { long-paths: true } } } }
            profiles: { work: { includes: [dev] } }
            """);
        var review = await ProfileSettings.PlanAsync(repo, Root);
        review.Changes.Single().Approval.Should().Be("administrator");
        await ProfileSettings.AcceptAsync(repo, Root, review.ReviewHash!);
        var resolved = await Resolve(repo);
        MachineSetting.Matches(resolved.Items.Single(), TargetOs.Windows).Should().BeTrue();
        resolved.Files.Should().BeEmpty();
        resolved.Diagnostics.Should().Contain(d => d.Message.Contains("administrator"));
        var tampered = JsonNode.Parse(review.LockJson!)!;
        tampered["pins"]![0]!["definition"]!["set"] = "unapproved";
        repo.WithFile(PathOf(ProfileSettings.FileName), tampered.ToJsonString());
        (await Resolve(repo)).Items.Should().BeEmpty();
    }
}
