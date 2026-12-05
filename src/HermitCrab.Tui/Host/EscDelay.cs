namespace HermitCrab.Tui.Host;

/// <summary>
/// How long ncurses waits after an ESC byte to see whether an escape sequence follows: 1000 ms by default, so a lone Esc
/// reached the TUI a second late (docs/consolonia-findings.md, finding 3). Consolonia reads keys through ncurses and
/// doesn't set it, so the host gives the TUI child <c>ESCDELAY=25</c> in its start environment, where ncurses reads it.
/// Workaround for https://github.com/Consolonia/Consolonia/issues/705: this can go once Consolonia sets the delay itself.
/// </summary>
public static class EscDelay
{
    public const string Variable = "ESCDELAY";

    public const string Milliseconds = "25";

    /// <summary>Set beside <see cref="Variable"/> when the host chose the delay, so the child knows it isn't the person's.</summary>
    public const string SetByHostVariable = "HERMITCRAB_SET_ESCDELAY";

    /// <summary>Add the delay to <paramref name="env"/>, the TUI child's start environment, unless the person set
    /// <c>ESCDELAY</c> themselves (<paramref name="own"/>): that's a choice, and the child inherits it as it is.</summary>
    public static void AddTo(IDictionary<string, string> env, string? own)
    {
        if (!string.IsNullOrEmpty(own))
        {
            return;
        }

        env[Variable] = Milliseconds;
        env[SetByHostVariable] = "1";
    }

    /// <summary>In the TUI child, take the host's delay out of .NET's copy of the environment, which everything the TUI
    /// starts gets (installers, the terminal pane's commands), so it doesn't reach them. The native environment keeps it,
    /// and that's the one ncurses reads. A person's own <c>ESCDELAY</c> is left alone.</summary>
    public static void KeepFromCommands()
    {
        if (Environment.GetEnvironmentVariable(SetByHostVariable) == "1")
        {
            Environment.SetEnvironmentVariable(Variable, null);
        }

        Environment.SetEnvironmentVariable(SetByHostVariable, null);
    }
}
