using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Settings;

using static HermitCrab.Tui.Tests.Xaml.XamlHost;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class StartupViewTests
{
    internal const string BadSpec = "items: []\n";
    internal const string GoodSpec = ProfileEditor.Sample;
    private readonly string _settings = Path.Combine(Path.GetTempPath(), $"hc-profiles-{Guid.NewGuid():N}");
    private string SettingsFile => Path.Combine(_settings, "preferences.json");

    [TestCleanup]
    public void CleanUp()
    {
        if (Directory.Exists(_settings))
        {
            Directory.Delete(_settings, recursive: true);
        }
    }

    private PreferencesService<HermitCrabPreferences> Settings() =>
        new(_settings, HermitCrabPreferences.JsonResolver, watch: false);

    private ShellWindow Launch(FakeTransport fake, string? source = null) => new(fake, source, Settings);

    /// <summary>Holds the load at its first step until <see cref="Open"/> is called, so the loading screen stays up.</summary>
    internal sealed class GatedTransport(FakeTransport inner) : ITransport
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _gate.TrySetResult();

        public async Task<TargetInfo> DescribeAsync(CancellationToken ct = default)
        {
            await _gate.Task.WaitAsync(ct);
            return await inner.DescribeAsync(ct);
        }

        public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default) => inner.RunAsync(request, ct);

        public Task<PathKind> GetPathKindAsync(string path, CancellationToken ct = default) => inner.GetPathKindAsync(path, ct);

        public Task<IReadOnlyList<string>?> ListDirectoryAsync(string path, CancellationToken ct = default) => inner.ListDirectoryAsync(path, ct);

        public Task<string?> ReadFileAsync(string path, CancellationToken ct = default) => inner.ReadFileAsync(path, ct);

        public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

        public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
    }

    internal static PreferencesService<HermitCrabPreferences> Prefs() =>
        new(Path.Combine(Path.GetTempPath(), $"hc-theme-{Guid.NewGuid():N}"), HermitCrabPreferences.JsonResolver, watch: false);

    private static Task Type(char key) => XamlHost.Ui(() => XamlHost.Console.Type(key));
    private static Task Enter() => XamlHost.Ui(() => XamlHost.Console.Press(Key.Enter, '\r'));
    private static Task Down() => XamlHost.Ui(() => XamlHost.Console.Press(Key.Down));
    private static Task Escape() => XamlHost.Ui(() => XamlHost.Console.Press(Key.Escape, '\u001b'));

    private static async Task Submit(OpenWindow window, string text)
    {
        await window.WaitFor(_ => XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement() is TextBox { IsReadOnly: false }).Result,
            "a focused field");
        await XamlHost.Ui(() => window.Console.Paste(text));
        await Enter();
    }

    // A frame can come out with the spinner's cell blank (about 1 in 100), so wait for one that has it.
    private static bool ShowsLoadingLine(Screen s) =>
        s.Find("Loading /repo…") is { X: >= 2 } at
        && BusySpinner.Frames.Contains(s.Row(at.Y)[at.X - 2])
        && s.Row(at.Y + 2).Contains('░');

    [TestMethod]
    public async Task While_loading_the_spinner_source_and_progress_bar_are_centred()
    {
        var transport = new GatedTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec));
        await using var window = await XamlHost.Open(() => new ShellWindow(transport, "/repo", Prefs()));
        var colors = await Colors();

        var screen = await window.WaitFor(ShowsLoadingLine, "the loading line, with its spinner and bar");
        var text = At(screen, "Loading /repo…");
        text.Y.Should().Be(XamlHost.Rows / 2);
        var length = 2 + "Loading /repo…".Length;
        text.X.Should().Be((XamlHost.Columns - length) / 2 + 2, "the spinner, a space, then the text, centred");
        screen.Fg(text.X, text.Y).Should().Be(colors[Tokens.Neutral400]);

        await XamlHost.Ui(() =>
        {
            var bar = window.Window.GetVisualDescendants().OfType<ProgressBar>().Single();
            bar.IsIndeterminate.Should().BeTrue("Consolonia's busy bar");
            bar.IsEffectivelyVisible.Should().BeTrue();
            bar.Bounds.Width.Should().Be(length, "as wide as the line above it");
        });
        screen.Row(text.Y + 2).Substring(text.X - 2, length).Should().Contain("░", "the bar's track, a row under the line");

        transport.Open();
        await window.WaitFor("Preview · personal");
    }

    [TestMethod]
    public async Task After_reset_create_review_save_and_reopen_a_group_toolchain_without_machine_actions()
    {
        var fake = new FakeTransport().Expect("chezmoi", ["--no-tty", "source-path"], Results.Ok("/new/dots\n"));
        await using (var window = await Open(() => Launch(fake)))
        {
            await window.WaitFor("Create a profile");
            await window.WaitFor("/new/dots");
            await Type('b');
            await window.WaitFor("Draft · personal");
            await Type('g');
            await Type('n');
            await window.WaitFor("New group");
            await Submit(window, "development");
            await window.WaitFor("development · 0");
            await Type('p');
            await Type(' ');
            await Enter();
            await window.WaitFor("development · Used by personal");
            await Type('a');
            await window.WaitFor("Toolchains");
            await Down();
            await Down();
            await Enter();
            await window.WaitFor("Runtime");
            await Enter();
            await window.WaitFor("node · Installer");
            await Down();
            await Enter();
            await window.WaitFor("node via fnm · Versions");
            await Submit(window, "22, 24");
            await window.WaitFor("Default version");
            await Down();
            await Down();
            await Enter();
            await window.WaitFor("toolchains.node · 22, 24 via fnm · default 24");
            await Escape();
            await window.WaitFor("v Review");
            await Type('V');
            await window.WaitFor("Save YAML first");
            await Escape();
            await window.WaitFor("v Review");
            await Type('v');
            await window.WaitFor("Affected profiles · personal");
            await window.WaitFor("22, 24 via fnm (default 24)");
            await window.WaitFor("versions: ['22', '24'], default: '24'");
            fake.Files.Should().BeEmpty();
            Directory.Exists(_settings).Should().BeFalse();
            await Type('s');
            await window.WaitFor("Saved YAML only");
        }

        fake.Files.Should().ContainSingle();
        var yaml = fake.Files.Single().Value;
        fake.Files.Should().ContainKey("/new/dots/hermitcrab.yaml");
        yaml.Should().NotContain("items:");
        var node = new ProfileEditor(yaml).Fields("development").Single();
        node.Key.Should().Be("toolchains.node");
        node.Via.Should().Be("fnm");
        node.Versions.Should().Equal("22", "24");
        node.Default.Should().Be("24");
        ProfileComposer.Preview(yaml, "personal", fake.Target.Os).Profiles["personal"].Should().Equal("development");
        using var prefs = Settings();
        prefs.Peek()!.Status.SpecRepo.Should().Be("/new/dots");
        await using var reopened = await Open(() => Launch(fake));
        await reopened.WaitFor("Preview · personal");
        await reopened.WaitFor("22, 24 via fnm (default 24)");
        fake.Calls.Should().ContainSingle().Which.Arguments.Should().Equal("--no-tty", "source-path");
    }

    [TestMethod]
    public async Task Sample_confirms_existing_node_choices_and_reopens_both_profiles_without_installing()
    {
        var fake = new FakeTransport().WithFolder("/new/.git")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/new"));
        await using (var window = await Open(() => Launch(fake)))
        {
            await window.WaitFor("Create a profile");
            await Type('s');
            await window.WaitFor("Draft · personal");
            await Type('g');
            await Down();
            await Enter();
            await window.WaitFor("toolchains.node");
            await Enter();
            await window.WaitFor("Runtime");
            await Enter();
            await window.WaitFor("node · Installer");
            await Enter();
            await window.WaitFor("node via fnm · Versions");
            await Enter();
            await window.WaitFor("Default version");
            await Enter();
            await window.WaitFor("toolchains.node · 22, 24 via fnm · default 24");
            await Escape();
            await window.WaitFor("v Review");
            await Type('v');
            await window.WaitFor("s Save YAML only");
            await window.WaitFor("22, 24 via fnm (default 24)");
            fake.Files.Should().BeEmpty();
            Directory.Exists(_settings).Should().BeFalse();
            await Type('s');
            await window.WaitFor("Saved YAML only");
        }

        var yaml = fake.Files["/new/hermitcrab.yaml"];
        yaml.Should().NotContain("items:");
        foreach (var profile in new[] { "personal", "office" })
        {
            var preview = ProfileComposer.Preview(yaml, profile, fake.Target.Os);
            preview.Items.Single(i => i.Key == "toolchains.node").Value.Should().Be("22, 24 via fnm (default 24)");
        }
        await using var reopened = await Open(() => Launch(fake));
        await reopened.WaitFor("Preview · personal");
        await reopened.WaitFor("22, 24 via fnm (default 24)");
        fake.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("source-path");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Empty_and_git_only_defaults_offer_sample_and_cancel_without_writes(bool git)
    {
        var fake = new FakeTransport().WithFolder(git ? "/new/.git" : "/new")
            .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/new"));
        await using (var window = await Open(() => Launch(fake), 50, 24))
        {
            await window.WaitFor("b Blank");
            await window.WaitFor("w Use another folder or clone");
            await Type('s');
            await window.WaitFor("[x] development");
            await Type('g');
            await Down();
            await Enter();
            await window.WaitFor("toolchains.node");
            await Enter();
            await window.WaitFor("Runtime");
            await Escape();
            await window.WaitFor("v Review");
            await Type('v');
            await window.WaitFor("s Save YAML only");
            await Escape();
            await window.WaitFor("v Review");
            await Escape();
            await window.WaitFor("Draft discarded");
        }
        Directory.Exists(_settings).Should().BeFalse();
        fake.Files.Should().BeEmpty();
        fake.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("source-path");
    }

    [TestMethod]
    public async Task Missing_chezmoi_uses_home_default_and_remembers_it_only_on_save()
    {
        var fake = new FakeTransport().Expect(c => c.Arguments.Contains("source-path"), Results.NotStarted());
        var folder = $"{fake.Target.HomeDirectory}/.local/share/chezmoi";
        await using var window = await Open(() => Launch(fake));
        await window.WaitFor(folder);
        Directory.Exists(_settings).Should().BeFalse();
        await SaveSample(window);
        fake.Files.Should().ContainKey($"{folder}/hermitcrab.yaml");
        fake.Calls.Should().OnlyContain(c => c.Arguments.Contains("source-path"));
        using var settings = Settings();
        settings.Peek()!.Status.SpecRepo.Should().Be(folder);
    }

    private static async Task SaveSample(OpenWindow window)
    {
        await window.WaitFor("Create a profile");
        await Type('s');
        await window.WaitFor("Draft · personal");
        await Type('v');
        await window.WaitFor("s Save YAML only");
        await Type('s');
        await window.WaitFor("Saved YAML only");
    }

    private static async Task ChooseFolder(OpenWindow window, string folder)
    {
        await window.WaitFor("› Use a folder");
        await Enter();
        await window.WaitFor("↵ confirm");
        await Submit(window, folder);
    }

    [TestMethod]
    public async Task Occupied_source_can_choose_an_empty_folder_retry_and_reopen_after_save()
    {
        var fake = new FakeTransport().WithFile("/old/hermitcrab.yaml", BadSpec)
            .WithFile("/old/Brewfile", "keep my edits");
        var folder = $"{fake.Target.HomeDirectory}/work";
        fake.WithFolder(folder + "/.git");
        fake.FailRead = path => path == folder + "/hermitcrab.yaml";
        await using (var window = await Open(() => Launch(fake, "/old"), 50, 24))
        {
            await window.WaitFor("left untouched");
            await ChooseFolder(window, "~/work");
            await window.WaitFor("Could not open");
            fake.FailRead = null;
            await Type('r');
            await window.WaitFor(folder);
            Directory.Exists(_settings).Should().BeFalse();
            await SaveSample(window);
        }
        fake.Files["/old/hermitcrab.yaml"].Should().Be(BadSpec);
        fake.Files["/old/Brewfile"].Should().Be("keep my edits");
        fake.Files[folder + "/hermitcrab.yaml"].Should().Be(ProfileEditor.Sample);
        await using var reopened = await Open(() => Launch(fake));
        await reopened.WaitFor("Preview · personal");
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("/first")]
    [DataRow("/first/")]
    public async Task Retrying_an_explicit_source_does_not_turn_it_into_a_remembered_choice(string source)
    {
        var fake = new FakeTransport().WithFile("/first/Brewfile", "temporary occupant");
        await using var window = await Open(() => Launch(fake, source));
        await window.WaitFor("Folder occupied");
        await fake.DeleteFileAsync("/first/Brewfile");
        await Type('r');
        await SaveSample(window);
        fake.Files["/first/hermitcrab.yaml"].Should().Be(ProfileEditor.Sample);
        Directory.Exists(_settings).Should().BeFalse();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("relative", "absolute folder")]
    [DataRow("/occupied", "Folder occupied")]
    public async Task Bad_folder_choice_keeps_the_previous_profile_for_escape(string folder, string problem)
    {
        var fake = new FakeTransport().WithFile("/original/hermitcrab.yaml", GoodSpec)
            .WithFile("/occupied/Brewfile", "local edits");
        await using var window = await Open(() => Launch(fake, "/original"));
        await window.WaitFor("Preview · personal");
        await Type('w');
        await ChooseFolder(window, folder);
        await window.WaitFor(problem);
        await Escape();
        await window.WaitFor("Preview · personal");
        await window.WaitFor("22, 24 via fnm (default 24)");
        fake.Files["/occupied/Brewfile"].Should().Be("local edits");
        fake.Files["/original/hermitcrab.yaml"].Should().Be(GoodSpec);
        fake.Calls.Should().BeEmpty();
        Directory.Exists(_settings).Should().BeFalse();
    }

    [TestMethod]
    public async Task Clone_from_Welcome_waits_for_confirmation_then_previews_without_init()
    {
        var fake = new FakeTransport();
        fake.Expect("git", ["clone", "--", "https://example.org/profiles", "/first"], _ =>
        {
            fake.WithFile("/first/hermitcrab.yaml", GoodSpec);
            return Results.Ok();
        });

        await using var window = await Open(() => Launch(fake, "/first"));
        await window.WaitFor("Create a profile");
        await Type('w');
        await window.WaitFor("› Use a folder");
        await Down();
        await window.WaitFor("› Clone a profile repo");
        await Enter();
        await Submit(window, "https://example.org/profiles");
        await window.WaitFor("y Clone here");
        fake.Calls.Should().BeEmpty();
        await Type('y');
        await window.WaitFor("Preview · personal");
        fake.Calls.Should().ContainSingle().Which.Executable.Should().Be("git");
        Directory.Exists(_settings).Should().BeFalse();
    }

    [TestMethod]
    public async Task Existing_composition_via_Welcome_is_read_only_and_never_runs_init()
    {
        var fake = new FakeTransport().WithFile("/other/hermitcrab.yaml", GoodSpec);
        await using var window = await Open(() => Launch(fake, "/first"));
        await window.WaitFor("Create a profile");
        await Type('w');
        await ChooseFolder(window, "/other");
        await window.WaitFor("Preview · personal");
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().BeEmpty();
        Directory.Exists(_settings).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("{bad")]
    [DataRow("{\"status\":null}")]
    [DataRow(null)]
    public async Task Unreadable_preferences_never_redirect_or_get_replaced_on_alternate_save(string? contents)
    {
        Directory.CreateDirectory(_settings);
        if (contents is null)
        {
            Directory.CreateDirectory(SettingsFile);
        }
        else
        {
            File.WriteAllText(SettingsFile, contents);
        }

        var fake = new FakeTransport();
        await using var window = await Open(() => Launch(fake));
        await window.WaitFor("Cannot read preferences");
        await ChooseFolder(window, "/alternate");
        await SaveSample(window);
        await window.WaitFor("Could not remember");
        fake.Files.Keys.Should().Equal("/alternate/hermitcrab.yaml");
        fake.Calls.Should().BeEmpty();
        if (contents is null)
        {
            Directory.Exists(SettingsFile).Should().BeTrue();
        }
        else
        {
            File.ReadAllText(SettingsFile).Should().Be(contents);
        }
    }
}
