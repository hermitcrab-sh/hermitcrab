using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Fonts;

/// <summary>Native font discovery, profile selection, checks and fixes.</summary>
[TestClass]
public sealed class RepoFontsTests
{
    private const string MacScript = "/repo/.chezmoiscripts/run_onchange_after_install-fonts.sh.tmpl";
    private const string Installed = "/Users/tester/Library/Fonts/";

    private static FakeTransport Repo() => new FakeTransport()
        .WithFile("/repo/fonts/JetBrains Mono/JetBrainsMono-Regular.ttf", "regular")
        .WithFile("/repo/fonts/JetBrains Mono/otf/JetBrainsMono-Bold.OTF", "bold")
        .WithFile("/repo/fonts/JetBrains Mono/OFL.txt", "license")
        .WithFile("/repo/fonts/Hack.ttf", "hack")
        .WithFile("/repo/fonts/._Hack.ttf", "junk")
        .WithFile("/repo/fonts/README.md", "read me")
        .WithFile("/repo/fonts/empty/notes.txt", "no fonts");

    private static async Task<NativeSource> Read(FakeTransport transport) => (await RepoFonts.ReadAsync(transport, transport.Target, "/repo"))!;

    private static async Task<IReadOnlyList<CatalogItem>> Items(FakeTransport transport, params SpecItem[] items) =>
        BuildCatalog(items, await Read(transport));

    // ---- What fonts/ lists ----

    [TestMethod]
    public async Task A_folder_is_one_item_with_every_font_file_in_it_and_so_is_a_loose_file()
    {
        var fonts = await Read(Repo());

        fonts.Entries.Select(e => e.Id).Should().Equal("fonts/Hack.ttf", "fonts/JetBrains Mono");
        fonts.Entries[0].Files.Should().Equal("fonts/Hack.ttf");
        fonts.Entries[1].Files.Should().Equal("fonts/JetBrains Mono/JetBrainsMono-Regular.ttf", "fonts/JetBrains Mono/otf/JetBrainsMono-Bold.OTF");
        (await RepoFonts.ReadAsync(new FakeTransport(), new FakeTransport().Target, "/repo")).Should().BeNull("the repo has no fonts/");
        RepoFonts.Clashes(fonts).Should().BeEmpty();

        var clashing = await Read(Repo().WithFile("/repo/fonts/Other/hack.TTF", "x"));
        RepoFonts.Clashes(clashing).Should().ContainSingle().Which.Message.Should()
            .StartWith("fonts/Hack.ttf and fonts/Other/hack.TTF have the same file name");
    }

    [TestMethod]
    public async Task A_spec_entry_adds_to_the_font_it_names_rather_than_listing_it_twice()
    {
        var items = await Items(Repo(), new SpecItem("mono", ItemKind.Font)
        {
            Path = "fonts/JetBrains Mono", Profiles = ["work"], Note = "For the terminal",
        });

        items.Select(i => i.Id).Should().Equal("mono", "fonts/Hack.ttf");
        items[0].Native!.Files.Should().HaveCount(2);
        items[0].Item.Os.Should().Equal(TargetOs.MacOS, TargetOs.Windows);
        items[1].Kind.Should().Be(ItemKind.Font);
        items[1].InSpec.Should().BeFalse();
        Applicability.CantCheckHere(items[1], new FakeTransport().Target with { Os = TargetOs.Linux })!.State.Should().Be(ItemState.CantCheckHere);
    }

    [TestMethod]
    [DataRow("JetBrains Mono")]
    [DataRow("fonts/JetBrains Mono/")]
    [DataRow("fonts/a/b.ttf")]
    public void A_font_outside_the_top_level_of_fonts_is_refused(string path)
    {
        var yaml = $$"""
            groups:
              tools: { fonts: ["{{path}}"] }
            profiles:
              office: { includes: [tools] }
            """;

        ProfileComposer.Preview(yaml, "office", TargetOs.MacOS).Diagnostics.Should()
            .Contain(d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Expected a font file or family"));
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, 1)]
    [DataRow(TargetOs.Windows, 1)]
    [DataRow(TargetOs.Linux, 0)]
    public void A_profile_selects_fonts_only_for_mac_and_windows(TargetOs os, int count)
    {
        const string yaml = """
            groups:
              tools: { fonts: [fonts/Hack.ttf] }
            profiles:
              office: { includes: [tools] }
            """;

        var preview = ProfileComposer.Preview(yaml, "office", os);
        preview.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        preview.Items.Should().HaveCount(count);
    }

    // ---- Checking ----

