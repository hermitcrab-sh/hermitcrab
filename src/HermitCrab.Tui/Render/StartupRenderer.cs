using HermitCrab.Engine;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Tui.Render;

/// <summary>
/// The screens before the status screen: loading, the first-run welcome when there's no spec repo yet, and the
/// load error when there is one but it doesn't load. Each says what to do next; none of them leaves the user
/// at a blank terminal.
/// </summary>
public static class StartupRenderer
{
    public static CellBuffer Loading(string? source, int width, int height, int tick)
    {
        var screen = new CellBuffer(width, height);
        var text = $"{ScreenRenderer.Spinner[tick % ScreenRenderer.Spinner.Length]} {LoadingText(source)}";
        screen.Text(Math.Max(0, (width - text.Length) / 2), height / 2, text, Tokens.Neutral400);
        return screen;
    }

    /// <summary>What the loading screen says after its spinner.</summary>
    public static string LoadingText(string? source) => $"Loading {source ?? "the spec repo"}…";

    /// <summary>The load-failed box's width on a terminal <paramref name="width"/> columns wide.</summary>
    public static int BoxWidth(int width) => Math.Min(84, width - 4);

    /// <summary>
    /// Is this the first run? Either chezmoi can't name a source directory (it isn't installed), or it names one
    /// that holds nothing: <c>chezmoi source-path</c> answers <c>~/.local/share/chezmoi</c> even before
    /// <c>chezmoi init</c> has made it, so the workspace loads, empty.
    /// </summary>
    public static bool IsFirstRun(WorkspaceLoad load) =>
        load.Workspace is { Items.Count: 0 }
        || load.Diagnostics.Any(d => d.Message.StartsWith("Couldn't find the spec repo", StringComparison.Ordinal));

    public static CellBuffer Failed(WorkspaceLoad load, int width, int height)
    {
        var screen = new CellBuffer(width, height);
        var boxWidth = BoxWidth(width);
        var inner = boxWidth - 4;
        var (title, lines) = Content(load, inner);

        var height2 = Math.Min(lines.Count + 4, height - 2);
        var x = (width - boxWidth) / 2;
        var y = Math.Max(0, (height - height2) / 2);
        screen.Frame(x, y, boxWidth, height2, true, [new(title, Tokens.Accent300, Tokens.Surface)], bg: Tokens.Surface);
        for (var i = 0; i < height2 - 4 && i < lines.Count; i++)
        {
            screen.Segs(x + 2, y + 1 + i, lines[i].Select(s => s with { Bg = Tokens.Surface }), inner);
        }

        screen.Segs(x + 2, y + height2 - 2, Footer.Select(s => s with { Bg = Tokens.Surface }));
        return screen;
    }

    /// <summary>The keys the welcome and load-failed screens take, at the foot of the box.</summary>
    public static IReadOnlyList<Seg> Footer { get; } =
    [
        new("r", Tokens.Accent200), new(" try again   ", Tokens.Neutral400), new("q", Tokens.Accent200), new(" quit", Tokens.Neutral400),
    ];

    /// <summary>The welcome or load-failed box's title and lines, wrapped to <paramref name="inner"/> columns.</summary>
    public static (string Title, List<List<Seg>> Lines) Content(WorkspaceLoad load, int inner)
    {
        var lines = new List<List<Seg>>();
        string title;

        if (IsFirstRun(load))
        {
            title = "Welcome to HermitCrab";
            Add(lines, "HermitCrab checks this machine against a spec repo: your chezmoi source, with a hermitcrab.yaml, a Brewfile or WinGet configuration, and your dotfiles.", Tokens.Neutral200, inner);
            lines.Add([]);
            Add(lines, load.Workspace is { } empty
                ? $"{empty.Context.SourceDirectory} has no hermitcrab.yaml, no package files and no dotfiles yet."
                : load.Diagnostics[0].Message, Tokens.DriftedFg, inner);
            lines.Add([]);
            lines.Add([new("To start:", Tokens.Neutral400)]);
            Step(lines, "chezmoi init <your-dotfiles-repo>", "if you already keep one", inner);
            Step(lines, "chezmoi init", "to start an empty one", inner);
            Step(lines, "hermitcrab --source <dir>", "to point at a repo somewhere else", inner);
            lines.Add([]);
            Add(lines, "Then press r.", Tokens.Neutral400, inner);
        }
        else
        {
            title = "The spec repo didn't load";
            Add(lines, $"From {load.Source}:", Tokens.Neutral400, inner);
            lines.Add([]);
            foreach (var diagnostic in load.Diagnostics)
            {
                var error = diagnostic.Severity == DiagnosticSeverity.Error;
                var text = diagnostic.Location is { } at ? $"line {at.Line}: {diagnostic.Message}" : diagnostic.Message;
                var wrapped = ScreenRenderer.Wrap(text, inner - 2);
                lines.AddRange(wrapped.Select((l, i) => new List<Seg>
                {
                    new(i == 0 ? (error ? "✗ " : "~ ") : "  ", error ? Tokens.MissingFg : Tokens.DriftedFg),
                    new(l, error ? Tokens.Neutral200 : Tokens.Neutral400),
                }));
            }

            lines.Add([]);
            Add(lines, "Fix the file, then press r to load it again. `hermitcrab validate` reports the same problems.", Tokens.Neutral400, inner);
        }

        return (title, lines);
    }

    private static void Add(List<List<Seg>> lines, string text, string fg, int width) =>
        lines.AddRange(ScreenRenderer.Wrap(text, width).Select(l => new List<Seg> { new(l, fg) }));

    private static void Step(List<List<Seg>> lines, string command, string why, int width) =>
        lines.Add([new("  ", Tokens.Neutral400), new(command, Tokens.Accent200), new(ScreenRenderer.Fit($"  {why}", width - command.Length - 2), Tokens.Neutral500)]);
}
