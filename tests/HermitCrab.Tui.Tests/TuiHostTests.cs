using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Host;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// What the host does after the TUI closes, on the thread the TUI ran on: hand the terminal over (set up, uninstall) and
/// await what runs there. Avalonia leaves its synchronization context on that thread, and once its loop has ended
/// nothing posted to it ever runs, so a host await that captured it never came back (seen when brew uninstalled the
/// formula, then no summary and no prompt). <see cref="TuiHost.Run"/> can't run here (Avalonia starts once per process,
/// and the XAML tests have it), so these run what it wraps the TUI in.
/// </summary>
[TestClass]
public sealed class TuiHostTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Default_lookup_is_carried_once_to_the_child_even_on_failure(bool failed)
    {
        var fake = new FakeTransport().Expect(c => c.Arguments.Contains("source-path"),
            failed ? Results.Fail("bad config") : Results.Ok("/repo"));
        var parent = await SourceDiscovery.ResolveAsync(fake, null, () => null, null);
        var environment = TuiHost.ChildEnvironment(new TuiStart(null), "request", parent.Discovery);
        string? Take(string key) => environment.Remove(key, out var value) ? value : null;
        var initial = TuiHost.TakeDiscovery(Take);
        TuiHost.TakeDiscovery(Take).Should().BeNull();
        var child = await SourceDiscovery.ResolveAsync(fake, null, () => null, initial);
        child.Should().Be(parent);
        if (failed)
        {
            child.Directory.Should().BeNull();
            child.Discovery!.Error.Should().Contain("bad config");
        }
        else
        {
            child.Directory.Should().Be("/repo");
        }
        fake.Calls.Should().ContainSingle();
        fake.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Requested_sources_win_and_unreadable_preferences_do_not_fall_back_to_default_discovery()
    {
        var fake = new FakeTransport();
        var initial = new SourceDiscovery("/other", null);
        static string? Unreadable() => throw new IOException("preferences unavailable");
        var requested = await SourceDiscovery.ResolveAsync(fake, "/explicit", Unreadable, initial);
        requested.Directory.Should().Be("/explicit");
        requested.Discovery.Should().BeNull();
        var saved = await SourceDiscovery.ResolveAsync(fake, null, () => "/saved", initial);
        saved.Directory.Should().Be("/saved");
        saved.Discovery.Should().BeNull();
        await Assert.ThrowsAsync<IOException>(() => SourceDiscovery.ResolveAsync(fake, null, Unreadable, initial));
        await Assert.ThrowsAsync<IOException>(() => SourceDiscovery.ResolveAsync(fake, null, Unreadable, null));
        fake.Calls.Should().BeEmpty();
        fake.Files.Should().BeEmpty();
    }

    /// <summary>Avalonia's context once the TUI has closed: it takes a continuation and never runs it.</summary>
    private sealed class EndedDispatcherContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    [TestMethod]
    public void An_await_after_the_TUI_closes_comes_back()
    {
        var cameBack = false;
        var thread = new Thread(() =>
        {
            // As Program.cs: top-level awaits on the main thread, blocked on until done.
            cameBack = HostAsync().Wait(TimeSpan.FromSeconds(5));
        });
        thread.Start();
        thread.Join();

        cameBack.Should().BeTrue("the uninstall's await must resume after the command exits, not wait on the TUI's ended dispatcher");

        static async Task HostAsync()
        {
            TuiHost.KeepingContext(() => SynchronizationContext.SetSynchronizationContext(new EndedDispatcherContext()));
            await Task.Delay(10);   // a command running with the terminal, finishing a moment later
        }
    }

    [TestMethod]
    public void The_thread_gets_back_its_own_context_even_when_the_TUI_throws()
    {
        var mine = new SynchronizationContext();
        SynchronizationContext? after = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(mine);
            try
            {
                TuiHost.KeepingContext(() =>
                {
                    SynchronizationContext.SetSynchronizationContext(new EndedDispatcherContext());
                    throw new InvalidOperationException("the TUI failed");
                });
            }
            catch (InvalidOperationException)
            {
            }

            after = SynchronizationContext.Current;
        });
        thread.Start();
        thread.Join();

        after.Should().BeSameAs(mine);
    }
}
