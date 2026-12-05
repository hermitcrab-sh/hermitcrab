using HermitCrab.Ui.Shell;
using XTerm.Input;
using XKey = XTerm.Input.Key;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// A key, as the shell's key routing hands it over (<see cref="KeyPress"/>, after <c>KeyTranslator</c> and the
/// leaked-escape filter), as the bytes a terminal sends for it. XTerm.NET encodes them, so the cursor keys follow
/// the program's application-cursor mode.
///
/// <para>Spike limits: <see cref="KeyPress"/> carries Ctrl and Shift but not Alt, and names no function keys, Insert
/// or the keypad, so those don't reach the program.</para>
/// </summary>
internal static class TerminalKeys
{
    public static string Encode(XTerm.Terminal terminal, KeyPress key)
    {
        var modifiers = (key.Ctrl ? KeyModifiers.Control : KeyModifiers.None) | (key.Shift ? KeyModifiers.Shift : KeyModifiers.None);
        if (key.Char is { } c)
        {
            return terminal.GenerateCharInput(c, key.Ctrl ? KeyModifiers.Control : KeyModifiers.None);
        }

        XKey? named = key.Key switch
        {
            KeyName.Enter => XKey.Enter,
            KeyName.Tab => XKey.Tab,
            KeyName.Backspace => XKey.Backspace,
            KeyName.Escape => XKey.Escape,
            KeyName.Up => XKey.UpArrow,
            KeyName.Down => XKey.DownArrow,
            KeyName.Left => XKey.LeftArrow,
            KeyName.Right => XKey.RightArrow,
            KeyName.Home => XKey.Home,
            KeyName.End => XKey.End,
            KeyName.PageUp => XKey.PageUp,
            KeyName.PageDown => XKey.PageDown,
            KeyName.Delete => XKey.Delete,
            _ => null,
        };
        return named is { } k ? terminal.GenerateKeyInput(k, modifiers) : "";
    }
}
