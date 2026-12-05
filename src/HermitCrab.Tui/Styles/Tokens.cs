using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Styles;

/// <summary>
/// Every color the TUI draws, by token name. The values live in one theme preset
/// (<c>Themes/hermitcrab-nocturne.json</c>, Avalloy's format), so a theme swaps without touching a view, and no
/// view names a color value (John's rule, 2026-10-29). A test checks that every name here is in the preset.
/// </summary>
public static class Tokens
{
    public const string Bg = "Hc.Bg";
    public const string Surface = "Hc.Surface";
    public const string Text = "Hc.Text";

    public const string Neutral100 = "Hc.Neutral100";
    public const string Neutral200 = "Hc.Neutral200";
    public const string Neutral300 = "Hc.Neutral300";
    public const string Neutral400 = "Hc.Neutral400";
    public const string Neutral500 = "Hc.Neutral500";
    public const string Neutral600 = "Hc.Neutral600";
    public const string Neutral700 = "Hc.Neutral700";
    public const string Neutral800 = "Hc.Neutral800";
    public const string Neutral900 = "Hc.Neutral900";

    /// <summary>Focus and selection only; never a state (design rule).</summary>
    public const string Accent = "Hc.Accent";
    public const string Accent100 = "Hc.Accent100";
    public const string Accent200 = "Hc.Accent200";
    public const string Accent300 = "Hc.Accent300";
    public const string Accent600 = "Hc.Accent600";
    public const string Accent800 = "Hc.Accent800";
    public const string Accent900 = "Hc.Accent900";

    public const string OkFg = "Hc.OkFg";
    public const string OkBg = "Hc.OkBg";
    public const string DriftedFg = "Hc.DriftedFg";
    public const string DriftedBg = "Hc.DriftedBg";
    public const string MissingFg = "Hc.MissingFg";
    public const string MissingBg = "Hc.MissingBg";
    public const string ManualFg = "Hc.ManualFg";
    public const string ManualBg = "Hc.ManualBg";
    public const string CantCheckFg = "Hc.CantCheckFg";

    /// <summary>A package's "update available" mark (↑) and its newest version. Information, not a state: the item
    /// keeps its own state's colour.</summary>
    public const string UpdateFg = "Hc.UpdateFg";

    /// <summary>The status bar's mode badges.</summary>
    public const string LocalFg = "Hc.LocalFg";
    public const string LocalBg = "Hc.LocalBg";
    public const string SshFg = "Hc.SshFg";
    public const string SshBg = "Hc.SshBg";

    /// <summary>HermitCrab's own mark: the crab in the plain terminal's banner (Plain/Banner.cs).</summary>
    public const string Brand = "Hc.Brand";

    /// <summary>Unified diff lines.</summary>
    public const string DiffHunk = "Hc.DiffHunk";
    public const string DiffAddFg = "Hc.DiffAddFg";
    public const string DiffAddBg = "Hc.DiffAddBg";
    public const string DiffDelFg = "Hc.DiffDelFg";
    public const string DiffDelBg = "Hc.DiffDelBg";

    /// <summary>Every token, for the test that holds the theme to it.</summary>
    public static IReadOnlyList<string> All { get; } =
        [.. typeof(Tokens).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)];

    /// <summary>A state's foreground: its glyph, its group header, its count.</summary>
    public static string Fg(DisplayGroup? group) => group switch
    {
        DisplayGroup.Drifted => DriftedFg,
        DisplayGroup.Missing => MissingFg,
        DisplayGroup.CantCheck => CantCheckFg,
        DisplayGroup.Manual => ManualFg,
        DisplayGroup.Ok => OkFg,
        _ => Neutral500,
    };
}