    [TestMethod]
    public async Task On_a_mac_a_font_is_ok_only_when_every_file_is_installed_with_the_repos_contents()
    {
        var transport = Repo();
        async Task<(ItemState, string)> Check() => ById(await new FontBackend().CheckAsync(await Items(transport), Context(transport)))["fonts/JetBrains Mono"];

        (await Check()).Should().Be((ItemState.Missing, "None of its 2 files are installed."));
        transport.WithFile(Installed + "JetBrainsMono-Regular.ttf", "regular");
        (await Check()).Should().Be((ItemState.Drifted, "1 of its 2 files isn't installed."));
        transport.WithFile(Installed + "JetBrainsMono-Bold.OTF", "an older bold");
        (await Check()).Should().Be((ItemState.Drifted, "1 of its 2 files differs from the repo's."));
        transport.WithFile(Installed + "JetBrainsMono-Bold.OTF", "bold");
        (await Check()).Should().Be((ItemState.Ok, "2 files, installed for this user."));
        transport.Calls.Should().BeEmpty("a Mac has no registry to ask");
    }

    [TestMethod]
    public async Task On_windows_a_font_has_to_be_registered_too()
    {
        static string Base64(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
        const string Fonts = @"C:\Users\Jörg\AppData\Local\Microsoft\Windows\Fonts\";
        var registry = "";
        var transport = new FakeTransport().WithFile(@"/repo\fonts\Hack.ttf", "hack").WithFile(Fonts + "Hack.ttf", "hack")
            .Expect(c => c.Executable == "pwsh", _ => Results.Ok($"LOCALAPPDATA={Base64(@"C:\Users\Jörg\AppData\Local")}\r\n{registry}"));
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\Jörg" };
        var item = Item(new SpecItem("hack", ItemKind.Font) { Path = "fonts/Hack.ttf" }, new NativeEntry("fonts/Hack.ttf") { Files = ["fonts/Hack.ttf"] });
        async Task<ItemResult> Check() => (await new FontBackend().CheckAsync([item], Context(transport))).Single();

        var result = await Check();
        (result.State, result.Summary).Should().Be((ItemState.Drifted, "It isn't registered with Windows, so no app sees it."));

        registry = Base64(Fonts.ToLowerInvariant() + "hack.ttf") + "\r\n";
        (await Check()).State.Should().Be(ItemState.Ok, "Windows' paths have no case");
    }

    [TestMethod]
    public async Task A_registry_that_cant_be_read_is_a_failed_check_not_a_missing_font()
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "pwsh", Results.Fail("Access is denied."));
        transport.Target = transport.Target with { Os = TargetOs.Windows };

        var result = (await new FontBackend().CheckAsync([Item(new SpecItem("f", ItemKind.Font) { Path = "fonts/f.ttf" })], Context(transport))).Single();

        result.State.Should().Be(ItemState.CheckFailed);
        result.Summary.Should().Contain("Access is denied.");
    }

    // ---- Fixing ----

    [TestMethod]
    public async Task A_missing_font_script_requires_generation_and_leaves_the_source_unchanged()
    {
        var transport = Repo()
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState": {}, "scriptState": {}}"""));
        var before = transport.Files;
        var results = (await Items(transport)).Select(i => new ItemResult(i, ItemState.Missing, "")).ToList();

        var plan = await new Fixer().PlanAsync(results, Context(transport));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Select(r => r.Id).Should().BeEquivalentTo("fonts/Hack.ttf", "fonts/JetBrains Mono");
        plan.Refused.Should().OnlyContain(r => r.Summary.Contains("generate", StringComparison.OrdinalIgnoreCase));
        transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task A_fix_reruns_the_script_and_refuses_a_font_the_repo_doesnt_have()
    {
        var transport = Repo()
            .WithFile(MacScript, RepoFonts.Script(TargetOs.MacOS))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(RepoFonts.SourcePath(TargetOs.MacOS) + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState": {"/Users/tester/.chezmoiscripts/install-fonts.sh": {}}, "scriptState": {}}"""));
        var items = await Items(transport, new SpecItem("gone", ItemKind.Font) { Path = "fonts/Gone" },
            new SpecItem("hack", ItemKind.Font) { Path = "fonts/Hack.ttf" });
        var checkedItems = await new FontBackend().CheckAsync([.. items.Where(i => i.InSpec)], Context(transport));

        var plan = await new Fixer().PlanAsync(checkedItems, Context(transport));

        var action = plan.Actions.Should().ContainSingle().Which;
        action.Items.Select(i => i.Id).Should().Equal("hack");
        action.ClearState.Should().Equal(("entryState", "/Users/tester/.chezmoiscripts/install-fonts.sh"));
        action.Target.Should().Be("/Users/tester/.chezmoiscripts/install-fonts.sh");
        action.Step.Should().Be(FixStep.ScriptAfterFiles);
        plan.Refused.Single().Summary.Should().Be("Can't fix: There's no fonts/Gone in the repo to install.");
    }
}
