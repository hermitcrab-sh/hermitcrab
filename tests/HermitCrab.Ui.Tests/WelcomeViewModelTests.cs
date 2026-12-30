using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class WelcomeViewModelTests
{
    private const string Source = "/parent/dots";
    private const string Url = "https://example.org/team/profiles.git";
    private readonly FakeTransport _transport = new();
    private readonly List<string> _opened = [];

    private WelcomeViewModel Welcome(bool canClone = true) => new(_transport, Source, canClone, folder =>
    {
        _opened.Add(folder);
        return Task.CompletedTask;
    });

    [TestMethod]
    public async Task Navigation_stops_at_the_ends_and_cancel_does_nothing()
    {
        var welcome = Welcome();
        welcome.Move(-3);
        welcome.Selected!.Label.Should().Be("Use a folder");
        welcome.Move(3);
        welcome.Selected!.Label.Should().Be("Clone a profile repo");
        await welcome.ActivateAsync();
        welcome.IsEditing.Should().BeTrue();
        welcome.Field = Url;
        welcome.Move(-1);
        welcome.Selected!.Label.Should().Be("Clone a profile repo");
        await welcome.ActivateAsync();
        welcome.ConfirmingClone.Should().BeTrue();
        welcome.CancelEdit();
        await welcome.ConfirmCloneAsync();
        welcome.IsEditing.Should().BeFalse();
        welcome.Move(-1);
        await welcome.ActivateAsync();
        welcome.Field.Should().BeEmpty();
        welcome.CancelEdit();
        _transport.Calls.Should().BeEmpty();
        _opened.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Folder_only_chooser_accepts_a_corrected_path_without_running_commands()
    {
        var welcome = Welcome(canClone: false);
        welcome.Choices.Should().ContainSingle();
        await welcome.ActivateAsync();
        welcome.Field = "   ";
        await welcome.ActivateAsync();
        welcome.Problem.Should().NotBeNull();
        welcome.IsEditing.Should().BeTrue();
        _opened.Should().BeEmpty();
        welcome.Field = " ~/folder with spaces ";
        await welcome.ActivateAsync();
        _opened.Should().Equal("~/folder with spaces");
        _transport.Calls.Should().BeEmpty();
        _transport.Files.Should().BeEmpty();
    }

    private async Task<WelcomeViewModel> CloneField(string url = Url)
    {
        var welcome = Welcome();
        welcome.Move(1);
        await welcome.ActivateAsync();
        welcome.Field = url;
        _transport.Calls.Should().BeEmpty();
        return welcome;
    }

    [TestMethod]
    [DataRow(Url)]
    [DataRow("ssh://git@example.org/team/profiles.git")]
    public async Task Confirming_runs_only_git_clone_then_opens_the_destination(string url)
    {
        _transport.Expect("git", ["clone", "--", url, Source], Results.Ok());
        var welcome = await CloneField(url);
        await welcome.ActivateAsync();
        welcome.ConfirmingClone.Should().BeTrue();
        _transport.Calls.Should().BeEmpty();
        await welcome.ConfirmCloneAsync();
        _opened.Should().Equal(Source);
        var command = _transport.Calls.Should().ContainSingle().Which;
        command.Executable.Should().Be("git");
        command.Arguments.Should().Equal("clone", "--", url, Source);
        command.Environment!["GIT_TERMINAL_PROMPT"].Should().Be("0");
        welcome.IsBusy.Should().BeFalse();
    }

    [TestMethod]
    [DataRow("https://token@example.org/profiles")]
    [DataRow("https://user:token@example.org/profiles")]
    [DataRow("https://example.org/profiles?key=token")]
    [DataRow("ssh://user:token@example.org/profiles")]
    [DataRow("git@example.org:token/repo.git")]
    [DataRow("file:///token")]
    [DataRow("--config=token")]
    public async Task Credentials_and_unsupported_URLs_are_rejected_without_echoing_the_field(string url)
    {
        var welcome = await CloneField(url);
        await welcome.ActivateAsync();
        welcome.Problem.Should().Contain("ssh://user@host/path").And.NotContain("token");
        welcome.Field.Should().BeEmpty();
        _transport.Calls.Should().BeEmpty();
        _opened.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Failure_never_repeats_a_URL_or_Git_output_and_can_be_retried()
    {
        var attempt = 0;
        _transport.Expect("git", ["clone"], _ => ++attempt == 1 ? Results.Fail($"fatal: {Url} secret") : Results.Ok());
        var welcome = await CloneField();
        await welcome.ActivateAsync();
        await welcome.ConfirmCloneAsync();
        welcome.Problem.Should().Contain("Clone failed").And.NotContain("example.org").And.NotContain("secret");
        welcome.IsEditing.Should().BeTrue();
        welcome.Field.Should().BeEmpty();
        _opened.Should().BeEmpty();
        welcome.Field = Url;
        await welcome.ActivateAsync();
        await welcome.ConfirmCloneAsync();
        welcome.Problem.Should().BeNull();
        _opened.Should().Equal(Source);
        _transport.Calls.Should().HaveCount(2);
    }

    [TestMethod]
    [DataRow("/parent", true)]
    [DataRow(Source, true)]
    [DataRow(Source + "/.git", true)]
    [DataRow(Source + "/.git", false)]
    [DataRow(Source + "/hermitcrab.yaml", false)]
    [DataRow(Source + "/Brewfile", false)]
    public async Task Clone_rechecks_for_occupants_and_links_at_confirmation(string path, bool link)
    {
        var welcome = await CloneField();
        await welcome.ActivateAsync();
        if (link)
        {
            _transport.WithLink(path);
        }
        else
        {
            _transport.WithFile(path, "do not touch");
        }
        var before = _transport.Files;
        await welcome.ConfirmCloneAsync();
        welcome.Problem.Should().NotBeNull();
        _transport.Files.Should().BeEquivalentTo(before);
        _transport.Calls.Should().BeEmpty();
        _opened.Should().BeEmpty();
    }
}
