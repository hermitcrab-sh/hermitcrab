using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Ui.Tests;

/// <summary>Settings probes installation without asking 1Password for vault access.</summary>
[TestClass]
public sealed class OnePasswordSettingsTests
{
    private static readonly IReadOnlyList<BackendStatus> Backends =
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, "4.4.2", "/opt/homebrew/bin/brew"),
        new("winget", false, null, "not used on macOS"),
        new("mise", true, "2026.12.0", "/opt/homebrew/bin/mise"),
    ];

    private static readonly OnePasswordInstall Both = new(true, true, "2.32.0");

    private sealed class Rig
    {
        public required StatusRig.Rig Machine { get; init; }

        public SettingsViewModel Settings { get; set; } = null!;

        public int Looks { get; set; }

        public SettingRow? Row => Settings.Rows.SingleOrDefault(r => r.Label == SettingsViewModel.OnePasswordLabel);

        public void SelectRow() => Settings.Selected = Row!;
    }

    private static async Task<Rig> Build(OnePasswordInstall? found = null, string? unsupported = null,
        Func<StatusRig.Rig, Func<CancellationToken, Task<OnePasswordInstall>>>? find = null, bool withRow = true, bool openSettings = true)
    {
        var machine = StatusRig.Build();
        await machine.Status.CheckAsync();
        var rig = new Rig { Machine = machine };
        rig.Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", machine.Status, _ => Task.FromResult(Backends))
        {
            FindOnePassword = !withRow ? null : find?.Invoke(machine) ?? (_ =>
            {
                rig.Looks++;
                return Task.FromResult(found ?? Both);
            }),
            OnePasswordUnsupported = unsupported,
        };
        if (openSettings)
        {
            await rig.Settings.LoadAsync();
        }

        return rig;
    }

    [TestMethod]
    public async Task With_both_installed_the_row_has_ops_version_says_access_wasnt_checked_and_allows_setup()
    {
        var rig = await Build();

        rig.Settings.Sections.Should().Equal("Backends", "1Password", "General");
        rig.Settings.Rows.IndexOf(rig.Row!).Should().Be(Backends.Count, "it comes right after the backends");
        rig.Row!.Section.Should().Be(SettingsViewModel.OnePasswordSection);
        rig.Row.Kind.Should().Be(SettingKind.Tool);
        rig.Row.Version.Should().Be("2.32.0");
        rig.Row.State.Should().Be("app and op installed · access not checked");
        rig.Row.IsMissing.Should().BeFalse();
        rig.Row.Help.Should().Contain("are installed").And.Contain("isn't checked here").And.Contain("Guided setup checks access with op vault list");

        rig.SelectRow();
        rig.Settings.OnOnePassword.Should().BeTrue();
        rig.Settings.Rows.Where(r => r.IsBackend).Select(r => r.Label).Should().Equal(["chezmoi", "brew", "winget", "mise"],
            "1Password isn't a backend");
    }

    [TestMethod]
    [DataRow(false, true, "app missing · op installed", "The 1Password app isn't installed.")]
    [DataRow(true, false, "app installed · op missing", "The 1Password CLI, op, isn't installed.")]
    [DataRow(false, false, "app and op missing", "The 1Password app and its CLI, op, aren't installed.")]
    public async Task With_one_missing_the_row_says_which_and_flags_the_missing_component(bool app, bool cli, string state, string help)
    {
        var rig = await Build(new OnePasswordInstall(app, cli, cli ? "2.32.0" : null));

        rig.Row!.State.Should().Be(state);
        rig.Row.IsMissing.Should().BeTrue();
        rig.Row.Version.Should().Be(cli ? "2.32.0" : null);
        rig.Row.Help.Should().StartWith(help).And.Contain("through Homebrew, after asking");

        rig.SelectRow();
        rig.Settings.OnePasswordMissing.Should().BeTrue();
    }

    [TestMethod]
    public async Task An_op_that_isnt_version_2_is_named_on_the_row()
    {
        var rig = await Build(new OnePasswordInstall(true, true, "1.12.4"));

        rig.Row!.State.Should().Be("app installed · op isn't 1Password CLI 2");
        rig.Row.Help.Should().StartWith("op on PATH says 1.12.4 to --version; chezmoi needs 1Password CLI 2.");
    }

    [TestMethod]
    public async Task Where_it_cant_be_set_up_the_row_says_why_looks_for_nothing()
    {
        const string Why = "HermitCrab can't set up 1Password over SSH: the desktop app has to approve access at the computer itself.";
        var rig = await Build(unsupported: Why);

        rig.Looks.Should().Be(0);
        rig.Row!.State.Should().Be("can't set up here");
        rig.Row.Help.Should().Be(Why);
        rig.Row.CanSetUp.Should().BeFalse();

        rig.SelectRow();
        rig.Settings.OnOnePassword.Should().BeFalse();
    }

    [TestMethod]
    public async Task Opening_settings_runs_op_version_and_the_app_check_once_and_never_an_access_check()
    {
        var rig = await Build(openSettings: false,
            find: machine => ct => OnePassword.FindAsync(machine.Transport, machine.Transport.Target, ct));
        rig.Machine.Transport
            .Expect("/bin/sh", ["-c"], Results.Ok())
            .Expect("op", ["--version"], Results.Ok("2.32.0\n"));

        await rig.Settings.LoadAsync();
        await rig.Settings.LoadAsync();

        rig.Row!.State.Should().Be("app and op installed · access not checked");
        var op = rig.Machine.Transport.Calls.Where(c => c.Executable == "op").ToList();
        op.Should().ContainSingle("Settings looks once, when it first opens").Which.Arguments.Should().Equal("--version");
    }

    [TestMethod]
    public async Task Without_a_finder_there_is_no_row_and_the_sections_are_as_before()
    {
        var rig = await Build(withRow: false);

        rig.Row.Should().BeNull();
        rig.Settings.Sections.Should().Equal("Backends", "General");
    }
}
