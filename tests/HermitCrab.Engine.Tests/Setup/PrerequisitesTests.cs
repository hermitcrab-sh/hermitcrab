using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>HermitCrab's own prerequisites, detected and installed through faked commands: nothing here runs an
/// installer.</summary>
[TestClass]
public sealed class PrerequisitesTests
{
    private static readonly TargetInfo Windows = new(
        TargetOs.Windows, "Windows Server 2025", "x64", "winbox", "tester", @"C:\Users\tester", SessionKind.Desktop, "Fake.")
    { TempDirectory = @"C:\Temp" };

    private static readonly TargetInfo Linux = new(
        TargetOs.Linux, "Debian 13", "x64", "linbox", "tester", "/home/tester", SessionKind.Ssh, "Fake.")
    { TempDirectory = "/tmp" };

    /// <summary>A Mac with nothing: no Homebrew, no Command Line Tools, no chezmoi. Running Homebrew's installer puts
    /// Homebrew and the tools there; brew install chezmoi puts chezmoi there.</summary>
    private static FakeTransport CleanMac()
    {
        bool brew = false, tools = false, chezmoi = false;
        return new FakeTransport()
            .Expect(c => c.Executable == "/bin/bash" && c.Arguments[^1].Contains("install.sh"), _ => { brew = tools = true; return Results.Ok(); })
            .Expect("sudo", ["-v"], Results.Ok())
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew" && c.Arguments.SequenceEqual(["install", "chezmoi"]), _ => { chezmoi = true; return Results.Ok(); })
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew" && c.Arguments[0] == "--version", _ => brew ? Results.Ok("Homebrew 4.6.0\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew" && c.Arguments[0] == "--prefix", _ => brew ? Results.Ok("/opt/homebrew\n") : Results.NotStarted())
            .Expect("xcode-select", ["-p"], _ => tools ? Results.Ok("/Library/Developer/CommandLineTools\n") : Results.Fail("xcode-select: error: unable to get active developer directory", 2))
            .Expect("git", ["--version"], _ => tools ? Results.Ok("git version 2.50.1 (Apple Git-155)\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/opt/homebrew/bin/chezmoi" && c.Arguments[0] == "--version", _ => chezmoi ? Results.Ok("chezmoi version v2.73.3\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Ok())   // installed by this user
            .Expect(c => c.Executable is "brew" or "chezmoi", Results.NotStarted())   // a new shell's PATH has neither
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"], Results.NotStarted());
    }

    [TestMethod]
    public async Task A_clean_mac_plans_homebrews_installer_then_chezmoi_through_brew_with_git_coming_with_the_tools()
    {
        var transport = CleanMac();

        var plan = await Prerequisites.DetectAsync(transport, transport.Target);

        plan.Items.Select(i => (i.Name, i.State)).Should().Equal(
            ("Homebrew", PrerequisiteState.Missing), ("git", PrerequisiteState.Missing), ("chezmoi", PrerequisiteState.Missing));
        plan.Items[0].Install.Select(c => c.Shown).Should().Equal("sudo -v", Prerequisites.HomebrewInstaller);
        plan.Items[1].Install.Should().BeEmpty("Homebrew's installer brings the Command Line Tools, and git with them");
        plan.Items[2].Install.Single().Shown.Should().Be("brew install chezmoi");
        plan.NeedsPassword.Should().BeTrue();
        plan.CanSetUp.Should().BeFalse();
    }

    /// <summary>Without the Command Line Tools, /usr/bin/git is Apple's stub, which opens an install dialog when run.</summary>
    [TestMethod]
    public async Task Without_the_command_line_tools_the_git_stub_is_never_run()
    {
        var transport = CleanMac();

        await Prerequisites.DetectAsync(transport, transport.Target);

        transport.Calls.Should().NotContain(c => c.Executable == "git");
    }

    /// <summary>sudo -v asks for the password with the terminal; the installers after it run with their output
    /// collected for the screen and the log, using that password.</summary>
    [TestMethod]
    public async Task Installing_runs_each_command_in_order_with_only_sudo_on_the_terminal_then_detects_again()
    {
        var transport = CleanMac();
        var plan = await Prerequisites.DetectAsync(transport, transport.Target);
        var progress = new Progress();

        var outcome = await Prerequisites.InstallAsync(transport, transport.Target, plan, "/usr/bin:/bin", progress);

        outcome.Failures.Should().BeEmpty();
        outcome.After.IsComplete.Should().BeTrue();
        // Bare `brew` is tried first and doesn't start: the installer doesn't put it on this process's PATH.
        var installs = transport.Calls.Where(c => c.Timeout == TimeSpan.FromMinutes(60) && c.Executable != "brew").ToList();
        installs.Select(c => (c.ToString(), c.Interactive)).Should().Equal(
            ("sudo -v", true), ($"/bin/bash -c {Prerequisites.HomebrewInstaller}", false), ("/opt/homebrew/bin/brew install chezmoi", false));
        installs[1].Environment.Should().Contain("NONINTERACTIVE", "1", "the plan was confirmed once; the installer uses sudo -v's password");
        installs.Skip(1).Should().OnlyContain(c => c.OnOutputLine != null);
        transport.Calls.Where(c => !c.Interactive && c.OnOutputLine == null).Should().OnlyContain(
            c => c.Arguments.Contains("--version") || c.Arguments.Contains("--prefix") || c.Arguments.Contains("-p") || c.Arguments.Contains("-s")
                || c.Arguments.Any(a => a.StartsWith("test -w", StringComparison.Ordinal)),
            "nothing but a probe (a version, a prefix, write access, path_helper's PATH) runs without the terminal or the progress");
        progress.Said.Should().Equal("start Homebrew: sudo -v", $"start Homebrew: {Prerequisites.HomebrewInstaller}", "ended Homebrew",
            "start chezmoi: brew install chezmoi", "ended chezmoi");
    }

    /// <summary>A collected installer's first lines are a banner; its last say why it stopped.</summary>
    [TestMethod]
    public async Task A_collected_installer_that_fails_is_named_with_its_last_line_and_its_lines_reach_the_progress()
    {
        var transport = new FakeTransport()
            .Expect("sudo", ["-v"], Results.Ok())
            .Expect(c => c.Executable == "/bin/bash", Results.Fail("", 1, "==> Checking for `sudo` access\n==> Downloading Command Line Tools\nFailed during: /usr/bin/sudo /usr/sbin/softwareupdate -i\n"))
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"] or ["-p"] or ["-s"], Results.NotStarted());
        var plan = await Prerequisites.DetectAsync(transport, transport.Target);
        var progress = new Progress();

        var outcome = await Prerequisites.InstallAsync(transport, transport.Target, plan, "/usr/bin", progress);

        outcome.Failures.Should().Contain($"Homebrew: `{Prerequisites.HomebrewInstaller}` failed: Failed during: /usr/bin/sudo /usr/sbin/softwareupdate -i");
        progress.Said.Should().Contain("==> Downloading Command Line Tools").And.Contain(s => s.StartsWith("ended Homebrew: Homebrew: `", StringComparison.Ordinal));
    }

    private sealed class Progress : IInstallProgress
    {
        public List<string> Said { get; } = [];

        public void Starting(Prerequisite item, InstallCommand command) => Said.Add($"start {item.Name}: {command.Shown}");

        public void Output(string line) => Said.Add(line);

        public void Ended(Prerequisite item, string? failure) => Said.Add(failure is null ? $"ended {item.Name}" : $"ended {item.Name}: {failure}");
    }

    /// <summary>Homebrew's installer doesn't put brew on this process's PATH, so chezmoi, and the scripts it runs, wouldn't
    /// find it; the prefix shellenv adds goes first.</summary>
    [TestMethod]
    public async Task After_installing_homebrews_prefix_goes_on_the_path()
    {
        var transport = CleanMac();
        var plan = await Prerequisites.DetectAsync(transport, transport.Target);

        var outcome = await Prerequisites.InstallAsync(transport, transport.Target, plan, "/usr/bin:/bin");

        outcome.Path.Should().Be("/opt/homebrew/bin:/opt/homebrew/sbin:/usr/bin:/bin");
    }

    [TestMethod]
    public async Task A_path_that_already_has_the_prefix_is_left_alone()
    {
        var transport = CleanMac();
        var plan = await Prerequisites.DetectAsync(transport, transport.Target);

        var outcome = await Prerequisites.InstallAsync(transport, transport.Target, plan, "/opt/homebrew/bin:/opt/homebrew/sbin:/usr/bin");

        outcome.Path.Should().BeNull();
    }

    [TestMethod]
    public async Task A_failed_install_says_which_command_and_stops_that_prerequisite_and_what_installs_through_it()
    {
        var transport = new FakeTransport()
            .Expect("sudo", ["-v"], Results.Fail("Sorry, try again.\nsudo: 3 incorrect password attempts", 1))
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"] or ["-p"], Results.NotStarted());
        var plan = await Prerequisites.DetectAsync(transport, transport.Target);

        var outcome = await Prerequisites.InstallAsync(transport, transport.Target, plan, "/usr/bin");

        outcome.Failures.Should().Contain(f => f.StartsWith("Homebrew: `sudo -v`", StringComparison.Ordinal) && f.Contains("Sorry, try again."));
        transport.Calls.Should().NotContain(c => c.Executable == "/bin/bash", "the installer isn't run once sudo has failed");
        outcome.Failures.Should().Contain("chezmoi: it installs through Homebrew, which didn't install.");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("chezmoi"), "there's no brew to run it");
    }

    [TestMethod]
    public async Task Nothing_missing_plans_nothing()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect(c => c.Arguments is ["--version"], c => Results.Ok($"{c.Executable} 1.0\n"));

        var plan = await Prerequisites.DetectAsync(transport, transport.Target);

        plan.IsComplete.Should().BeTrue();
        plan.ToInstall.Should().BeEmpty();
        plan.Items.Select(i => i.Detail).Should().Equal("brew 1.0", "git 1.0", "chezmoi 1.0");
    }

    [TestMethod]
    public async Task Windows_installs_git_and_chezmoi_through_winget_with_its_ids()
    {
        var installed = new HashSet<string>();
        var transport = new FakeTransport { Target = Windows }
            .Expect(c => c.Executable == "winget" && c.Arguments[0] == "install", c => { installed.Add(c.Arguments[2]); return Results.Ok(); })
            .Expect("winget", ["--version"], Results.Ok("v1.12.350\n"))
            .Expect("git", ["--version"], _ => installed.Contains("Git.Git") ? Results.Ok("git version 2.56.0.windows.1\n") : Results.NotStarted())
            .Expect("chezmoi", ["--version"], _ => installed.Contains("twpayne.chezmoi") ? Results.Ok("chezmoi version v2.73.1\n") : Results.NotStarted())
            .Expect("powershell", [], Results.Ok(@"C:\Windows;C:\Program Files\Git\cmd;C:\Users\tester\AppData\Local\Microsoft\WinGet\Links" + "\n"));
        var plan = await Prerequisites.DetectAsync(transport, Windows);

        var outcome = await Prerequisites.InstallAsync(transport, Windows, plan, @"C:\Windows");

        plan.Items.Select(i => (i.Name, i.State)).Should().Equal(
            ("WinGet", PrerequisiteState.Present), ("git", PrerequisiteState.Missing), ("chezmoi", PrerequisiteState.Missing));
        var installs = transport.Calls.Where(c => c.Executable == "winget" && c.Arguments[0] == "install").ToList();
        installs.Select(c => c.ToString()).Should().Equal(
            "winget install --id Git.Git -e --source winget --accept-package-agreements --accept-source-agreements",
            "winget install --id twpayne.chezmoi -e --source winget --accept-package-agreements --accept-source-agreements");
        installs.Should().OnlyContain(c => !c.Interactive, "WinGet asks nothing in the terminal: Windows asks to allow it in a window of its own");
        outcome.After.IsComplete.Should().BeTrue();
        outcome.Path.Should().Be(@"C:\Windows;C:\Program Files\Git\cmd;C:\Users\tester\AppData\Local\Microsoft\WinGet\Links",
            "installers write PATH to the registry, which this process never sees");
    }

    /// <summary>Windows Server has no WinGet. HermitCrab can't install it, so it says how, and installs nothing.</summary>
    [TestMethod]
    public async Task Without_winget_nothing_is_installed_and_the_plan_says_how_to_get_it()
    {
        var transport = new FakeTransport { Target = Windows }.Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var plan = await Prerequisites.DetectAsync(transport, Windows);

        plan.Items.Should().OnlyContain(i => i.State == PrerequisiteState.CantInstall);
        plan.Items[0].Detail.Should().Contain("Repair-WinGetPackageManager").And.Contain("https://learn.microsoft.com/windows/package-manager/winget/");
        plan.ToInstall.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Linux_installs_chezmoi_with_its_own_installer_into_local_bin_and_git_with_sudo_through_apt()
    {
        var transport = new FakeTransport { Target = Linux }
            .WithFile("/etc/os-release", "PRETTY_NAME=\"Debian GNU/Linux 13\"\nID=debian\n")
            .Expect("curl", ["--version"], Results.Ok("curl 8.14.1\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var plan = await Prerequisites.DetectAsync(transport, Linux);

        plan.Items.Select(i => i.Install.Single().Shown).Should().Equal(
            "sudo sh -c 'apt-get update && apt-get install -y git'",
            "sh -c \"$(curl -fsLS get.chezmoi.io)\" -- -b \"$HOME/.local/bin\"");
        plan.Items[0].NeedsPassword.Should().BeTrue();
        plan.Items[1].NeedsPassword.Should().BeFalse();
    }

    [TestMethod]
    public void As_root_git_installs_without_sudo_and_an_unknown_distro_is_explained()
    {
        Prerequisites.DistroGit("ID=fedora\n", root: true).Install.Single().Shown.Should().Be("dnf install -y git");
        Prerequisites.DistroGit("ID=pop\nID_LIKE=\"ubuntu debian\"\n", root: false).Install.Single().Shown.Should().Contain("apt-get install -y git");

        var unknown = Prerequisites.DistroGit("ID=gentoo\n", root: false);
        unknown.State.Should().Be(PrerequisiteState.CantInstall);
        unknown.Detail.Should().Contain("gentoo");
    }

    [TestMethod]
    public async Task Linux_without_curl_or_wget_cant_fetch_chezmois_installer()
    {
        var transport = new FakeTransport { Target = Linux }
            .Expect("git", ["--version"], Results.Ok("git version 2.47.2\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var plan = await Prerequisites.DetectAsync(transport, Linux);

        plan.Items.Single(i => i.Name == "chezmoi").State.Should().Be(PrerequisiteState.CantInstall);
    }

    /// <summary>On a fresh Windows Server, WinGet puts chezmoi in its Links folder and adds that to the PATH in the
    /// registry; the PATH this process started with doesn't have it. Found by the tester on two VMs (PR #17).</summary>
    [TestMethod]
    public async Task On_windows_what_was_installed_is_found_through_the_refreshed_path()
    {
        const string Links = @"C:\Users\tester\AppData\Local\Microsoft\WinGet\Links";
        var path = @"C:\Windows";
        var installed = false;
        var transport = new FakeTransport { Target = Windows }
            .Expect(c => c.Executable == "winget" && c.Arguments[0] == "install", _ => { installed = true; return Results.Ok(); })
            .Expect("winget", ["--version"], Results.Ok("v1.12.350\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.56.0.windows.1\n"))
            // As Windows looks a bare name up: through this process's PATH.
            .Expect("chezmoi", ["--version"], _ => installed && path.Contains(Links) ? Results.Ok("chezmoi version v2.73.1\n") : Results.NotStarted())
            .Expect("powershell", [], Results.Ok($@"C:\Windows;%LOCALAPPDATA%-expanded;{Links}" + "\n"))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());
        var plan = await Prerequisites.DetectAsync(transport, Windows);

        var outcome = await Prerequisites.InstallAsync(transport, Windows, plan, path, usePath: p => path = p);

        outcome.Failures.Should().BeEmpty();
        outcome.After.IsComplete.Should().BeTrue();
        path.Should().Contain(Links);
    }

    [TestMethod]
    public void The_registry_path_comes_first_and_this_processs_own_entries_stay()
    {
        var transport = new FakeTransport { Target = Windows }.Expect("powershell", [], Results.Ok(@"C:\Windows;C:\Links" + "\n"));

        Prerequisites.PathAsync(transport, Windows, @"C:\Windows;C:\dotnet", CancellationToken.None).Result
            .Should().Be(@"C:\Windows;C:\Links;C:\dotnet");
        transport.Calls.Single().Arguments[^1].Should().StartWith("[Environment]::ExpandEnvironmentVariables(", "the registry's PATH holds %LOCALAPPDATA% unexpanded");
    }

    /// <summary>brew --version works for anyone; installing needs write access. Found by the tester: Homebrew said ok, then
    /// brew install chezmoi failed with "/opt/homebrew/Cellar is not writable" (PR #17).</summary>
    [TestMethod]
    public async Task A_homebrew_this_user_cant_write_to_isnt_ok_and_nothing_is_planned_through_it()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect("git", ["--version"], Results.Ok("git version 2.50.1\n"))
            .Expect("brew", ["--version"], Results.Ok("Homebrew 4.6.0\n"))
            .Expect("brew", ["--prefix"], Results.Ok("/opt/homebrew\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Fail("", 1))
            .Expect(c => c.Arguments is ["--version"], Results.NotStarted());

        var plan = await Prerequisites.DetectAsync(transport, transport.Target);

        plan.Items.Select(i => (i.Name, i.State)).Should().Equal(
            ("Homebrew", PrerequisiteState.CantInstall), ("git", PrerequisiteState.Present), ("chezmoi", PrerequisiteState.CantInstall));
        plan.Items[0].Detail.Should().Contain("tester can't write to it").And.Contain("sudo chown -R tester /opt/homebrew");
        plan.ToInstall.Should().BeEmpty();
        transport.Calls.Single(c => c.Executable == "/bin/sh").Arguments.Should().EndWith(["sh", "/opt/homebrew"]);
    }

    [TestMethod]
    public async Task A_homebrew_this_user_can_write_to_is_ok()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["-p"], Results.Ok("/Library/Developer/CommandLineTools\n"))
            .Expect("brew", ["--prefix"], Results.Ok("/opt/homebrew\n"))
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Ok())
            .Expect(c => c.Arguments is ["--version"], c => Results.Ok($"{c.Executable} 1.0\n"));

        var plan = await Prerequisites.DetectAsync(transport, transport.Target);

        plan.IsComplete.Should().BeTrue();
    }

    /// <summary>A .pkg adds its folder through /etc/paths.d, which a new login shell's path_helper puts on PATH.</summary>
    [TestMethod]
    public void On_macos_the_folders_path_helper_gives_a_new_shell_go_at_the_end()
    {
        var transport = new FakeTransport().Expect("/usr/libexec/path_helper", ["-s"], Results.Ok(
            "PATH=\"/usr/local/bin:/usr/bin:/bin:/usr/local/share/dotnet:/usr/bin:/bin\"; export PATH;\nMANPATH=\"/usr/share/man\"; export MANPATH;\n"));

        Prerequisites.PathAsync(transport, transport.Target, "/usr/bin:/bin", CancellationToken.None).Result
            .Should().Be("/usr/bin:/bin:/usr/local/bin:/usr/local/share/dotnet");
    }
}
