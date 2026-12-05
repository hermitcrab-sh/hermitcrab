using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary><c>hermitcrab setup</c>'s steps, with a scripted terminal: what it asks, what it does without asking, and its
/// exit code.</summary>
[TestClass]
public sealed class SetupRunTests
{
    /// <summary>A terminal that answers from a script, and fails a test that asks what <c>--yes</c> shouldn't.</summary>
    private sealed class Host(bool answer = true, bool mayAsk = true, bool terminal = true) : ISetupHost
    {
        public List<string> Said { get; } = [];

        public List<string> Asked { get; } = [];

        public void Say(string text) => Said.Add(text);

        public bool Confirm(string question)
        {
            mayAsk.Should().BeTrue($"nothing should be asked, but it asked: {question}");
            Asked.Add(question);
            return answer;
        }

        public string? Choose(string question, IReadOnlyList<string> choices) => null;

        public string? Path { get; set; } = "/usr/bin:/bin";

        public bool HasTerminal => terminal;
    }

    private sealed class Answering(Func<CatalogItem, ItemState> answer) : IBackend
    {
        public string Name => "scripted";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, answer(i), ""))]);
    }

    private const string CapsScript = ".chezmoiscripts/run_onchange_caps.sh";

    /// <summary>caps is missing until chezmoi applies, then <paramref name="capsAfter"/>; signin is a manual step.</summary>
    private static (FakeTransport Transport, Workspace Workspace) Machine(ItemState capsAfter = ItemState.Ok, string status = "")
    {
        var applied = false;
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(status))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(CapsScript + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("apply"), _ => { applied = true; return Results.Ok(); })
            .Expect("/bin/sh", ["-c"], Results.Ok("/bin/zsh"));
        var items = new[]
        {
            Item(new SpecItem("caps", ItemKind.Setting) { Check = "true", Apply = CapsScript }),
            Item(new SpecItem("signin", ItemKind.Manual)),
        };
        var checker = new Checker([new Answering(i => i.Kind == ItemKind.Manual ? ItemState.Manual : applied ? capsAfter : ItemState.Missing)]);
        return (transport, new Workspace(Context(transport), items, [], checker: checker));
    }

    [TestMethod]
    public async Task Set_up_with_only_a_manual_step_left_exits_0()
    {
        var (transport, workspace) = Machine();

        var code = await new SetupRun(transport, new Host(mayAsk: false)).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        transport.Calls.Should().Contain(c => c.Interactive && c.Arguments.Contains("apply"));
    }

    [TestMethod]
    public async Task Anything_else_left_exits_1_and_is_named()
    {
        var (transport, workspace) = Machine(capsAfter: ItemState.CheckFailed);
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain(s => s.StartsWith("  left: caps is check failed", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Without_yes_it_asks_once_before_applying_and_a_no_applies_nothing()
    {
        var (transport, workspace) = Machine();
        var host = new Host(answer: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        host.Asked.Should().ContainSingle().Which.Should().StartWith("Run chezmoi apply for all of it?");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        code.Should().Be(SetupRun.Left);
    }

    [TestMethod]
    public async Task Prerequisites_all_here_say_nothing_and_ask_nothing()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect(c => c.Arguments is ["--version"], Results.Ok("1.0\n"));
        var host = new Host(mayAsk: false);

        (await new SetupRun(transport, host).PrerequisitesAsync(yes: false)).Should().BeTrue();
        host.Said.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Missing_prerequisites_are_shown_with_their_commands_then_asked_about_once()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.50.1\n"))
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"], Results.NotStarted());
        var host = new Host(answer: false);

        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: false);

        host.Said.Should().Contain($"             {Prerequisites.HomebrewInstaller}").And.Contain("             brew install chezmoi");
        host.Asked.Should().Equal("Install Homebrew and chezmoi now? Your Mac will ask for your password once.");
        transport.Calls.Should().NotContain(c => c.Interactive || c.OnOutputLine != null, "the answer was no: no installer ran");
        ready.Should().BeFalse("chezmoi isn't here");
        host.Said.Should().Contain("HermitCrab needs chezmoi before it can set this machine up.");
    }

    [TestMethod]
    public async Task What_was_installed_goes_on_the_path_commands_start_with()
    {
        var installed = false;
        var transport = new FakeTransport()
            .Expect(c => c.Interactive || c.OnOutputLine != null, _ => { installed = true; return Results.Ok(); })
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.50.1\n"))
            .Expect(c => c.Executable.StartsWith("/opt/homebrew/bin/", StringComparison.Ordinal), _ => installed ? Results.Ok("/opt/homebrew\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Ok())
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"], Results.NotStarted());
        var host = new Host(mayAsk: false);

        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: true);

        ready.Should().BeTrue();
        host.Path.Should().Be("/opt/homebrew/bin:/opt/homebrew/sbin:/usr/bin:/bin");
    }

    [TestMethod]
    public async Task An_empty_source_and_no_repo_named_is_no_repo_rather_than_set_up()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/Users/tester/.local/share/chezmoi\n"))
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect(c => c.Arguments is ["--version"], Results.Ok("1.0\n"));
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).RunAsync(new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.NoRepo);
        host.Said.Should().Contain(s => s.StartsWith("There's no spec repo at /Users/tester/.local/share/chezmoi", StringComparison.Ordinal));
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    /// <summary>chezmoi add copies the profile into the repo as it stands, token and all: --yes alone never does that.</summary>
    [TestMethod]
    public async Task Yes_never_starts_managing_a_shell_profile_and_says_what_to_add()
    {
        var (transport, workspace) = Machine();
        transport.WithFile("/Users/tester/.zshrc", "export TOKEN=secret\n")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));
        var mise = Item(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Mise });
        workspace = new Workspace(workspace.Context, [.. workspace.Items, mise], [], checker: new Checker([new Answering(i => i.Kind == ItemKind.Manual ? ItemState.Manual : ItemState.Ok)]));
        var host = new Host(mayAsk: false);

        await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        transport.Calls.Should().NotContain(c => c.Arguments.Contains("add"));
        host.Said.Should().Contain(s => s.StartsWith("  shell: chezmoi doesn't manage ~/.zshrc", StringComparison.Ordinal) && s.Contains("mise activate zsh"));
    }

    // ~/.zshrc was edited since chezmoi wrote it; ~/.gitconfig was here before chezmoi managed it.
    private const string Changed = "MM .zshrc\n M .gitconfig\n";

    /// <summary>The unattended path never replaces a file changed here: it names them and stops.</summary>
    [TestMethod]
    public async Task With_yes_files_changed_here_stop_the_setup_and_are_named()
    {
        var (transport, workspace) = Machine(status: Changed);
        var host = new Host(mayAsk: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        host.Said.Should().Contain("  ~/.zshrc: changed since chezmoi last wrote it.")
            .And.Contain("  ~/.gitconfig: here before chezmoi managed it; chezmoi would replace it without asking.")
            .And.Contain(s => s.StartsWith("Nothing was applied, so they're as they were.", StringComparison.Ordinal) && s.Contains("--overwrite-local-changes"));
    }

    [TestMethod]
    public async Task Without_a_terminal_files_changed_here_stop_the_setup_too()
    {
        var (transport, workspace) = Machine(status: Changed);

        var code = await new SetupRun(transport, new Host(mayAsk: false, terminal: false)).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    [TestMethod]
    public async Task Overwrite_local_changes_replaces_them_with_force()
    {
        var (transport, workspace) = Machine(status: Changed);

        var code = await new SetupRun(transport, new Host(mayAsk: false, terminal: false)).MachineAsync(workspace, new SetupOptions(Yes: true, OverwriteLocalChanges: true));

        code.Should().Be(SetupRun.Done);
        transport.Calls.Single(c => c.Arguments.Contains("apply")).Arguments.Should().ContainInOrder("--no-tty", "apply", "--force");
    }

    /// <summary>In a terminal, chezmoi asks about ~/.zshrc itself, but would replace ~/.gitconfig unasked, so HermitCrab
    /// asks about that one first; a no applies nothing.</summary>
    [TestMethod]
    public async Task In_a_terminal_a_file_chezmoi_wouldnt_ask_about_is_asked_about_first()
    {
        var (transport, workspace) = Machine(status: Changed);
        var host = new Host(answer: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        host.Asked.Should().ContainSingle().Which.Should().StartWith("Replace ~/.gitconfig with the repo's version?");
        host.Said.Should().Contain("  ~/.zshrc: changed since chezmoi last wrote it; chezmoi asks what to do with it.");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
        code.Should().Be(SetupRun.Left);
    }

    [TestMethod]
    public async Task In_a_terminal_a_file_chezmoi_asks_about_goes_to_a_plain_apply()
    {
        var (transport, workspace) = Machine(status: "MM .zshrc\n");
        var host = new Host(answer: true);

        await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions());

        host.Asked.Should().ContainSingle().Which.Should().StartWith("Run chezmoi apply for all of it?");
        transport.Calls.Single(c => c.Arguments.Contains("apply")).Arguments.Should().Equal("--source", "/repo", "apply");
    }

    /// <summary>What the install put on the PATH is in effect for detecting again and for the rest of the run.</summary>
    [TestMethod]
    public async Task On_windows_setup_finds_chezmoi_through_the_refreshed_path_and_keeps_it()
    {
        const string Links = @"C:\Users\tester\AppData\Local\Microsoft\WinGet\Links";
        var installed = false;
        var host = new Host(mayAsk: false) { Path = @"C:\Windows" };
        var transport = new FakeTransport
        {
            Target = new Engine.Transport.TargetInfo(Engine.Transport.TargetOs.Windows, "Windows Server 2025", "x64", "winbox", "tester",
                @"C:\Users\tester", Engine.Transport.SessionKind.Desktop, "Fake."),
        }
            .Expect(c => c.Interactive || c.OnOutputLine != null, _ => { installed = true; return Results.Ok(); })
            .Expect("winget", ["--version"], Results.Ok("v1.12.350\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.56.0.windows.1\n"))
            .Expect("chezmoi", ["--version"], _ => installed && host.Path!.Contains(Links) ? Results.Ok("chezmoi version v2.73.1\n") : Results.NotStarted())
            .Expect("powershell", [], Results.Ok($@"C:\Windows;{Links}" + "\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: true);

        ready.Should().BeTrue();
        host.Said.Should().NotContain(s => s.StartsWith("Failed:", StringComparison.Ordinal));
        host.Path.Should().Be($@"C:\Windows;{Links}");
    }

    private sealed class Judging(Func<CatalogItem, ItemResult> judge) : IBackend
    {
        public string Name => "judging";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(judge)]);
    }

    private static readonly OtherInstall HomebrewPython = new("Homebrew", "python@3.13 3.13.9", "brew uninstall python@3.13");

    /// <summary>Windows, not elevated, with Python's install manager not there, which waits on an administrator (#16's
    /// NeedsPerson), and the items given. <paramref name="others"/> are other installs of Python the check found.</summary>
    private static (FakeTransport Transport, Workspace Workspace) WaitingOnAnAdministrator(IReadOnlyList<OtherInstall> others, params CatalogItem[] items)
    {
        const string Script = ".chezmoiscripts/run_onchange_after_install-python-manager.ps1.tmpl";
        var transport = new FakeTransport
        {
            Target = new Engine.Transport.TargetInfo(Engine.Transport.TargetOs.Windows, "Windows Server 2025", "x64", "winbox", "tester",
                @"C:\Users\tester", Engine.Transport.SessionKind.Ssh, "Logged in over SSH.") { IsElevated = false },
        }
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(Script + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": { "C:/Users/tester/.chezmoiscripts/install-python-manager.ps1": {} }, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        var python = Item(new SpecItem("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Official, Version = "3.14", Os = [Engine.Transport.TargetOs.Windows] });
        var checker = new Checker([new Judging(i => i.Id == "python"
            ? new ItemResult(i, ItemState.Missing, "Not installed: pymanager isn't there.")
            {
                NeedsPerson = PersonNeeded.Administrator,
                Toolchain = new ToolchainFindings(ItemState.Missing, others),
            }
            : new ItemResult(i, i.Kind == ItemKind.Manual ? ItemState.Manual : ItemState.Missing, $"{i.Id} isn't there."))]);
        return (transport, new Workspace(Context(transport), [python, .. items], [], checker: checker));
    }

    /// <summary>The plan setup shows before it asks names the item, with what an administrator runs (#16's refusal).</summary>
    [TestMethod]
    public async Task The_plan_names_the_python_item_that_waits_on_an_administrator()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([]);
        var host = new Host(mayAsk: false, terminal: false);

        await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        host.Said.Should().Contain(s => s.StartsWith("  python: Can't fix: ", StringComparison.Ordinal) && s.Contains("As an administrator, run in PowerShell:"));
    }

    /// <summary>John's rule, 2026-12-01: what waits on a person doesn't fail setup, and the summary names it with what
    /// that person runs.</summary>
    [TestMethod]
    public async Task Left_with_only_a_manual_step_and_what_waits_on_an_administrator_exits_0_and_names_it_with_the_commands()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([], Item(new SpecItem("signin", ItemKind.Manual)));
        var host = new Host(mayAsk: false, terminal: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Done);
        host.Said.Should().Contain(s => s.StartsWith("  needs an administrator: python. Can't fix: ", StringComparison.Ordinal)
            && s.Contains("As an administrator, run in PowerShell:") && s.Contains("Then, as you: chezmoi"));
        host.Said.Should().NotContain(s => s.StartsWith("  left:", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task An_ordinary_missing_item_beside_it_still_exits_1()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([], Item(new SpecItem("caps", ItemKind.Setting) { Check = "true", Apply = ".chezmoiscripts/run_onchange_caps.sh" }));
        var host = new Host(mayAsk: false, terminal: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain(s => s.StartsWith("  left: caps is missing.", StringComparison.Ordinal));
    }

    /// <summary>The administrator's commands don't take Homebrew's Python away: removing it is a person's other job, which
    /// setup counts as left, so it still fails setup.</summary>
    [TestMethod]
    public async Task Waiting_on_an_administrator_but_also_drifted_by_another_install_still_exits_1()
    {
        var (transport, workspace) = WaitingOnAnAdministrator([HomebrewPython]);
        var host = new Host(mayAsk: false, terminal: false);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        code.Should().Be(SetupRun.Left);
        host.Said.Should().Contain(s => s.StartsWith("  left: python is missing.", StringComparison.Ordinal));
    }

    /// <summary>Found on the final Windows VM run: the MSI the apply ran added C:\Program Files\PyManager\ to the machine
    /// PATH, and setup's own check, still on the PATH from before the apply, called Python ok where a later status, in a
    /// new shell, saw drift. The check after the apply sees the PATH a new shell would.</summary>
    [TestMethod]
    public async Task The_check_after_the_apply_sees_the_path_the_apply_left()
    {
        const string PyManager = @"C:\Program Files\PyManager\";
        var applied = false;
        var host = new Host(mayAsk: false, terminal: false) { Path = @"C:\Windows" };
        var transport = new FakeTransport
        {
            Target = new Engine.Transport.TargetInfo(Engine.Transport.TargetOs.Windows, "Windows Server 2025", "x64", "winbox", "tester",
                @"C:\Users\tester", Engine.Transport.SessionKind.Desktop, "Fake."),
        }
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("apply"), _ => { applied = true; return Results.Ok(); })
            .Expect("powershell", [], _ => Results.Ok((applied ? $@"C:\Windows;{PyManager}" : @"C:\Windows") + "\n"));
        var python = Item(new SpecItem("python", ItemKind.Toolchain) { Runtime = "python", Via = ToolchainInstaller.Official, Version = "3.14" });
        var checker = new Checker([new Judging(i => host.Path!.Contains(PyManager)
            ? new ItemResult(i, ItemState.Drifted, "Also installed by the install manager's shim on PATH.")
            : new ItemResult(i, applied ? ItemState.Ok : ItemState.Missing, "Installed."))]);
        var workspace = new Workspace(Context(transport), [python], [], checker: checker);

        var code = await new SetupRun(transport, host).MachineAsync(workspace, new SetupOptions(Yes: true));

        host.Path.Should().Be($@"C:\Windows;{PyManager}");
        code.Should().Be(SetupRun.Left, "checked as a new shell sees it, python is drifted");
        workspace.Context.Fleet.LastResult("python")!.Value.State.Should().Be(ItemState.Drifted, "the fleet file records what the fresh check saw");
    }
}
