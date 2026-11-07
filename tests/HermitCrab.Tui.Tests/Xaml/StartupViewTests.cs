using Avalloy.Preferences;
using HermitCrab.Engine;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Settings;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The screens before the status screen, from a real <see cref="ShellWindow"/> loading a workspace off a
/// <see cref="FakeTransport"/>: loading, the load error and <c>r</c> to try again once the file is fixed, and the
/// first-run welcome. Each against <see cref="StartupRenderer"/>.
/// </summary>
[TestClass]
public sealed class StartupViewTests
{
    private const string BadSpec = "items:\n  - id: a\n    kind: gadget\n";
    private const string GoodSpec = "items:\n  - id: git\n    kind: package\n    backend: brew\n";

    /// <summary>Holds the load at its first step until <see cref="Open"/> is called, so the loading screen stays up.</summary>
    private sealed class GatedTransport(FakeTransport inner) : ITransport
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _gate.TrySetResult();

        public async Task<TargetInfo> DescribeAsync(CancellationToken ct = default)
        {
            await _gate.Task.WaitAsync(ct);
            return await inner.DescribeAsync(ct);
        }

        public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default) => inner.RunAsync(request, ct);

        public Task<string?> ReadFileAsync(string path, CancellationToken ct = default) => inner.ReadFileAsync(path, ct);

        public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

        public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
    }

    /// <summary>Preferences in a folder of their own, not checking on launch (the fake target answers no checks).
    /// The window disposes the service when it closes.</summary>
    private static PreferencesService<HermitCrabPreferences> Prefs()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hermitcrab-startup-{Guid.NewGuid():N}");
        var prefs = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver);
        prefs.Initialize();
        prefs.Current.Status.CheckOnLaunch = false;
        return prefs;
    }

    [TestMethod]
    public async Task While_loading_the_spinner_and_source_are_centred()
    {
        var transport = new GatedTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec));
        await using var window = await XamlHost.Open(() => new ShellWindow(transport, "/repo", Prefs()));

        var screen = await window.WaitFor("Loading /repo…");
        At(screen, "Loading /repo…").Y.Should().Be(XamlHost.Rows / 2);
        await MatchesRenderer(window,
            () => StartupRenderer.Loading("/repo", XamlHost.Columns, XamlHost.Rows, ScreenRenderer.Spinner.IndexOf(BusySpinner.Shared.Frame[0])),
            "while loading");

        transport.Open();
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull();
    }

    [TestMethod]
    public async Task A_spec_that_doesnt_load_says_why_and_r_tries_again()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
        var failed = await Workspace.LoadAsync(fake, "/repo");
        failed.Workspace.Should().BeNull("the test needs a load that fails");
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));

        var screen = await window.WaitFor("The spec repo didn't load");
        screen.Find("From /repo/hermitcrab.yaml:").Should().NotBeNull();
        screen.Find("r try again   q quit").Should().NotBeNull();
        await MatchesRenderer(window, () => StartupRenderer.Failed(failed, XamlHost.Columns, XamlHost.Rows), "with the load error");

        // A key the screen doesn't take changes nothing.
        await XamlHost.Ui(() => window.Console.Type('j'));
        await MatchesRenderer(window, () => StartupRenderer.Failed(failed, XamlHost.Columns, XamlHost.Rows), "after j");

        fake.WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await XamlHost.Ui(() => window.Console.Type('r'));
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull("r loaded the fixed file");
        (await window.Settled()).Find("The spec repo didn't load").Should().BeNull();
    }

    /// <summary>The first run, both ways: chezmoi names no repo (it isn't installed), or names one with nothing
    /// in it yet. At 100×30, so the box is centred somewhere other than the default size.</summary>
    [TestMethod]
    [DataRow(null, "chezmoi isn't installed")]
    [DataRow("/empty", "/empty has no hermitcrab.yaml")]
    public async Task The_first_run_welcomes_and_says_how_to_start(string? source, string says)
    {
        var fake = source is null ? new FakeTransport().Expect(_ => true, Results.NotStarted()) : new FakeTransport();
        var load = await Workspace.LoadAsync(fake, source);
        StartupRenderer.IsFirstRun(load).Should().BeTrue();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, source, Prefs()), columns: 100, rows: 30);

        var screen = await window.WaitFor(s => s.Width == 100 && s.Find("Welcome to HermitCrab") is not null, "the welcome at 100×30");
        screen.Find(says).Should().NotBeNull();
        screen.Find("chezmoi init <your-dotfiles-repo>").Should().NotBeNull();
        await MatchesRenderer(window, () => StartupRenderer.Failed(load, 100, 30), "on the welcome screen");
    }

}
