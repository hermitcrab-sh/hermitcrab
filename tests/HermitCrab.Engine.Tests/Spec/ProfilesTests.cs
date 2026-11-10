using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Tests.Spec;

/// <summary>Where a repo's profiles and a machine's profile come from: the config template's question, and chezmoi's data.</summary>
[TestClass]
public sealed class ProfilesTests
{
    [TestMethod]
    public void HermitCrabs_own_template_is_read_back_as_the_question_it_asks()
    {
        var prompt = Profiles.ParsePrompt(Profiles.Template(["standard", "minimal-dev"]), ".chezmoi.toml.tmpl");

        prompt.Should().Be(new ProfilePrompt(".chezmoi.toml.tmpl", "Which profile is this machine", prompt!.Choices));
        prompt.Choices.Should().Equal("standard", "minimal-dev");
    }

    /// <summary>A hand-written template often keeps the list in a variable.</summary>
    [TestMethod]
    public void The_choices_may_be_a_variable_set_to_a_list()
    {
        const string template = """
            {{- $profiles := list "work" "home" -}}
            {{- $profile := promptChoiceOnce . "profile" "Is this the \"work\" or home Mac" $profiles -}}
            [data]
              profile = {{ $profile | quote }}
            """;

        var prompt = Profiles.ParsePrompt(template, ".chezmoi.toml.tmpl")!;

        prompt.Prompt.Should().Be("Is this the \"work\" or home Mac");
        prompt.Choices.Should().Equal("work", "home");
    }

    [TestMethod]
    public void A_template_that_asks_no_profile_question_has_no_profiles()
    {
        Profiles.ParsePrompt("""{{ $email := promptStringOnce . "email" "Email" }}""", ".chezmoi.toml.tmpl").Should().BeNull();
        Profiles.ParsePrompt("""{{ promptChoiceOnce . "shell" "Which shell" (list "zsh" "fish") }}""", ".chezmoi.toml.tmpl").Should().BeNull();
    }

    [TestMethod]
    public async Task The_question_is_found_in_whichever_config_template_the_repo_has()
    {
        var transport = new FakeTransport().WithFile("/repo/.chezmoi.yaml.tmpl", """
            {{ $p := promptChoiceOnce . "profile" "Profile" (list "a" "b") }}
            data:
              profile: {{ $p }}
            """);

        var prompt = await Profiles.ReadPromptAsync(transport, transport.Target, "/repo");

        prompt!.Template.Should().Be(".chezmoi.yaml.tmpl");
        prompt.Choices.Should().Equal("a", "b");
        (await Profiles.ReadPromptAsync(new FakeTransport(), transport.Target, "/repo")).Should().BeNull();
    }

    [TestMethod]
    public async Task The_machines_profile_is_what_chezmoi_data_says()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("data"), Results.Ok("""{"chezmoi":{"os":"darwin"},"profile":"minimal-dev"}"""));

        var machine = await Profiles.ReadMachineProfileAsync(transport, transport.Target, "/repo");

        machine.Should().Be(new MachineProfile("minimal-dev"));
        transport.Calls.Single().Arguments.Should().Equal("--source", "/repo", "--no-tty", "data", "--format=json");
    }

    [TestMethod]
    public void No_profile_in_the_data_is_no_profile_and_broken_output_says_so()
    {
        Profiles.ParseData("""{"chezmoi":{}}""").Should().Be(new MachineProfile(null));
        Profiles.ParseData("""{"profile":""}""").Should().Be(new MachineProfile(null));
        Profiles.ParseData("not json").Problem.Should().Be("chezmoi data didn't print JSON.");
    }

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

    /// <summary>cubic on #13: the question is keyed by its decoded text, so Go's escapes are decoded as Go does.</summary>
    [TestMethod]
    public void Go_escapes_in_the_question_and_choices_are_decoded()
    {
        var prompt = Profiles.ParsePrompt("""{{ promptChoiceOnce . "profile" "Pick\u0020one\tnow \x41\101 \\ \"x\"" (list "min\u002ddev" "std") }}""", ".chezmoi.toml.tmpl")!;

        prompt.Prompt.Should().Be("Pick one\tnow AA \\ \"x\"");
        prompt.Choices.Should().Equal("min-dev", "std");
    }

    /// <summary>Baz on #13: a profile from chezmoi's config is shown with control and format characters replaced.</summary>
    [TestMethod]
    public void A_profile_is_shown_without_control_or_format_characters()
    {
        Profiles.Printable("work\u001b[2J\u202eevil\u200b").Should().Be("work?[2J?evil?");
        Profiles.Printable("minimal-dev").Should().Be("minimal-dev");
    }

    [TestMethod]
    public void Chezmoi_data_also_says_where_its_config_file_is()
    {
        Profiles.ParseData("""{"chezmoi":{"configFile":"/h/.config/chezmoi/chezmoi.toml"},"profile":"std"}""")
            .Should().Be(new MachineProfile("std", null, "/h/.config/chezmoi/chezmoi.toml"));
    }
}
