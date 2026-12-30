using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfilesTests
{
    [TestMethod]
    public void A_profile_names_files_so_only_plain_names_go()
    {
        Profiles.IsValidName("minimal-dev").Should().BeTrue();
        Profiles.IsValidName("work_2.0").Should().BeTrue();
        Profiles.IsValidName("../etc").Should().BeFalse();
        Profiles.IsValidName(".hidden").Should().BeFalse();
        Profiles.IsValidName("two words").Should().BeFalse();
        Profiles.IsValidName("").Should().BeFalse();
    }

    /// <summary>Baz on #13: a profile from chezmoi's config is shown with control and format characters replaced.</summary>
    [TestMethod]
    public void A_profile_is_shown_without_control_or_format_characters()
    {
        Profiles.Printable("work\u001b[2J\u202eevil\u200b").Should().Be("work?[2J?evil?");
        Profiles.Printable("minimal-dev").Should().Be("minimal-dev");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("-work")]
    [DataRow("my work")]
    [DataRow("work\"")]
    [DataRow("../work")]
    [DataRow("a,b")]
    public void A_name_that_cant_name_a_file_is_refused(string name)
    {
        Profiles.NameProblem(name, ["standard"]).Should().Contain("can't be a profile");
    }

    [TestMethod]
    public void A_profile_the_list_has_already_is_refused_in_any_case()
    {
        Profiles.NameProblem("work", ["standard", "work"]).Should().Be("work is one of the repo's profiles already.");
        Profiles.NameProblem("Work", ["standard", "work"]).Should().Contain("would be the same file");
    }

    [TestMethod]
    public void Switching_names_the_profile_only_items_that_stop_and_start_being_checked()
    {
        CatalogItem Item(string id, params string[] profiles) => new(new SpecItem(id, ItemKind.Package) { Profiles = profiles }, null);
        CatalogItem[] items =
        [
            Item("git"),
            Item("slack", "standard"),
            Item("docker", "minimal-dev"),
            Item("both", "standard", "minimal-dev"),
            new(new SpecItem("winget-only", ItemKind.Package) { Profiles = ["minimal-dev"], Os = [TargetOs.Windows] }, null),
        ];

        var (stops, starts) = Profiles.Switching(items, TargetOs.MacOS, "standard", "minimal-dev");

        stops.Should().Equal("slack");
        starts.Should().Equal("docker");
        Profiles.Switching(items, TargetOs.MacOS, null, "standard").Starts.Should().Equal("slack", "both");
    }
}
