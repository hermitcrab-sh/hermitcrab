using System.Text;
using System.Text.Json.Nodes;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileExchangeTests
{
    private const string Empty = "groups: {} # preserve\nprofiles: {local: {includes: []}}\n";
    private const string Basic = """
        groups:
          tools:
            dotfiles: [.gitconfig]
            cli: [git]
          other: {manual: {private: Unrelated}}
        profiles:
          work: {includes: [tools, other]}
        """;

    private string _work = null!;
    private string From => Path.Combine(_work, "source");
    private string To => Path.Combine(_work, "recipient");
    private string Bundle => Path.Combine(_work, "tools.json");
    private string Yaml => Path.Combine(To, SpecLoader.FileName);
    private string Dotfile => Path.Combine(To, "dot_gitconfig");

    [TestInitialize]
    public void Before()
    {
        _work = Directory.CreateTempSubdirectory("hc-share-").FullName;
        if (OperatingSystem.IsMacOS() && _work.StartsWith("/var/", StringComparison.Ordinal))
        {
            _work = "/private" + _work;
        }

        Put(From, SpecLoader.FileName, Basic);
        Put(From, "dot_gitconfig", "shared");
        Put(To, SpecLoader.FileName, Empty);
    }

    [TestCleanup]
    public void After() => Directory.Delete(_work, recursive: true);

    private static void Put(string root, string relative, string content)
    {
        var file = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private void Export() => ProfileExchange.Export(From, "tools", Bundle);

    [TestMethod]
    [DataRow("- vscode\n")]
    [DataRow("apps: []\n")]
    [DataRow("profiles: {work: {apps: []}}")]
    public void Sharing_requires_named_groups_and_does_not_rewrite_sources(string flat)
    {
        Put(From, SpecLoader.FileName, flat);
        Action export = Export;
        export.Should().Throw<InvalidDataException>().WithMessage("*groups and profiles*");
        File.Exists(Bundle).Should().BeFalse();
        File.ReadAllText(Path.Combine(From, SpecLoader.FileName)).Should().Be(flat);

        Put(From, SpecLoader.FileName, Basic);
        Export();
        Put(To, SpecLoader.FileName, flat);
        Action review = () => Review();
        review.Should().Throw<InvalidDataException>().WithMessage("*groups and profiles*");
        File.ReadAllText(Yaml).Should().Be(flat);
        File.Exists(Dotfile).Should().BeFalse();
    }

    private void Edit(Action<JsonObject> customize)
    {
        var data = JsonNode.Parse(File.ReadAllText(Bundle))!.AsObject();
        customize(data);
        File.WriteAllText(Bundle, data.ToJsonString());
    }

    private ProfileExchangeReview Review(bool update = false, bool replace = false) =>
        ProfileExchange.Review(To, Bundle, update, replaceAssets: replace);

    private void Confirm(ProfileExchangeReview review, bool update = false, bool replace = false)
    {
        review.Confirmation.Should().NotBeNull(review.Summary);
        ProfileExchange.Confirm(To, Bundle, review.Confirmation!, update, replaceAssets: replace);
    }

    [TestMethod]
    public void Templated_dotfiles_block_export_and_conflict_with_plain_import_even_after_review()
    {
        Export();
        var review = Review();
        review.Confirmation.Should().NotBeNull();
        Put(To, "dot_gitconfig.tmpl", "private template");
        var conflict = Review();
        conflict.Confirmation.Should().BeNull();
        conflict.Summary.Should().Contain("CONFLICT").And.Contain("dot_gitconfig.tmpl").And.NotContain("private template");
        Action confirm = () => Confirm(review);
        confirm.Should().Throw<InvalidDataException>();
        File.Exists(Dotfile).Should().BeFalse();
        File.ReadAllText(Yaml).Should().Be(Empty);

        File.Delete(Bundle);
        File.Move(Path.Combine(From, "dot_gitconfig"), Path.Combine(From, "dot_gitconfig.tmpl"));
        Action export = Export;
        export.Should().Throw<InvalidDataException>().WithMessage("*templated dotfile dot_gitconfig.tmpl*");
        File.Exists(Bundle).Should().BeFalse();
    }

    [TestMethod]
    public void Round_trip_is_scoped_to_one_group_and_preserves_binary_assets_and_typed_versions()
    {
        Put(From, SpecLoader.FileName, """
            groups:
              tools:
                fonts: [fonts/Family, fonts/Single.otf]
                dotfiles: [.gitconfig, .config/editor/init, scripts/backup.sh]
                toolchains:
                  node: {via: fnm, versions: ["22", "24"], default: "24"}
                settings:
                  macos:
                    dock:
                      check: .hermitcrab/settings/check.sh
                      apply: .hermitcrab/settings/apply.sh
              other: {manual: {private: Unrelated}}
            profiles:
              work: {includes: [tools, other]}
            """);
        Put(From, "dot_config/editor/init", "selected");
        Put(From, "scripts/backup.sh", "echo backup");
        Put(From, ".hermitcrab/settings/check.sh", "echo checking\n");
        Put(From, ".hermitcrab/settings/apply.sh", "echo applying\n");
        Put(From, ".hermitcrab/settings/private.sh", "Unrelated");
        Put(From, "fonts/Family/notes.txt", "Unrelated");
        Put(From, "fonts/Single.otf", "single");
        Put(From, "fonts/Family/weight/bold.ttf", "");
        Put(From, "fonts/Other/extra.ttf", "Unrelated");
        Put(From, ".git/config", "Unrelated");
        byte[] bytes = [0, 1, 255, 128, 13, 10];
        File.WriteAllBytes(Path.Combine(From, "fonts/Family/weight/bold.ttf"), bytes);
        Export();

        var json = JsonNode.Parse(File.ReadAllText(Bundle))!;
        json["assets"]!.AsObject().Select(p => p.Key).Should().BeEquivalentTo(
            "dot_gitconfig", "dot_config/editor/init", "scripts/backup.sh", ".hermitcrab/settings/check.sh",
            ".hermitcrab/settings/apply.sh", "fonts/Family/weight/bold.ttf", "fonts/Single.otf");
        json.ToJsonString().Should().NotContain("Unrelated").And.NotContain("profiles");
        var review = ProfileExchange.Review(To, Bundle, rename: "mine");
        review.Summary.Should().Contain("echo checking").And.Contain("echo applying").And.Contain("Permissions")
            .And.Contain("SHA256").And.Contain("Binary");
        Directory.EnumerateFileSystemEntries(To).Should().Equal(Yaml);
        File.ReadAllText(Yaml).Should().Be(Empty);
        ProfileExchange.Confirm(To, Bundle, review.Confirmation!, rename: "mine");
        File.ReadAllText(Yaml).Should().Contain("# preserve").And.Contain("profiles: {local: {includes: []}}");
        var result = ProfileComposer.Preview(File.ReadAllText(Yaml), "local", TargetOs.MacOS);
        result.Diagnostics.Should().BeEmpty();
        result.Items.Should().BeEmpty();
        result.GroupItems["mine"].Single(i => i.Kind == ItemKind.Toolchain).Value.Should().Contain("default 24");
        File.ReadAllBytes(Path.Combine(To, "fonts/Family/weight/bold.ttf")).Should().Equal(bytes);
        File.ReadAllText(Path.Combine(To, ".hermitcrab/settings/apply.sh")).Should().Be("echo applying\n");
        File.Exists(Path.Combine(To, "hermitcrab.lock.json")).Should().BeFalse();

        var again = Path.Combine(_work, "again.json");
        ProfileExchange.Export(To, "mine", again);
        var copy = JsonNode.Parse(File.ReadAllText(again))!;
        JsonNode.DeepEquals(json["group"], copy["group"]).Should().BeTrue();
        JsonNode.DeepEquals(json["assets"], copy["assets"]).Should().BeTrue();
    }

    [TestMethod]
    public void Updated_group_preserves_unrelated_yaml_and_comments_and_shows_affected_profiles()
    {
        const string start = "# top\r\ngroups:\r\n  tools: # my tools\r\n";
        const string end = "  # shared\r\n  other: {apps: [rider]}\r\nprofiles: {dev: {includes: [tools, other]}}\r\n";
        File.WriteAllText(Yaml, start + "    cli: [jq] # my cli\r\n    apps: [chrome]\r\n" + end, Encoding.UTF8);
        Export();
        Review().Confirmation.Should().BeNull();
        var update = Review(update: true);
        update.Summary.Should().Contain("Affected profiles: dev").And.Contain("jq").And.Contain("git");
        Confirm(update, update: true);
        var content = File.ReadAllText(Yaml);
        content.Should().StartWith(start).And.EndWith(end).And.Contain("my cli").And.NotContain("chrome");
        File.ReadAllBytes(Yaml).AsSpan().StartsWith(Encoding.UTF8.Preamble).Should().BeTrue();
        Confirm(Review(update: true), update: true);
        File.ReadAllText(Yaml).Should().Be(content);
    }

    [TestMethod]
    public void Flow_and_block_maps_support_local_customization_without_rewriting_other_groups()
    {
        Export();
        Edit(doc => doc["group"]!["cli"] = new JsonArray("jq"));
        foreach (var existing in new[] { "groups: {keep: {}}", "groups:\n    keep: {}" })
        {
            File.WriteAllText(Yaml, existing + "\nprofiles: {p: {includes: [keep]}}\n");
            var review = Review();
            review.Summary.Should().Contain("jq");
            Confirm(review);
            File.ReadAllText(Yaml).Should().Contain("keep: {}").And.Contain("includes: [keep]");
        }
    }

    [TestMethod]
    public void Review_is_bound_to_destination_bundle_and_previous_bytes()
    {
        Export();
        var initial = Review();
        Assert.Throws<InvalidDataException>(() => ProfileExchange.Confirm(To, Bundle, initial.Confirmation!, rename: "other"));
        File.AppendAllText(Yaml, "# concurrent\n");
        Assert.Throws<InvalidDataException>(() => Confirm(initial));
        File.ReadAllText(Yaml).Should().EndWith("# concurrent\n");
        var next = Review();
        Edit(doc => doc["group"]!["cli"] = new JsonArray("jq"));
        Assert.Throws<InvalidDataException>(() => Confirm(next));
        File.Exists(Dotfile).Should().BeFalse();
        Confirm(Review());
        File.WriteAllText(Dotfile, "local edit");
        var blocked = Review(update: true);
        blocked.Confirmation.Should().BeNull();
        blocked.Summary.Should().Contain("--replace-assets");
        var replace = Review(update: true, replace: true);
        replace.Summary.Should().Contain("- local edit").And.Contain("+ shared");
        File.WriteAllText(Dotfile, "edited again");
        Assert.Throws<InvalidDataException>(() => Confirm(replace, update: true, replace: true));
        File.ReadAllText(Dotfile).Should().Be("edited again");
        Confirm(Review(update: true, replace: true), update: true, replace: true);
        File.ReadAllText(Dotfile).Should().Be("shared");
    }

    [TestMethod]
    public void Never_overwrite_unowned_files_or_files_shared_with_groups_or_overrides()
    {
        Export();
        Put(To, "dot_gitconfig", "private");
        Review().Confirmation.Should().BeNull();
        Review(update: true, replace: true).Confirmation.Should().BeNull();
        foreach (var yaml in new[]
        {
            "groups: {tools: {}}\nprofiles: {p: {includes: []}}",
            "groups: {tools: {dotfiles: [.gitconfig]}, other: {dotfiles: [.gitconfig]}}\nprofiles: {p: {includes: []}}",
            "groups: {tools: {dotfiles: [.gitconfig]}}\nprofiles: {p: {includes: [], overrides: {dotfiles: [.gitconfig]}}}",
        })
        {
            File.WriteAllText(Yaml, yaml);
            var review = Review(update: true, replace: true);
            review.Summary.Should().Contain("Path collision");
            review.Confirmation.Should().BeNull();
            File.ReadAllText(Dotfile).Should().Be("private");
        }

        Assert.Throws<IOException>(Export);
    }

    [TestMethod]
    [DataRow("../escape")]
    [DataRow("fonts/../escape.ttf")]
    [DataRow("/tmp/escape")]
    [DataRow("C:\\outside")]
    [DataRow("dot_gitconfig:stream")]
    [DataRow(".git/config")]
    [DataRow("hermitcrab.yaml")]
    [DataRow("unrelated.txt")]
    [DataRow("fonts/Family/CON.ttf")]
    [DataRow("dot_GITCONFIG")]
    public void Reject_malicious_or_unreferenced_bundle_entries(string path)
    {
        Export();
        Edit(doc => doc["assets"]![path] = "AA==");
        Assert.Throws<InvalidDataException>(() => Review());
        File.ReadAllText(Yaml).Should().Be(Empty);
        File.Exists(Dotfile).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("..")]
    [DataRow(".config/../../escape")]
    [DataRow(".ssh/id_rsa")]
    [DataRow(".git/config")]
    [DataRow("README.md")]
    [DataRow("scripts/../../escape")]
    [DataRow("scripts/bad\\name")]
    public void Reject_unsafe_references_on_export_and_import(string path)
    {
        Export();
        Edit(doc => doc["group"]!["dotfiles"] = new JsonArray(path));
        Assert.Throws<InvalidDataException>(() => Review());
        File.Delete(Bundle);
        Put(From, SpecLoader.FileName, $"groups: {{tools: {{dotfiles: ['{path}']}}}}\nprofiles: {{p: {{includes: []}}}}");
        Assert.Throws<InvalidDataException>(Export);
        File.Exists(Bundle).Should().BeFalse();
    }

    [TestMethod]
    public void Links_are_rejected_on_export_review_and_after_approval()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Creating Windows symlinks requires special privileges.");
        }

        Export();
        var review = Review();
        File.CreateSymbolicLink(Dotfile, Path.Combine(From, "dot_gitconfig"));
        Assert.Throws<InvalidDataException>(() => Confirm(review));
        File.Delete(Dotfile);
        File.Delete(Bundle);
        Put(From, SpecLoader.FileName, Basic.Replace(".gitconfig", ".config/editor"));
        Directory.CreateSymbolicLink(Path.Combine(From, "dot_config"), To);
        Assert.Throws<InvalidDataException>(Export);
        Directory.Delete(Path.Combine(From, "dot_config"));
        Put(From, "dot_config/editor", "new");
        Export();
        Directory.CreateSymbolicLink(Path.Combine(To, "dot_config"), From);
        Assert.Throws<InvalidDataException>(() => Review());
        File.Exists(Path.Combine(From, "editor")).Should().BeFalse();
    }

    [TestMethod]
    public void Missing_assets_wrong_script_locations_and_ambient_font_files_are_rejected()
    {
        Export();
        Edit(doc => doc["assets"]!.AsObject().Clear());
        Assert.Throws<InvalidDataException>(() => Review());
        File.Delete(Bundle);
        Put(From, SpecLoader.FileName, """
            groups:
              tools:
                settings:
                  macos:
                    custom: {check: scripts/check.sh, apply: .hermitcrab/settings/apply.sh}
            profiles: {p: {includes: []}}
            """);
        Assert.Throws<InvalidDataException>(Export);
        Put(From, SpecLoader.FileName, Basic.Replace("dotfiles: [.gitconfig]", "fonts: [fonts/Family]"));
        Put(From, "fonts/Family/a.ttf", "asset");
        Export();
        Put(To, "fonts/Family/b.ttf", "local");
        var review = Review();
        review.Confirmation.Should().BeNull();
        review.Summary.Should().Contain("fonts/Family/b.ttf");
    }

    [TestMethod]
    public async Task Only_selected_typed_pins_travel_and_existing_pins_and_ignore_rules_survive()
    {
        const string lockFile = "hermitcrab.lock.json";
        const string ignore = ".chezmoiignore";
        const string yaml = """
            groups:
              tools: {settings: {windows: {show-file-extensions: true}}}
              other: {settings: {windows: {show-file-extensions: false}}}
            profiles: {work: {includes: [tools]}}
            """;
        var transport = new FakeTransport().WithFile(Path.Combine(From, SpecLoader.FileName), yaml);
        var pins = await ProfileSettings.PlanAsync(transport, From, library: LibraryLoader.BuiltIn);
        pins.Diagnostics.Should().BeEmpty();
        transport.Calls.Should().BeEmpty();
        Put(From, SpecLoader.FileName, yaml);
        Put(From, lockFile, pins.LockJson!);
        Put(To, lockFile, ProfileSettings.Subset(yaml, "other", pins.LockJson));
        Put(To, ignore, "# mine\nunrelated\n");
        Export();
        File.ReadAllText(Bundle).Should().Contain("windows-file-extensions-shown").And.NotContain("windows-file-extensions-hidden");
        var review = Review();
        review.Summary.Should().Contain("HideFileExt").And.Contain("Set-ItemProperty").And.Contain("approval")
            .And.Contain("session").And.Contain(ignore);
        File.ReadAllText(Path.Combine(To, ignore)).Should().Be("# mine\nunrelated\n");
        Confirm(review);
        File.ReadAllText(Path.Combine(To, lockFile)).Should().Contain("windows-file-extensions-hidden")
            .And.Contain("windows-file-extensions-shown");
        File.ReadAllText(Path.Combine(To, ignore)).Should().Contain("# mine\nunrelated").And.Contain(lockFile);

        var approved = File.ReadAllText(Path.Combine(To, lockFile));
        Edit(doc => doc["settings"]!["pins"]![0]!["definition"]!["set"] = "Write-Output altered");
        var conflict = Review(update: true);
        conflict.Confirmation.Should().BeNull();
        conflict.Summary.Should().Contain("Write-Output altered").And.Contain("Conflicting definitions");
        Assert.Throws<InvalidDataException>(() => ProfileExchange.Confirm(To, Bundle, review.Confirmation!, update: true));
        Edit(doc => doc["settings"]!["pins"]![0]!["approval"] = "administrator");
        Assert.Throws<InvalidDataException>(() => Review(update: true));
        Edit(doc => doc["settings"] = JsonNode.Parse(pins.LockJson!));
        Assert.Throws<InvalidDataException>(() => Review(update: true));
        File.ReadAllText(Path.Combine(To, lockFile)).Should().Be(approved);
    }

    [TestMethod]
    public void Legacy_yaml_malformed_bundles_and_missing_pins_leave_no_writes()
    {
        Export();
        File.WriteAllText(Yaml, "items: []\n");
        Assert.Throws<InvalidDataException>(() => Review());
        File.ReadAllText(Yaml).Should().Be("items: []\n");
        File.WriteAllText(Yaml, Empty);
        Edit(doc => doc["version"] = 2);
        Assert.Throws<InvalidDataException>(() => Review());
        File.Delete(Bundle);
        Put(From, SpecLoader.FileName, Basic.Replace("cli: [git]", "settings: {windows: {show-file-extensions: true}}"));
        Assert.Throws<InvalidDataException>(Export);
        File.Exists(Bundle).Should().BeFalse();
    }
}
