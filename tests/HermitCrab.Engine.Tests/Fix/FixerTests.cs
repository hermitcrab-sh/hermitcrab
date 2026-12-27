using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Fix;

[TestClass]
public sealed class FixerTests
{
    // The recorded state dump's home directory is /home/tester, so the fake target lives there too.
    private static FakeTransport Target() => WithTarget(new FakeTransport());

    private static FakeTransport WithTarget(FakeTransport transport)
    {
        transport.Target = transport.Target with { HomeDirectory = "/home/tester" };
        return transport;
    }

    /// <summary>chezmoi is called as `chezmoi --source DIR --no-tty VERB …`; match on the verb.</summary>
    private static bool Chezmoi(CommandRequest c, params string[] verb) =>
        c.Arguments.Count >= 3 + verb.Length && c.Arguments.Skip(3).Take(verb.Length).SequenceEqual(verb);

    private static FakeTransport WithScripts(FakeTransport transport) => transport
        .Expect(c => Chezmoi(c, "managed"), Results.Ok(Fixture.Read("chezmoi/managed-scripts-source.txt")))
        .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok(Fixture.Read("chezmoi/state-dump-scripts.json")))
        .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh", "#!/bin/sh\nbrew bundle --file=Brewfile --no-upgrade\n")
        .WithFile("/repo/.chezmoiscripts/run_onchange_caps-to-escape.sh", "#!/bin/sh\nhidutil property --set '…'\n")
        .WithFile("/repo/.chezmoiscripts/run_once_setup.sh", "#!/bin/sh\necho setup\n");

    private static ItemResult Result(SpecItem item, ItemState state, NativeEntry? native = null) =>
        new(Item(item, native), state, "");

    private static readonly SpecItem Caps = new("caps-to-escape", ItemKind.Setting)
    {
        Check = "true",
        Apply = ".chezmoiscripts/run_onchange_caps-to-escape.sh",
    };

    [TestMethod]
    public void A_failed_check_is_unanswered_and_nothing_status_calls_right_or_a_fix_can_plan_is()
    {
        var results = Enum.GetValues<ItemState>()
            .Select(state => new ItemResult(Item(new SpecItem(state.Key(), ItemKind.Package) { Backend = PackageBackend.Winget }), state, $"{state.Label()}."))
            .Append(new ItemResult(Item(new SpecItem("python", ItemKind.Toolchain)), ItemState.CheckFailed, "WinGet couldn't run.")
            {
                NeedsPerson = PersonNeeded.Administrator,
            })
            .ToList();

        var unanswered = Fixer.Unanswered(results);

        unanswered.Select(r => r.Id).Should().Equal("check-failed", "python");
        unanswered.Should().OnlyContain(r => r.State.IsProblem(), "status exits 1 for each of them");
        results.Except(unanswered).Should().OnlyContain(r => !r.State.IsProblem() || r.State.IsFixable(),
            "the rest status calls right, or the fix plan takes them");
        Fixer.Unanswered([Result(Caps, ItemState.Ok), Result(Caps, ItemState.CantCheckHere), Result(Caps, ItemState.Manual)])
            .Should().BeEmpty("a repo that needs nothing here is still nothing to fix");
    }

    // A dotfile chezmoi manages is planned; one it doesn't is refused. Neither needs a chezmoi call to plan.
    private static readonly ItemResult Zshrc =
        Result(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, ItemState.Drifted, new NativeEntry(".zshrc"));

    private static readonly ItemResult Unmanaged = Result(new SpecItem(".vimrc", ItemKind.Dotfile) { Path = "~/.vimrc" }, ItemState.Missing);

    [TestMethod]
    public async Task A_refused_item_fails_the_fix_even_when_the_rest_was_fixed_or_only_previewed()
    {
        var plan = await new Fixer().PlanAsync([Zshrc, Unmanaged], Context(Target()));

        plan.Actions.Should().ContainSingle();
        plan.Refused.Select(r => r.Id).Should().Equal(".vimrc");
        Fixer.ExitCode(plan, [], succeeded: true).Should().Be(1, "an apply that fixed .zshrc still left .vimrc wrong, and so would a dry run");
        Fixer.ExitCode(plan, [], succeeded: false).Should().Be(1);
    }

    [TestMethod]
    public async Task Everything_refused_fails_the_fix()
    {
        var plan = await new Fixer().PlanAsync([Unmanaged], Context(Target()));

        plan.IsEmpty.Should().BeTrue();
        Fixer.ExitCode(plan, [], succeeded: true).Should().Be(1, "nothing to apply isn't nothing wrong");
    }

    [TestMethod]
    public async Task A_fix_with_nothing_refused_or_unanswered_passes_when_it_succeeded()
    {
        var plan = await new Fixer().PlanAsync([Zshrc, Result(Caps, ItemState.Ok), Result(Caps, ItemState.CantCheckHere), Result(Caps, ItemState.Manual)],
            Context(Target()));
        var unanswered = Fixer.Unanswered([Zshrc, Result(Caps, ItemState.Ok), Result(Caps, ItemState.CantCheckHere), Result(Caps, ItemState.Manual)]);

        plan.Refused.Should().BeEmpty("ok, another machine's and manual items aren't refusals");
        Fixer.ExitCode(plan, unanswered, succeeded: true).Should().Be(0, "a dry run or an apply after which .zshrc checks ok");
        Fixer.ExitCode(plan, unanswered, succeeded: false).Should().Be(1, "an apply that failed, or a declined one");
        Fixer.ExitCode(new FixPlan([], []), [], succeeded: true).Should().Be(0, "nothing to fix");
        Fixer.ExitCode(plan, [Result(Caps, ItemState.CheckFailed)], succeeded: true).Should().Be(1, "a check that gave no answer");
    }

    [TestMethod]
    [DataRow(".chezmoiscripts/run_onchange_after_install-packages.sh.tmpl", ".chezmoiscripts/install-packages.sh", ScriptRun.OnChange)]
    [DataRow(".chezmoiscripts/run_once_before_setup.sh", ".chezmoiscripts/setup.sh", ScriptRun.Once)]
    [DataRow("run_bootstrap.ps1", "bootstrap.ps1", ScriptRun.Always)]
    [DataRow("private_dot_config/exact_tools/run_onchange_x.sh", ".config/tools/x.sh", ScriptRun.OnChange)]
    public void A_scripts_source_path_gives_its_target_name_and_run_kind(string source, string target, ScriptRun run)
    {
        ChezmoiScript.FromSourcePath(source).Should().Be(new ChezmoiScript(source, target, run));
    }

    [TestMethod]
    public void Every_recorded_script_maps_to_the_target_name_chezmoi_listed()
    {
        var fromSource = Fixture.Read("chezmoi/managed-scripts-source.txt")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => ChezmoiScript.FromSourcePath(p)!.TargetName);

        fromSource.Should().BeEquivalentTo(Fixture.Read("chezmoi/managed-scripts-target.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        ChezmoiScript.FromSourcePath("dot_zshrc").Should().BeNull("only run_ files are scripts");
    }

    [TestMethod]
    public void Clearing_picks_the_bucket_that_actually_tracks_each_kind_of_script()
    {
        var state = ChezmoiState.Parse(Fixture.Read("chezmoi/state-dump-scripts.json"))!;

        state.ToClear(ChezmoiScript.FromSourcePath(".chezmoiscripts/run_onchange_install-packages.sh")!)
            .Should().Equal(("entryState", "/home/tester/.chezmoiscripts/install-packages.sh"));
        state.ToClear(ChezmoiScript.FromSourcePath(".chezmoiscripts/run_once_setup.sh")!)
            .Should().ContainSingle().Which.Bucket.Should().Be("scriptState");
        state.ToClear(ChezmoiScript.FromSourcePath("run_always.sh")!).Should().BeEmpty();
        ChezmoiState.Parse("not json").Should().BeNull();
    }

    [TestMethod]
    public async Task A_dotfile_is_fixed_by_applying_just_that_file()
    {
        var transport = Target();
        var zshrc = Result(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, ItemState.Drifted, new NativeEntry(".zshrc"));

        var plan = await new Fixer().PlanAsync([zshrc], Context(transport));

        plan.Refused.Should().BeEmpty();
        var action = plan.Actions.Should().ContainSingle().Which;
        action.Target.Should().Be("/home/tester/.zshrc");
        action.ClearState.Should().BeEmpty();
        action.Description.Should().Be("Overwrite ~/.zshrc with the source version, replacing the edits made on disk");
        transport.Calls.Should().BeEmpty("a dotfile needs no script lookup");

        var missing = await new Fixer().PlanAsync([zshrc with { State = ItemState.Missing }], Context(transport));
        missing.Actions.Single().Description.Should().Be("Create ~/.zshrc from the source");
    }

    [TestMethod]
    public async Task A_setting_reruns_the_script_its_apply_names_after_clearing_its_entry_state()
    {
        var plan = await new Fixer().PlanAsync([Result(Caps, ItemState.Drifted)], Context(WithScripts(Target())));

        var action = plan.Actions.Should().ContainSingle().Which;
        action.Description.Should().Be("Re-run .chezmoiscripts/run_onchange_caps-to-escape.sh");
        action.Target.Should().Be("/home/tester/.chezmoiscripts/caps-to-escape.sh");
        action.ClearState.Should().Equal(("entryState", "/home/tester/.chezmoiscripts/caps-to-escape.sh"));
    }

    [TestMethod]
    public async Task Packages_share_one_rerun_of_the_script_that_runs_their_package_manager()
    {
        var git = Result(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, ItemState.Missing, new NativeEntry("git"));
        var jq = Result(new SpecItem("jq", ItemKind.Package) { Backend = PackageBackend.Brew }, ItemState.Missing, new NativeEntry("jq"));

        var plan = await new Fixer().PlanAsync([git, jq], Context(WithScripts(Target())));

        var action = plan.Actions.Should().ContainSingle("both packages are installed by the same script").Which;
        action.Description.Should().Be("Re-run .chezmoiscripts/run_onchange_install-packages.sh");
        action.Items.Select(i => i.Id).Should().Equal("git", "jq");
        action.ClearState.Should().Equal(("entryState", "/home/tester/.chezmoiscripts/install-packages.sh"));
    }

    [TestMethod]
    public async Task What_it_cant_fix_is_refused_with_the_reason_never_guessed()
    {
        var winget = Result(new SpecItem("Git.Git", ItemKind.Package) { Backend = PackageBackend.Winget }, ItemState.Missing, new NativeEntry("Git.Git"));
        var noApply = Result(Caps with { Id = "dock", Apply = null }, ItemState.Drifted);
        var wrongApply = Result(Caps with { Id = "keys", Apply = "scripts/macos/keys.sh" }, ItemState.Drifted);
        var manual = Result(new SpecItem("signin", ItemKind.Manual), ItemState.Manual);
        var ok = Result(Caps with { Id = "fine" }, ItemState.Ok);

        var plan = await new Fixer().PlanAsync([winget, noApply, wrongApply, manual, ok], Context(WithScripts(Target())));

        plan.Actions.Should().BeEmpty();
        plan.Refused.ToDictionary(r => r.Id, r => r.Summary).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["Git.Git"] = "Can't fix: No chezmoi script in the source repo runs `winget configure`, so nothing can install it. Add a run_onchange_ script that does.",
            ["dock"] = "Can't fix: It has no `apply` script in hermitcrab.yaml.",
            ["keys"] = "Can't fix: Its `apply` names scripts/macos/keys.sh, which isn't a chezmoi script in the source repo. Name the script's source path, such as .chezmoiscripts/run_onchange_keys.sh.",
        }, "manual and ok items aren't fixable, so they're neither planned nor refused");
    }

    [TestMethod]
    public async Task Apply_clears_each_scripts_state_then_runs_one_apply_over_every_target()
    {
        var transport = WithScripts(Target())
            .Expect(c => Chezmoi(c, "state", "delete"), Results.Ok())
            .Expect(c => Chezmoi(c, "apply"), Results.Ok("installed git\n"));
        var git = Result(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, ItemState.Missing, new NativeEntry("git"));
        var zshrc = Result(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, ItemState.Drifted, new NativeEntry(".zshrc"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([zshrc, git], Context(transport));

        var outcome = await fixer.ApplyAsync(plan, Context(transport));

        outcome.Should().Be(new FixOutcome(true, "chezmoi apply finished.", "installed git"));
        var changes = transport.Calls.Where(c => Chezmoi(c, "state", "delete") || Chezmoi(c, "apply")).Select(c => c.Arguments.Skip(3)).ToList();
        changes.Should().HaveCount(2);
        changes[0].Should().Equal("state", "delete", "--bucket=entryState", "--key=/home/tester/.chezmoiscripts/install-packages.sh");
        changes[1].Should().Equal("apply", "--force", "/home/tester/.zshrc", "/home/tester/.chezmoiscripts/install-packages.sh");
        transport.Calls.Single(c => Chezmoi(c, "apply")).Timeout.Should().Be(Fixer.ApplyTimeout);
    }

    [TestMethod]
    public async Task A_failed_state_clear_stops_before_anything_is_applied()
    {
        var transport = WithScripts(Target()).Expect(c => Chezmoi(c, "state", "delete"), Results.Fail("chezmoi: timeout obtaining persistent state lock"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([Result(Caps, ItemState.Drifted)], Context(transport));

        var outcome = await fixer.ApplyAsync(plan, Context(transport));

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().Be("Couldn't clear chezmoi's record of a script (entryState): chezmoi: timeout obtaining persistent state lock");
        transport.Calls.Should().NotContain(c => Chezmoi(c, "apply"));
    }

    [TestMethod]
    public async Task Preview_dry_runs_only_the_dotfiles_and_never_touches_script_state()
    {
        var transport = WithScripts(Target()).Expect(c => Chezmoi(c, "apply"), Results.Ok(Fixture.Read("chezmoi/diff-zshrc.txt")));
        var zshrc = Result(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, ItemState.Drifted, new NativeEntry(".zshrc"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([zshrc, Result(Caps, ItemState.Drifted)], Context(transport));

        var preview = await fixer.PreviewAsync(plan, Context(transport));

        preview.Should().Contain("+export EDITOR=vim");
        transport.Calls.Single(c => Chezmoi(c, "apply")).Arguments.Skip(3).Should().Equal("apply", "--dry-run", "--verbose", "--force", "/home/tester/.zshrc");
        transport.Calls.Should().NotContain(c => Chezmoi(c, "state", "delete"));
    }

    /// <summary>Pane [5] shows these to be typed: a path with an apostrophe has to survive the target's own shell.</summary>
    [TestMethod]
    public void A_fixs_commands_are_quoted_for_the_targets_shell()
    {
        FixAction Action(string target) => new("Re-run it", target, [("entryState", target)], []);

        var mac = Target();
        Fixer.Commands(Action("/home/o'neil/.chezmoiscripts/install.sh"), Context(mac)).Should().Equal(
            "chezmoi --source /repo --no-tty state delete --bucket=entryState '--key=/home/o'\\''neil/.chezmoiscripts/install.sh'",
            "chezmoi --source /repo --no-tty apply --force '/home/o'\\''neil/.chezmoiscripts/install.sh'");

        var windows = Target();
        windows.Target = windows.Target with { Os = TargetOs.Windows };
        Fixer.Commands(Action(@"C:\Users\o'neil\.chezmoiscripts\install.ps1"), Context(windows)).Should().Equal(
            @"chezmoi --source /repo --no-tty state delete --bucket=entryState '--key=C:\Users\o''neil\.chezmoiscripts\install.ps1'",
            @"chezmoi --source /repo --no-tty apply --force 'C:\Users\o''neil\.chezmoiscripts\install.ps1'");
        Fixer.Commands(Action(@"C:\Users\t\.chezmoiscripts\install.ps1"), Context(windows))[1].Should().Be(
            @"chezmoi --source /repo --no-tty apply --force C:\Users\t\.chezmoiscripts\install.ps1", "a plain path isn't quoted");
    }

    private static FakeTransport WithMiseScripts(FakeTransport transport) => transport
        .Expect(c => Chezmoi(c, "managed"), Results.Ok(
            ".chezmoiscripts/run_onchange_after_install-mise-tools.ps1.tmpl\n.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl\n"))
        .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{\"entryState\":{\"/home/tester/.chezmoiscripts/install-mise-tools.sh\":{}}}"))
        .WithFile("/repo/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl", RepoSetup.MiseScript)
        .WithFile("/repo/.chezmoiscripts/run_onchange_after_install-mise-tools.ps1.tmpl", RepoSetup.MiseWindowsScript);

    private static ItemResult MiseTool(string id, ItemState state) =>
        Result(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Mise }, state, new NativeEntry(id));

    /// <summary>mise installs what the config on disk lists, so a fix writes the repo's config and reruns this OS's script.</summary>
    [TestMethod]
    public async Task A_mise_tool_is_fixed_by_its_config_and_this_oss_install_script()
    {
        var plan = await new Fixer().PlanAsync([MiseTool("node", ItemState.Missing), MiseTool("go", ItemState.Drifted)], Context(WithMiseScripts(Target())));

        plan.Refused.Should().BeEmpty();
        plan.Actions.Select(a => (a.Description, a.Target)).Should().Equal(
            ("Re-run .chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl", "/home/tester/.chezmoiscripts/install-mise-tools.sh"),
            ("Write ~/.config/mise/config.toml from the source where it differs, replacing any edits made on disk", "/home/tester/.config/mise/config.toml"));
        plan.Actions[0].ClearState.Should().Equal(("entryState", "/home/tester/.chezmoiscripts/install-mise-tools.sh"));
        plan.Actions.Should().OnlyContain(a => a.Items.Select(i => i.Id).SequenceEqual(new[] { "node", "go" }));

        var windows = WithMiseScripts(Target())
            .WithFile(@"/repo\.chezmoiscripts\run_onchange_after_install-mise-tools.sh.tmpl", RepoSetup.MiseScript)
            .WithFile(@"/repo\.chezmoiscripts\run_onchange_after_install-mise-tools.ps1.tmpl", RepoSetup.MiseWindowsScript);
        windows.Target = windows.Target with { Os = TargetOs.Windows };   // which reads the scripts at Windows paths
        var onWindows = await new Fixer().PlanAsync([MiseTool("node", ItemState.Missing)], Context(windows));
        onWindows.Actions[0].Description.Should().Be("Re-run .chezmoiscripts/run_onchange_after_install-mise-tools.ps1.tmpl");
    }

    [TestMethod]
    public async Task A_mise_tool_with_no_script_running_mise_install_is_refused()
    {
        var plan = await new Fixer().PlanAsync([MiseTool("node", ItemState.Missing)], Context(WithScripts(Target())));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Single().Summary.Should().Be(
            "Can't fix: No chezmoi script in the source repo runs `mise install`, so nothing can install it. Add a run_onchange_ script that does.");
    }

    [TestMethod]
    public async Task Preview_shows_what_writing_mises_config_would_change()
    {
        var transport = WithMiseScripts(Target()).Expect(c => Chezmoi(c, "apply"), Results.Ok("diff\n"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([MiseTool("node", ItemState.Missing)], Context(transport));

        await fixer.PreviewAsync(plan, Context(transport));

        transport.Calls.Single(c => Chezmoi(c, "apply")).Arguments.Skip(3).Should().Equal(
            "apply", "--dry-run", "--verbose", "--force", "/home/tester/.config/mise/config.toml");
    }
}
