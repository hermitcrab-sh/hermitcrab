using System.Text.Json;
using Avalonia.Media;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Colours only through theme tokens (John's rule, 2026-10-29): every token the views name is in the preset, and
/// every colour the window draws, Consolonia's own controls included, is one of the preset's.
/// </summary>
[TestClass]
public sealed class ThemeTokenTests
{
    [TestMethod]
    public void Every_token_the_views_name_is_in_the_theme_preset()
    {
        Tokens.All.Should().NotBeEmpty();
        PresetTokens().Should().Contain(Tokens.All, "a token missing from the theme throws when a view asks for it");
    }

    [TestMethod]
    public async Task Every_cell_on_every_screen_is_a_theme_colour()
    {
        const string yaml = """
            groups:
              base:
                manual:
                  sign-in: Sign in
            profiles:
              personal:
                includes: [base]
            """;
        var palette = await XamlHost.Ui(() => PresetTokens().Select(t => ((ISolidColorBrush)Theme.Brush(t)).Color).ToHashSet());
        var screens = new List<(string When, Screen Screen)>();

        var bad = new FakeTransport().WithFile("/repo/hermitcrab.yaml", "groups:\n  bad: [");
        await using (var failed = await XamlHost.Open(() => XamlHost.Preview(bad)))
        {
            screens.Add(("diagnostics", await failed.WaitFor("diagnostics")));
        }

        await using (var welcome = await XamlHost.Open(() => XamlHost.Preview(new FakeTransport().WithFolder("/empty"), "/empty")))
        {
            screens.Add(("welcome", await welcome.WaitFor("Create a profile")));
        }

        var gated = new StartupViewTests.GatedTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml));
        await using var window = await XamlHost.Open(() => XamlHost.Preview(gated));
        screens.Add(("loading", await window.WaitFor("Loading /repo…")));
        gated.Open();
        screens.Add(("profiles", await window.WaitFor("Preview · personal")));

        async Task Key(char c, string when, string shows)
        {
            await XamlHost.Ui(() => window.Console.Type(c));
            screens.Add((when, await window.WaitFor(shows)));
        }

        await Key('[', "status", "Active profile unchanged");
        await Key('L', "log", "No preview diagnostics.");
        await Key(',', "settings", "Active · unassigned");
        await Key('g', "groups", "Used by personal");
        await Key('f', "files", "[2] hermitcrab.yaml");
        await window.Resize(80, 24);
        screens.Add(("narrow", await window.WaitFor(s => s.Width == 80 && s.Find("[2] hermitcrab.yaml") is not null, "narrow files")));
        await window.Resize(50, 20);
        screens.Add(("compact", await window.WaitFor(s => s.Width == 50 && s.Find("[1] Files") is not null, "compact files")));

        foreach (var (when, screen) in screens)
        {
            var strays = new HashSet<string>();
            for (var y = 0; y < screen.Height; y++)
            {
                for (var x = 0; x < screen.Width; x++)
                {
                    // A blank cell's foreground draws nothing; its background always does.
                    var ch = screen.Row(y)[x];
                    if (ch != ' ' && !palette.Contains(screen.Fg(x, y)))
                    {
                        strays.Add($"fg {screen.Fg(x, y)} at ({x}, {y}) `{ch}`");
                    }

                    if (!palette.Contains(screen.Bg(x, y)))
                    {
                        strays.Add($"bg {screen.Bg(x, y)} at ({x}, {y}) `{ch}`");
                    }
                }
            }

            strays.Should().BeEmpty($"{when} draws only the preset's colours:\n{screen.Dump()}");
        }
    }

    private static HashSet<string> PresetTokens()
    {
        using var stream = typeof(Tokens).Assembly.GetManifestResourceStream("HermitCrab.Tui.Themes.hermitcrab-nocturne.json")
            ?? throw new InvalidOperationException("theme not embedded");
        using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        return [.. json.RootElement.GetProperty("tokens").EnumerateObject().Select(p => p.Name)];
    }
}
