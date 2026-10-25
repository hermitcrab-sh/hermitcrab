using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Tests.Catalog;

[TestClass]
public sealed class ItemCatalogTests
{
    private const string Brewfile = """
        tap "homebrew/bundle"
        brew "git"
        brew("ripgrep")
        cask "homebrew/cask/ghostty"   # the terminal
        # brew "commented-out"
        if OS.mac?
          mas "Bob's Tool", id: 123456789
        end
        vscode 'ms-dotnettools.csharp'
        brew "git"
        """;

    private static MachineSpec Spec(string yaml) => SpecLoader.Parse(yaml).Spec ?? throw new AssertFailedException("spec didn't parse");

    [TestMethod]
    public void Brewfile_lists_packages_with_their_lines_and_skips_taps_comments_and_repeats()
    {
        var source = BrewfileParser.Parse(Brewfile);

        source.Entries.Select(e => (e.Id, e.Subtype, e.Location!.Value.Line)).Should().Equal(
            ("git", "brew", 2),
            ("ripgrep", "brew", 3),
            ("homebrew/cask/ghostty", "cask", 4),
            ("Bob's Tool", "mas", 7),
            ("ms-dotnettools.csharp", "vscode", 9));
        source.Entries.Single(e => e.Subtype == "mas").Session.Should().Be(SessionRequirement.Local);
    }

    [TestMethod]
    public void Chezmoi_managed_paths_are_normalized_and_deduplicated()
    {
        var source = ChezmoiManagedParser.Parse(".zshrc\n.config/ghostty/config\r\n\n./.zshrc\n");

        source.Entries.Select(e => e.Id).Should().Equal(".zshrc", ".config/ghostty/config");
    }

    [TestMethod]
    public void A_spec_note_lands_on_the_native_entry_and_unlisted_native_entries_still_appear()
    {
        var spec = Spec("""
            items:
              - id: ghostty
                kind: package
                backend: brew
                note: The terminal.
              - id: zshrc
                kind: dotfile
                path: ~/.zshrc
                note: Shell setup.
              - id: 1password-signin
                kind: manual
            """);
        var sources = new[] { BrewfileParser.Parse(Brewfile), ChezmoiManagedParser.Parse(".zshrc\n.gitconfig\n") };

        var result = ItemCatalog.Build(spec, sources);

        result.Diagnostics.Should().BeEmpty();
        result.Items.Select(i => (i.Id, i.Kind, i.InSpec)).Should().Equal(
            ("ghostty", ItemKind.Package, true),
            ("zshrc", ItemKind.Dotfile, true),
            ("1password-signin", ItemKind.Manual, true),
            ("git", ItemKind.Package, false),
            ("ripgrep", ItemKind.Package, false),
            ("Bob's Tool", ItemKind.Package, false),
            ("ms-dotnettools.csharp", ItemKind.Package, false),
            (".gitconfig", ItemKind.Dotfile, false));

        var ghostty = result.Items[0];
        ghostty.Item.Note.Should().Be("The terminal.");
        ghostty.Native!.Id.Should().Be("homebrew/cask/ghostty", "the short spec name matches the Brewfile's full name");
        result.Items[1].Native!.Id.Should().Be(".zshrc");
        result.Items[2].Native.Should().BeNull();

        var gitconfig = result.Items[^1];
        gitconfig.Item.Path.Should().Be("~/.gitconfig");
        result.Items.Single(i => i.Id == "Bob's Tool").Item.Session.Should().Be(SessionRequirement.Local);
        result.Items.Single(i => i.Id == "git").Item.Backend.Should().Be(PackageBackend.Brew);
    }

    [TestMethod]
    public void A_spec_package_missing_from_a_read_native_file_is_a_warning_but_one_never_read_is_not()
    {
        var spec = Spec("""
            items:
              - id: wezterm
                kind: package
                backend: brew
              - id: Microsoft.PowerToys
                kind: package
                backend: winget
              - id: vimrc
                kind: dotfile
                path: ~/.vimrc
            """);

        var result = ItemCatalog.Build(spec, [BrewfileParser.Parse(Brewfile)]);

        result.Diagnostics.Select(d => d.ToString()).Should().Equal(
            "2:5: warning: Item `wezterm` is in hermitcrab.yaml but not in Brewfile, so nothing installs it.");
        result.Items.Where(i => i.InSpec).Select(i => i.Id).Should().Equal("wezterm", "Microsoft.PowerToys", "vimrc");
        result.Items.Where(i => i.InSpec).Should().OnlyContain(i => i.Native == null);
    }

    [TestMethod]
    public void Package_names_match_case_insensitively_but_different_taps_do_not_match()
    {
        var spec = Spec("""
            items:
              - id: GIT
                kind: package
                backend: brew
              - id: other/tap/ghostty
                kind: package
                backend: brew
            """);

        var result = ItemCatalog.Build(spec, [BrewfileParser.Parse(Brewfile)]);

        result.Items[0].Native!.Id.Should().Be("git");
        result.Items[1].Native.Should().BeNull("other/tap/ghostty is not homebrew/cask/ghostty");
    }

    [TestMethod]
    public void A_winget_spec_item_never_claims_a_brew_entry()
    {
        var spec = Spec("items:\n  - id: git\n    kind: package\n    backend: winget\n");

        var result = ItemCatalog.Build(spec, [BrewfileParser.Parse(Brewfile)]);

        result.Items[0].Native.Should().BeNull();
        result.Items.Count(i => i.Id == "git").Should().Be(2, "the Brewfile's git is its own item");
    }
}
