using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Consolonia;
using Consolonia.Core.Drawing.PixelBufferImplementation;
using HermitCrab.Tui.Render;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The app the XAML tests run: HermitCrab's look (Consolonia's theme, the shared styles, the preset).</summary>
internal sealed class TestApp : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        TuiApp.ApplyLook(this);
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>
/// Consolonia, started once per test run on a UI thread of its own, rendering into a <see cref="TestConsole"/>.
/// Avalonia can be set up only once in a process, so every XAML test shares it, one window at a time.
/// </summary>
internal static class XamlHost
{
    public const ushort Columns = 156;
    public const ushort Rows = 42;

    private static readonly Lazy<TestConsole> Started = new(Start);
    private static readonly SemaphoreSlim OneWindow = new(1, 1);

    public static TestConsole Console => Started.Value;

    /// <summary>Run <paramref name="action"/> on the UI thread.</summary>
    public static Task<T> Ui<T>(Func<T> action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();

    public static Task Ui(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();

    /// <summary>Open a <see cref="ShellWindow"/> on <paramref name="shell"/>, at the terminal size given.</summary>
    public static async Task<OpenWindow> Open(ShellViewModel shell, ushort columns = Columns, ushort rows = Rows)
    {
        var console = Console;
        await OneWindow.WaitAsync();
        try
        {
            var window = await Ui(() =>
            {
                if (console.Size.Width != columns || console.Size.Height != rows)
                {
                    console.Resize(columns, rows);
                }

                console.Forget();
                var w = new ShellWindow();
                w.Show();
                w.Present(shell);
                return w;
            });
            return new OpenWindow(window, console);
        }
        catch
        {
            OneWindow.Release();
            throw;
        }
    }

    /// <summary>Open a bare window holding <paramref name="content"/> (made on the UI thread) over
    /// <paramref name="dataContext"/>: one view on its own, at the size it would have on screen.</summary>
    public static async Task<OpenWindow> OpenContent(Func<Control> content, object dataContext, ushort columns, ushort rows)
    {
        var console = Console;
        await OneWindow.WaitAsync();
        try
        {
            var window = await Ui(() =>
            {
                if (console.Size.Width != columns || console.Size.Height != rows)
                {
                    console.Resize(columns, rows);
                }

                console.Forget();
                var w = new Window { Content = content(), DataContext = dataContext, Background = Theme.Brush(Tokens.Bg) };
                w.Show();
                return w;
            });
            return new OpenWindow(window, console);
        }
        catch
        {
            OneWindow.Release();
            throw;
        }
    }

    private static TestConsole Start()
    {
        var console = new TestConsole(Columns, Rows);
        Exception? failed = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                _ = Dispatcher.UIThread;   // this thread owns the dispatcher (docs/consolonia-findings.md, finding 0)
                AppBuilder.Configure<TestApp>()
                    .UseConsole(console)
                    .UseConsolonia()
                    .UseConsoleColorMode(new RgbConsoleColorMode())
                    .LogToException()
                    .SetupWithoutStarting();
            }
            catch (Exception ex)
            {
                failed = ex;
            }

            ready.Set();
            if (failed is null)
            {
                Dispatcher.UIThread.MainLoop(CancellationToken.None);
            }
        })
        {
            IsBackground = true,
            Name = "Consolonia UI",
        };
        thread.Start();
        ready.Wait();
        return failed is null ? console : throw new InvalidOperationException("Consolonia didn't start.", failed);
    }

    /// <summary>A window on screen; disposing closes it and lets the next test open one.</summary>
    internal sealed class OpenWindow(Window window, TestConsole console) : IAsyncDisposable
    {
        public Window Window { get; } = window;

        public TestConsole Console { get; } = console;

        /// <summary>Wait (up to 5 s) for a frame that satisfies <paramref name="ready"/>, and return it.</summary>
        public async Task<Screen> WaitFor(Func<Screen, bool> ready, string what)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            Screen? last = null;
            while (DateTime.UtcNow < deadline)
            {
                last = Console.Latest;
                if (last is not null && ready(last))
                {
                    return last;
                }

                await Task.Delay(20);
            }

            throw new AssertFailedException($"Waited 5 s for {what}; the screen was:\n{last?.Dump() ?? "(nothing rendered)"}");
        }

        /// <summary>Wait for a frame showing <paramref name="text"/>.</summary>
        public Task<Screen> WaitFor(string text) => WaitFor(s => s.Find(text) is not null, $"`{text}`");

        /// <summary>Wait for the frame after everything queued so far has rendered: the UI thread drained, then a
        /// fresh frame.</summary>
        public async Task<Screen> Settled()
        {
            await Ui(() => { });
            var before = Console.Latest;
            await Task.Delay(120);   // the render timer ticks every 30 ms
            await Ui(() => { });
            return Console.Latest ?? before ?? throw new AssertFailedException("Nothing rendered.");
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Ui(Window.Close);
            }
            finally
            {
                OneWindow.Release();
            }
        }
    }
}
