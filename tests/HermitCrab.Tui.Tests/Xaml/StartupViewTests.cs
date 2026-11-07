using Avalloy.Preferences;
using HermitCrab.Engine;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Settings;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The screens before the status screen, from a real <see cref="ShellWindow"/> loading a workspace off a
/// <see cref="FakeTransport"/>: loading (the spinner and Consolonia's indeterminate <see cref="ProgressBar"/>), the
/// load error with its Try again and Quit buttons (and r, ↵ and q), trying again once the file is fixed, and the
/// first-run welcome. The words are <see cref="StartupContent"/>'s; the layout is checked against the design.
/// </summary>
[TestClass]
public sealed class StartupViewTests
{
    internal const string BadSpec = "items:\n  - id: a\n    kind: gadget\n";
    internal const string GoodSpec = "items:\n  - id: git\n    kind: package\n    backend: brew\n";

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

        public Task<string?> ReadFileAsync(string path, CancellationToken ct = default) => inner.ReadFileAsync(path, ct);

        public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

        public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
    }

    /// <summary>Throws from every read of the target while <see cref="Broken"/> is set, as an I/O or permissions
    /// error would.</summary>
    private sealed class ThrowingTransport(FakeTransport inner) : ITransport
    {
        public bool Broken { get; set; } = true;

        private void ThrowIfBroken()
        {
            if (Broken)
            {
                throw new IOException("Permission denied: /repo");
            }
        }

        public Task<TargetInfo> DescribeAsync(CancellationToken ct = default)
        {
            ThrowIfBroken();
            return inner.DescribeAsync(ct);
        }

        public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default) => inner.RunAsync(request, ct);

        public Task<string?> ReadFileAsync(string path, CancellationToken ct = default)
        {
            ThrowIfBroken();
            return inner.ReadFileAsync(path, ct);
        }

        public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

        public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
    }

    /// <summary>Preferences in a folder of their own, not checking on launch (the fake target answers no checks).
    /// The window disposes the service when it closes.</summary>
    internal static PreferencesService<HermitCrabPreferences> Prefs()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hermitcrab-startup-{Guid.NewGuid():N}");
        var prefs = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver);
        prefs.Initialize();
        prefs.Current.Status.CheckOnLaunch = false;
        return prefs;
    }

    [TestMethod]
    public async Task While_loading_the_spinner_source_and_progress_bar_are_centred()
    {
        var transport = new GatedTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec));
        await using var window = await XamlHost.Open(() => new ShellWindow(transport, "/repo", Prefs()));
        var colors = await Colors();

        var screen = await window.WaitFor("Loading /repo…");
        var text = At(screen, "Loading /repo…");
        text.Y.Should().Be(XamlHost.Rows / 2);
        var length = 2 + "Loading /repo…".Length;
        text.X.Should().Be((XamlHost.Columns - length) / 2 + 2, "the spinner, a space, then the text, centred");
        BusySpinner.Frames.Should().Contain(screen.Row(text.Y)[text.X - 2].ToString());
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
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull();
    }

    [TestMethod]
    public async Task A_spec_that_doesnt_load_says_why_and_r_tries_again()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
        var colors = await Colors();

        var screen = await window.WaitFor("The spec repo didn't load");
        screen.Find("From /repo/hermitcrab.yaml:").Should().NotBeNull();
        var title = At(screen, "The spec repo didn't load");
        var box = (X: title.X - 3, Y: title.Y);
        screen.Row(box.Y)[box.X].Should().Be('┌');
        screen.Bg(box.X + 2, box.Y + 1).Should().Be(colors[Tokens.Surface], "the box is on the surface ground");
        var boxWidth = StartupContent.BoxWidth(XamlHost.Columns);
        box.X.Should().Be((XamlHost.Columns - boxWidth) / 2, "centred");
        screen.Row(box.Y)[box.X + boxWidth - 1].Should().Be('┐');

        // The buttons, at the foot of the box: Consolonia's, Try again the default.
        var retry = At(screen, "r try again");
        var quit = At(screen, "q quit");
        quit.Y.Should().Be(retry.Y);
        screen.Fg(retry.X, retry.Y).Should().Be(colors[Tokens.Accent200], "the key");
        screen.Bg(retry.X, retry.Y).Should().Be(colors[Tokens.Accent900], "the default button");
        screen.Bg(quit.X, quit.Y).Should().Be(colors[Tokens.Neutral800]);
        screen.Row(retry.Y + 1)[box.X].Should().Be('└', "the buttons sit on the box's last row");

        // A key the screen doesn't take changes nothing.
        await XamlHost.Ui(() => window.Console.Type('j'));
        (await window.Settled()).Find("The spec repo didn't load").Should().NotBeNull();

        fake.WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await XamlHost.Ui(() => window.Console.Type('r'));
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull("r loaded the fixed file");
        (await window.Settled()).Find("The spec repo didn't load").Should().BeNull();
    }

    /// <summary>A load that throws (cubic's review of #2: an I/O error left the loading screen spinning, and r did
    /// nothing) shows the load-failed screen with the error, and r loads again once the target reads.</summary>
    [TestMethod]
    public async Task A_load_that_throws_says_why_and_r_tries_again()
    {
        var transport = new ThrowingTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec));
        await using var window = await XamlHost.Open(() => new ShellWindow(transport, "/repo", Prefs()));

        var screen = await window.WaitFor("The spec repo didn't load");
        screen.Find("From /repo:").Should().NotBeNull();
        screen.Find("✗ Couldn't read it: Permission denied: /repo").Should().NotBeNull();
        screen.Find("Press r to try again once it can be read").Should().NotBeNull();
        screen.Find("r try again").Should().NotBeNull();
        screen.Find("q quit").Should().NotBeNull();

        // Still broken: r fails the same way, and the screen stays.
        await XamlHost.Ui(() => window.Console.Type('r'));
        (await window.Settled()).Find("The spec repo didn't load").Should().NotBeNull();

        transport.Broken = false;
        await XamlHost.Ui(() => window.Console.Type('r'));
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull("r loaded once the target could be read");
    }

    /// <summary>Retry three ways: clicking Try again (Consolonia delays a button's click a quarter second, to show
    /// it pressed), ↵ (it's the default button), and r once more after a second failure.</summary>
    [TestMethod]
    public async Task Try_again_by_click_and_by_enter_loads_again()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
        var screen = await window.WaitFor("r try again");

        // Still broken: a click loads it again, and it fails again (the box comes back, with the same words).
        fake.WithFile("/repo/hermitcrab.yaml", BadSpec.Replace("gadget", "widget", StringComparison.Ordinal));
        var retry = At(screen, "r try again");
        await XamlHost.Ui(() => window.Console.Click(retry.X, retry.Y));
        await window.WaitFor("widget");

        fake.WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull("↵ loaded the fixed file");
    }

    [TestMethod]
    public async Task Quit_closes_the_window_by_key_and_by_button()
    {
        foreach (var click in new[] { false, true })
        {
            var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
            await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
            var screen = await window.WaitFor("q quit");
            var closed = new TaskCompletionSource();
            await XamlHost.Ui(() => window.Window.Closed += (_, _) => closed.TrySetResult());

            var quit = At(screen, "q quit");
            await XamlHost.Ui(() =>
            {
                if (click)
                {
                    window.Console.Click(quit.X, quit.Y);
                }
                else
                {
                    window.Console.Type('q');
                }
            });
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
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
        StartupContent.IsFirstRun(load).Should().BeTrue();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, source, Prefs()), columns: 100, rows: 30);

        var screen = await window.WaitFor(s => s.Width == 100 && s.Find("Welcome to HermitCrab") is not null, "the welcome at 100×30");
        screen.Find(says).Should().NotBeNull();
        screen.Find("chezmoi init <your-dotfiles-repo>").Should().NotBeNull();
        screen.Find("Then press r.").Should().NotBeNull();
        var title = At(screen, "Welcome to HermitCrab");
        (title.X - 3).Should().Be((100 - StartupContent.BoxWidth(100)) / 2, "the box centred");
        screen.Find("r try again").Should().NotBeNull();
        (await XamlHost.Ui(() => window.Window.GetVisualDescendants().OfType<StartupView>().Single()
            .GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible))).Should().Be(2);
    }

    /// <summary>A terminal too small for the load-error box (under 4 columns, or a single row) mustn't size it
    /// negative (cubic's review of #4); the window carries on, and the box comes back at a size that fits it.</summary>
    [TestMethod]
    [DataRow((ushort)3, (ushort)24)]
    [DataRow((ushort)156, (ushort)1)]
    public async Task A_terminal_too_small_for_the_box_shows_none_and_carries_on(ushort columns, ushort rows)
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
        await window.WaitFor("The spec repo didn't load");

        await window.Resize(columns, rows);
        await window.Settled();
        await window.Resize(XamlHost.Columns, XamlHost.Rows);
        await window.WaitFor("The spec repo didn't load");
        await window.WaitFor("r try again");
    }
}
