using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class WelcomeViewModelTests
{
    private sealed class Rig
    {
        public FakeTransport Transport { get; } = new();

        public string? Folder { get; private set; }

        public List<string?> Reloads { get; } = [];

        public List<bool> Guides { get; } = [];

        public WelcomeViewModel Build() => new(Transport, Transport.Target, "/source", ImmediateDispatcher.Instance,
            f => Folder = f,
            (m, guide) =>
            {
                Reloads.Add(m);
                Guides.Add(guide);
                return Task.CompletedTask;
            });
    }

    [TestMethod]
    public async Task Enter_opens_the_field_and_enter_again_clones_and_reloads()
    {
        var rig = new Rig();
        rig.Transport.Expect(c => c.Arguments.Contains("init"), Results.Ok());
        var welcome = rig.Build();

        await welcome.ActivateAsync();
        welcome.IsEditing.Should().BeTrue();
        rig.Transport.Calls.Should().BeEmpty("nothing runs until there's a repo to clone");

        welcome.Field = "example-user";
        await welcome.ActivateAsync();

        rig.Transport.Calls.Single().Arguments.Should().EndWith("example-user");
        rig.Reloads.Should().Equal($"Cloned example-user. Nothing has been applied yet. {WelcomeViewModel.SetUpNext}");
        rig.Guides.Should().Equal([false], "a cloned repo is already set up");
        welcome.IsEditing.Should().BeFalse();
        welcome.IsBusy.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_clone_that_fails_stays_here_and_says_why()
    {
        var rig = new Rig();
        rig.Transport.Expect(c => c.Arguments.Contains("init"), Results.Fail("fatal: repository not found"));
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "nobody";

        await welcome.ActivateAsync();

        welcome.Problem.Should().Be("fatal: repository not found");
        rig.Reloads.Should().BeEmpty();
    }

    [TestMethod]
    public async Task An_empty_field_asks_rather_than_running()
    {
        var rig = new Rig();
        var welcome = rig.Build();
        await welcome.ActivateAsync();

        await welcome.ActivateAsync();

        welcome.Problem.Should().Be("GitHub username or repo URL first, then ↵.");
        welcome.IsEditing.Should().BeTrue();
        rig.Transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Starting_from_this_machine_offers_standard_as_its_profile_and_reports_what_it_drafted()
    {
        var rig = new Rig();
        rig.Transport.WithChezmoiProfiles()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\n"));
        var welcome = rig.Build();
        welcome.Move(1);
        welcome.ShowsField.Should().BeTrue("the field names this machine's profile");

        await welcome.ActivateAsync();
        welcome.Field.Should().Be("standard");
        await welcome.ActivateAsync();

        rig.Reloads.Should().Equal("Drafted from this machine, as the standard profile: 1 package(s).");
        rig.Guides.Should().Equal([true], "a draft goes straight on to what to do with it");
        rig.Transport.Files.Should().ContainKey("/source/hermitcrab.yaml");
        rig.Transport.Calls.Should().Contain(c => c.Arguments.Contains("Which profile is this machine=standard"));
    }

    [TestMethod]
    public async Task A_new_repo_starts_with_the_profile_typed()
    {
        var rig = new Rig();
        rig.Transport.WithChezmoiProfiles()
            .Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\n"));
        var welcome = rig.Build();
        welcome.Move(1);
        await welcome.ActivateAsync();
        welcome.Field = "minimal-dev";

        await welcome.ActivateAsync();

        Profiles.ParsePrompt(rig.Transport.Files["/source/.chezmoi.toml.tmpl"], ".chezmoi.toml.tmpl")!.Choices.Should().Equal("minimal-dev");
        rig.Reloads.Single().Should().StartWith("Drafted from this machine, as the minimal-dev profile");
    }

    /// <summary>chezmoi clones, then stops at the repo's question; the welcome asks it instead.</summary>
    private static Rig CloneWithProfiles()
    {
        var rig = new Rig();
        string? saved = null;
        rig.Transport.Expect(c => c.Arguments.Contains("data"), _ => Results.Ok(saved is null ? "{}" : $$"""{"profile":"{{saved}}"}"""));
        rig.Transport.Expect(c => c.Arguments.Contains("init"), c =>
        {
            if (c.Arguments.Contains("--promptChoice"))
            {
                saved = c.Arguments[^1].Split('=')[1];
                return Results.Ok();
            }

            rig.Transport.WithFile("/source/.chezmoi.toml.tmpl", Profiles.Template(["standard", "minimal-dev"]));
            return Results.Fail("Which profile is this machine (standard/minimal-dev)? chezmoi: template: chezmoi.toml:4:16: executing \"chezmoi.toml\" at <promptChoiceOnce . \"profile\" \"Which profile is this machine\" (list \"standard\" \"minimal-dev\")>: error calling promptChoiceOnce: EOF");
        });
        return rig;
    }

    [TestMethod]
    public async Task A_clone_with_profiles_asks_which_this_machine_is_and_saves_that()
    {
        var rig = CloneWithProfiles();
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "example-user";

        await welcome.ActivateAsync();

        rig.Reloads.Should().BeEmpty("not until the profile is chosen");
        welcome.IsChoosingProfile.Should().BeTrue();
        welcome.ProfileChoices.Should().Equal("standard", "minimal-dev");
        welcome.SelectedProfile.Should().Be("standard");
        welcome.HelpText.Should().Be(WelcomeViewModel.ProfileHelp);
        welcome.ShowsField.Should().BeFalse();

        welcome.Move(1);
        welcome.Move(1);
        welcome.SelectedProfile.Should().Be("minimal-dev", "the highlight stops at the end");
        await welcome.ActivateAsync();

        rig.Transport.Calls.Last(c => c.Arguments.Contains("init")).Arguments.Should().EndWith(["--promptChoice", "Which profile is this machine=minimal-dev"]);
        rig.Reloads.Should().Equal($"Cloned example-user. This machine is the minimal-dev profile. Nothing has been applied yet. {WelcomeViewModel.SetUpNext}");
        rig.Guides.Should().Equal(false);
        welcome.IsChoosingProfile.Should().BeFalse();
    }

    [TestMethod]
    public async Task Esc_at_the_profiles_goes_back_and_says_none_was_chosen()
    {
        var rig = CloneWithProfiles();
        var welcome = rig.Build();
        await welcome.ActivateAsync();
        welcome.Field = "example-user";
        await welcome.ActivateAsync();

        welcome.CancelEdit();

        welcome.IsChoosingProfile.Should().BeFalse();
        welcome.Problem.Should().Be("Cloned, but this machine has no profile yet. Clone again to choose one.");
        rig.Transport.Calls.Should().ContainSingle("nothing was saved");
        rig.Reloads.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_folder_is_saved_with_its_tilde_expanded_and_loaded()
    {
        var rig = new Rig();
        var welcome = rig.Build();
        welcome.Move(2);
        await welcome.ActivateAsync();
        welcome.Field = " ~/dotfiles ";

        await welcome.ActivateAsync();

        rig.Folder.Should().Be($"{rig.Transport.Target.HomeDirectory}/dotfiles");
        rig.Reloads.Should().Equal((string?)null);
    }

    [TestMethod]
    public async Task Esc_leaves_the_field_and_the_highlight_stays_put_while_typing()
    {
        var welcome = new Rig().Build();
        await welcome.ActivateAsync();

        welcome.Move(1);
        welcome.Selected!.Action.Should().Be(WelcomeAction.Clone, "j is a letter while the field is open");

        welcome.CancelEdit();
        welcome.IsEditing.Should().BeFalse();
        welcome.Move(1);
        welcome.Selected!.Action.Should().Be(WelcomeAction.Draft);
    }

    [TestMethod]
    public void The_highlight_stops_at_the_ends()
    {
        var welcome = new Rig().Build();

        welcome.Move(-1);
        welcome.Selected!.Action.Should().Be(WelcomeAction.Clone);
        welcome.Move(5);
        welcome.Selected!.Action.Should().Be(WelcomeAction.UseFolder);
    }
}
