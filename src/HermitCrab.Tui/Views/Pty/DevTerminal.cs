namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// The developer-only switch for the terminal-in-a-pane spike: <c>HERMITCRAB_DEV_TERMINAL=1</c> adds
/// "Run in pane" entries to the <c>^p</c> palette. Without it nothing here is reachable, and the TUI is unchanged.
/// </summary>
internal static class DevTerminal
{
    public const string Variable = "HERMITCRAB_DEV_TERMINAL";

    public static bool IsOn => Environment.GetEnvironmentVariable(Variable) == "1";
}
