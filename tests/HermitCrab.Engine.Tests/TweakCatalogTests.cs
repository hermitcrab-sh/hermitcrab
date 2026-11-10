using System.Text.RegularExpressions;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>What ships in tweaks.json. These commands end up running on people's machines, so the shape of every one is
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
        var set = new Regex("""^defaults( -currentHost)? write [\w.-]+ "[^"$`\\]+" -(bool|int|float|string) "[^"$`\\]*"( && killall [A-Za-z]+)?$""");
        var check = new Regex("""^defaults( -currentHost)? read [\w.-]+ "[^"$`\\]+" 2>/dev/null \| grep -qxF "[^"$`\\]*"$""");

        Mac.Should().OnlyContain(t => set.IsMatch(t.Set) && check.IsMatch(t.Check));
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

    [TestMethod]
    public void Every_word_of_a_search_must_match_somewhere()
    {
        var tweak = new Tweak("x", "macos", "Dock", "Autohide: true", "Hide it when the mouse is out", null, "c", "s");

        TweakCatalog.Matches(tweak, "DOCK mouse").Should().BeTrue();
        TweakCatalog.Matches(tweak, "dock finder").Should().BeFalse();
        TweakCatalog.Matches(tweak, "  ").Should().BeTrue();
    }
}
