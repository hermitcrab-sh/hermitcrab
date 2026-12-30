using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// The Spec view in a repo with profiles (<see cref="SpecRig.BuildProfiles"/>): each file tagged with the profiles it's
/// for, an item's or template block's first line tagged where it's for other profiles than its file, this machine's
/// profile marked, and <c>p</c> stepping the filter through all, every machine and each profile. A repo without profiles
/// has none of it.
/// </summary>
[TestClass]
public sealed class SpecProfileTests
{
    private static async Task<SpecViewModel> OpenSpec(StatusRig.Rig rig)
    {
        var spec = await SpecRig.Checked(rig);
        await spec.LoadAsync();
        return spec;
    }

    private static List<string> Shown(SpecViewModel spec) => [.. spec.Nodes.SelectMany(n => n.Children).Select(n => n.Label)];

    private static async Task<SpecViewModel> ShowFile(SpecViewModel spec, string path)
    {
        await spec.SelectAsync(spec.Nodes.SelectMany(n => n.Children).Single(n => n.File!.Path == path));
        return spec;
    }

    [TestMethod]
    public async Task Each_file_is_tagged_with_its_profiles_and_a_shared_one_with_every_machine()
    {
        var spec = await OpenSpec(SpecRig.BuildProfiles());

        spec.Nodes.SelectMany(n => n.Children).Select(n => (n.Label, n.Tag, n.IsMine)).Should().Equal(
            ("hermitcrab.yaml", "shared", false),
            ("Brewfile", "work", true),
            ("Brewfile", "home", false),
            ("config.toml", "work", true),
            ("install-packages.sh", "shared", false),
            ("caps-to-escape.sh", "home", false),
            ("test-mac.yaml", "", false));
        spec.Nodes.Should().AllSatisfy(g => g.Tag.Should().BeEmpty("a group has no tag"));
    }

    [TestMethod]
    public async Task An_items_first_line_is_tagged_with_its_profiles_and_this_machines_marked()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), "hermitcrab.yaml");

        spec.Lines.Where(l => l.Tag.Length > 0).Select(l => (l.Number, l.Tag, l.IsMine)).Should().Equal((4, "work", true), (9, "home", false));
        spec.Lines.Where(l => l.Profiles.Count > 0).Select(l => l.Number).Should().Equal(4, 5, 9, 10, 11);
        spec.Lines.Single(l => l.Number == 3).Profiles.Should().BeEmpty("the section header is shared");
        spec.Lines.Should().AllSatisfy(l => l.IsMuted.Should().BeFalse("the filter starts at all"));
    }

    [TestMethod]
    public async Task A_line_of_a_profile_file_isnt_tagged_as_the_file_is()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), SpecRig.WorkBrew);

        spec.Lines.Single().Profiles.Should().Equal("work");
        spec.Lines.Single().Tag.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Generated_mise_lines_inherit_the_profile_from_the_file()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), SpecRig.WorkMise);

        spec.Lines.Should().HaveCount(2).And.AllSatisfy(l => l.Profiles.Should().Equal("work"));
    }

    [TestMethod]
    public async Task The_filter_cycles_in_both_directions()
    {
        var spec = await OpenSpec(SpecRig.BuildProfiles());
        spec.Profiles.Should().Equal("work", "home");

        var seen = new List<string> { spec.FilesCaption };
        for (var i = 0; i < 4; i++)
        {
            await spec.CycleProfileAsync();
            seen.Add(spec.FilesCaption);
        }

        seen.Should().Equal("p profile: all", "p profile: shared", "p profile: work (this machine)", "p profile: home", "p profile: all");
        await spec.CycleProfileAsync(-1);
        spec.Filter.Should().Be(ProfileFilter.For("home"));
    }

    [TestMethod]
    public async Task Every_machine_shows_the_shared_files_and_mutes_the_profiles_items()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), "hermitcrab.yaml");

        await spec.CycleProfileAsync();

        spec.Filter.Should().Be(ProfileFilter.EveryMachine);
        Shown(spec).Should().Equal("hermitcrab.yaml", "install-packages.sh");
        spec.Lines.Where(l => l.IsMuted).Select(l => l.Number).Should().Equal(4, 5, 9, 10, 11);
        spec.Caption.Should().EndWith(" · showing shared");
    }

    [TestMethod]
    public async Task A_profile_shows_its_files_and_the_shared_files_with_lines_for_it_and_mutes_the_rest()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), "hermitcrab.yaml");

        await spec.CycleProfileAsync();
        await spec.CycleProfileAsync();

        spec.Filter.Should().Be(ProfileFilter.For("work"));
        Shown(spec).Should().Equal("hermitcrab.yaml", "Brewfile", "config.toml");
        spec.Lines.Where(l => !l.IsMuted).Select(l => l.Number).Should().Equal(4, 5);

        await spec.CycleProfileAsync();

        Shown(spec).Should().Equal("hermitcrab.yaml", "Brewfile", "caps-to-escape.sh");
        spec.Lines.Where(l => !l.IsMuted).Select(l => l.Number).Should().Equal(9, 10, 11);
    }

    [TestMethod]
    public async Task A_file_the_filter_leaves_out_gives_way_to_the_first_it_keeps()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), SpecRig.HomeBrew);

        await spec.CycleProfileAsync();
        await spec.CycleProfileAsync();

        spec.SelectedPath.Should().Be("hermitcrab.yaml", "the home Brewfile has nothing for work");
        spec.Lines.Should().NotBeEmpty();
    }

    [TestMethod]
    public async Task A_repo_without_profiles_has_no_tags_no_filter_and_cycling_does_nothing()
    {
        var spec = await OpenSpec(SpecRig.BuildWithoutProfiles());

        spec.HasProfiles.Should().BeFalse();
        spec.FilesCaption.Should().BeEmpty();
        spec.Nodes.SelectMany(n => n.Children).Should().AllSatisfy(n => n.Tag.Should().BeEmpty());
        spec.Lines.Should().AllSatisfy(l => l.Tag.Should().BeEmpty());
        Shown(spec).Should().Equal("hermitcrab.yaml", "install-packages.sh", "install-packages.ps1", "caps-to-escape.sh", "test-mac.yaml");

        var caption = spec.Caption;
        await spec.CycleProfileAsync();

        spec.Filter.Should().Be(ProfileFilter.All);
        spec.Caption.Should().Be(caption);

        await spec.CycleProfileAsync();
        spec.Filter.Should().Be(ProfileFilter.All, "the view model steps no filter without profiles, whoever asks");
    }

    [TestMethod]
    public async Task Native_files_in_the_source_do_not_become_profile_outputs()
    {
        var rig = SpecRig.BuildProfiles();
        rig.Transport.WithFile("/repo/dot_config/mise/config.toml", "local edits")
            .WithFile("/repo/Brewfile", "local edits");

        var spec = await OpenSpec(rig);

        spec.Nodes.SelectMany(n => n.Children).Select(n => n.File!.Path)
            .Should().Contain(SpecRig.WorkMise).And.Contain(SpecRig.WorkBrew)
            .And.NotContain("dot_config/mise/config.toml").And.NotContain("Brewfile");
    }
}
