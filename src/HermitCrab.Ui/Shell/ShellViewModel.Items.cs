using CommunityToolkit.Mvvm.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>The Enter menu on a package or toolchain, and the questions asked before an item leaves the spec or is
/// uninstalled. Nothing here uninstalls anything: <see cref="Uninstall"/> hands a plan to the host only after the person
/// picked it for one item and said yes.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Takes an item out of the spec repo and loads it again; nothing on the machine changes. Null when the host can't.</summary>
    public Func<CatalogItem, Task>? RemoveItem { get; set; }

    /// <summary>Uninstalls in the plain terminal: the host closes the TUI, runs the plan's commands there, where a
    /// password prompt can reach the person, and comes back. Null when the host can't. Only <see cref="AskUninstall"/>'s
    /// yes calls it.</summary>
    public Action<UninstallPlan>? Uninstall { get; set; }

    /// <summary>The open Enter menu, or null.</summary>
    public ItemMenuViewModel? Menu { get; private set; }

    /// <summary>The open yes-or-no, or null.</summary>
    public Question? Question { get; private set; }

    /// <summary>What the Enter menu offers for <paramref name="item"/>, in its state: install or fix only when it's
    /// missing or drifted and the fix's plan has actions, check again unless a check is running, uninstall only when it's seen installed and the host
    /// can, remove when the host can. No "update": a fix never updates (the Brewfile's script runs
    /// <c>brew bundle --no-upgrade</c>), and HermitCrab has no other way to.</summary>
    public IReadOnlyList<MenuAction> ActionsFor(ItemViewModel item)
    {
        var s = Status;
        var actions = new List<MenuAction>();
        // Only a fix the plan has worked out: one it refuses (no script installs it) or is still working out does
        // nothing yet, and pane [4]'s fix line says which.
        var planned = s.Detail.Item == item && s.Detail.FixActions is { Count: > 0 };
        if (item.IsFixable && planned)
        {
            var how = s.Detail.Item == item && s.Detail.FixPath is { } path ? path : "through chezmoi apply";
            actions.Add(new("f", $"{(item.Result?.State == ItemState.Missing ? "Install" : "Fix")} · {how}", () => s.FixItemsAsync([item])));
            actions.Add(new("d", "Dry run · what the fix would do, into the Log", () => s.DryRunItemsAsync([item])));
        }

        if (!s.IsChecking)
        {
            actions.Add(new("r", "Check it again", () => s.CheckAsync([item])));
        }

        if (s.Detail.Item == item && s.Detail.Pages.Page is { } page)
        {
            actions.Add(new("o", $"Open its page · {page}", s.OpenPageAsync));
        }

        if (Uninstall is not null && Uninstalls.For(item.Item, item.Result, s.Os) is { } plan)
        {
            actions.Add(new("u", "Uninstall…", () => Do(() => AskUninstall(item, plan))));
        }

        if (RemoveItem is not null)
        {
            actions.Add(new("del", "Remove from the spec…", () => Do(() => AskRemove(item))));
        }

        return actions;
    }

    private void OpenMenu(ItemViewModel item)
    {
        Menu = new ItemMenuViewModel(item, ActionsFor(item));
        OnPropertyChanged(nameof(Menu));
        Open(Overlay.Menu);
    }

    private Task MenuKey(KeyPress key)
    {
        var menu = Menu!;
        switch (key)
        {
            case { Key: KeyName.Escape }:
                return Close();
            case { Char: 'j' } or { Key: KeyName.Down }:
                menu.Move(1);
                return Task.CompletedTask;
            case { Char: 'k' } or { Key: KeyName.Up }:
                menu.Move(-1);
                return Task.CompletedTask;
            case { Key: KeyName.Enter }:
                return RunMenu(menu.Selected);
            case { Key: KeyName.Delete or KeyName.Backspace }:
                return RunMenu(menu.Actions.FirstOrDefault(a => a.Key == "del"));
            case { Char: { } c }:
                return RunMenu(menu.For(c));
            default:
                return Task.CompletedTask;
        }
    }

    private Task RunMenu(MenuAction? action)
    {
        if (action is null)
        {
            return Task.CompletedTask;
        }

        _ = Close();
        return Guard(action.Run);
    }

    /// <summary>Ask before taking <paramref name="item"/> out of the spec, saying plainly that nothing on this machine
    /// changes. <paramref name="afterUninstall"/>: the person has just uninstalled it, and keeping it in the spec means
    /// the next apply installs it again.</summary>
    public void AskRemove(ItemViewModel item, bool afterUninstall = false)
    {
        if (RemoveItem is not { } remove)
        {
            return;
        }

        var here = MachineName(Status.Os);
        string stays = item.Kind switch
        {
            ItemKind.Package or ItemKind.Toolchain => $"It stays installed on {here}; HermitCrab just stops managing it.",
            ItemKind.Dotfile => $"~/{item.Item.Native?.Id ?? item.Id} stays on {here} as it is; chezmoi just stops managing it (chezmoi forget).",
            ItemKind.Setting => $"The setting stays as it is on {here}; HermitCrab just stops checking it.",
            _ => $"Nothing on {here} changes; HermitCrab just stops listing it.",
        };
        List<string> lines = afterUninstall
            ? [$"You uninstalled {item.Id}, but it's still in your spec, so the next apply would install it again.", "Removing it from the spec changes nothing else."]
            : [stays];
        lines.Add("The change stays in the repo, uncommitted, until you save it.");
        Ask(new Question(afterUninstall ? $"Also remove {item.Id} from the spec?" : $"Remove {item.Id} from your spec?", lines, "remove",
            () => remove(item.Item)));
    }

    /// <summary>Show exactly what uninstalling <paramref name="item"/> runs, and run it only on a yes. Where there's no
    /// safe single command, show the steps and run nothing.</summary>
    private void AskUninstall(ItemViewModel item, UninstallPlan plan)
    {
        if (!plan.CanRun)
        {
            Ask(new Question($"Uninstall {item.Id} yourself", [plan.What, "HermitCrab has no single safe command for this, so it runs nothing. The steps:", .. Steps(plan.ManualSteps)], null, null)
            {
                Link = plan.Link,
            });
            return;
        }

        var hand = Uninstall!;
        Ask(new Question($"Uninstall {item.Id}?",
            [plan.What, .. plan.Notes, "HermitCrab leaves this screen, runs these in the terminal, where a password prompt can reach you, then comes back:"],
            "uninstall", () => Do(() => hand(plan)))
        {
            Commands = [.. plan.Commands.Select(c => c.Display)],
        });
    }

    private static IEnumerable<string> Steps(string? steps) =>
        (steps ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void Ask(Question question)
    {
        Question = question;
        OnPropertyChanged(nameof(Question));
        Open(Overlay.Question);
    }

    /// <summary>A click on a menu row: run it, as ↵ does on the selected row.</summary>
    [RelayCommand]
    private Task RunMenuRowAsync() => Menu is { } menu ? RunMenu(menu.Selected) : Task.CompletedTask;

    /// <summary>The question's yes button: as y.</summary>
    [RelayCommand]
    private Task AnswerYesAsync() => Question is null ? Task.CompletedTask : QuestionKey(KeyPress.Of('y'));

    /// <summary>The question's no button: as n.</summary>
    [RelayCommand]
    private Task AnswerNoAsync() => Question is null ? Task.CompletedTask : QuestionKey(KeyPress.Of('n'));

    // No is the default: only y says yes.
    private Task QuestionKey(KeyPress key)
    {
        var question = Question!;
        switch (key)
        {
            case { Char: 'y' or 'Y' } when question.OnYes is { } yes:
                _ = Close();
                return Guard(yes);
            case { Char: 'n' or 'N' } or { Key: KeyName.Escape or KeyName.Enter }:
                _ = Close();
                if (question.OnYes is not null)
                {
                    Status.Message = "Nothing changed.";
                }

                return Task.CompletedTask;
            default:
                return Task.CompletedTask;
        }
    }

    private static string MachineName(TargetOs os) => os switch
    {
        TargetOs.MacOS => "this Mac",
        TargetOs.Windows => "this PC",
        _ => "this machine",
    };
}
