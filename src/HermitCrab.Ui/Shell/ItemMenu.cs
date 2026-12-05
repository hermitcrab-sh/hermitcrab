using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>One line of the Enter menu: its key, what it does, and the work.</summary>
public sealed record MenuAction(string Key, string Label, Func<Task> Run);

/// <summary>The Enter menu on a package or toolchain: what can be done with it in its state, each with a key. ↑↓ and
/// j/k choose, ↵ or an action's key runs it, esc closes it (<see cref="ShellViewModel"/>).</summary>
public sealed partial class ItemMenuViewModel(ItemViewModel item, IReadOnlyList<MenuAction> actions) : ObservableObject
{
    public ItemViewModel Item { get; } = item;

    public IReadOnlyList<MenuAction> Actions { get; } = actions;

    [ObservableProperty]
    private int _selectedIndex;

    public MenuAction? Selected => SelectedIndex >= 0 && SelectedIndex < Actions.Count ? Actions[SelectedIndex] : null;

    public void Move(int step) => SelectedIndex = Math.Clamp(SelectedIndex + step, 0, Math.Max(0, Actions.Count - 1));

    /// <summary>The action whose key is <paramref name="key"/>, or null.</summary>
    public MenuAction? For(char key) => Actions.FirstOrDefault(a => a.Key.Length == 1 && a.Key[0] == key);
}

/// <summary>A yes or no the person answers before something changes the repo or the machine. No is the default: ↵, n
/// and esc all answer it; only y says yes. With no <see cref="Yes"/> there's nothing to say yes to, only to read (an
/// uninstall HermitCrab leaves to the person).</summary>
/// <param name="Title">The question: <c>Remove ripgrep from your spec?</c></param>
/// <param name="Lines">What will and won't happen, in plain words.</param>
/// <param name="Yes">The yes button's label (<c>remove</c>, <c>uninstall</c>); null for none.</param>
/// <param name="OnYes">What y does.</param>
public sealed record Question(string Title, IReadOnlyList<string> Lines, string? Yes, Func<Task>? OnYes)
{
    /// <summary>The exact commands a yes runs, shown as they'll be typed.</summary>
    public IReadOnlyList<string> Commands { get; init; } = [];

    /// <summary>Where to read more, for steps the person takes themselves.</summary>
    public string? Link { get; init; }
}
