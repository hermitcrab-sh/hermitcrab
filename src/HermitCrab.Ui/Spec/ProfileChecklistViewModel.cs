using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Spec;

public sealed record ProfileChecklistRow(string Text, ProfileChecklistItem? Item = null, bool Heading = false, bool Diagnostic = false);

public sealed class ProfileChecklistViewModel : ObservableObject
{
    private ProfileChecklist? _list;
    private string _message = "";

    public static async Task<ProfileChecklistViewModel> OpenAsync(ITransport transport, string source, string profile)
    {
        try
        {
            return new(await ProfileChecklist.OpenAsync(transport, source, profile));
        }
        catch (Exception ex)
        {
            return new(ex.Message);
        }
    }

    private ProfileChecklistViewModel(ProfileChecklist list)
    {
        _list = list;
        Rows = Render(list);
    }

    private ProfileChecklistViewModel(string error)
    {
        Rows = [new(ToolText.Detail(error), Diagnostic: true)];
    }

    public IReadOnlyList<ProfileChecklistRow> Rows { get; private set; }
    public bool Busy { get; private set; }

    public string Machine => _list is { } list
        ? ToolText.Line($"{list.Target.Hostname} · {list.Target.Os} · Active {list.ActiveProfile ?? "none"}")
        : "Could not open tasks";

    public string Summary => _list is { } list
        ? ToolText.Line($"{list.Completed}/{list.Items.Count} done · {(list.CanEdit ? "Tasks" : "Read only")} · {list.Preview.SelectedProfile ?? "none"}")
        : "Read only";

    public string Hints => _list?.CanEdit == true
        ? "↑↓ move · Space toggle · Esc back"
        : "↑↓ move · Esc back";

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public async Task ToggleAsync(int index)
    {
        if (Busy || _list is not { CanEdit: true } list || Rows.ElementAtOrDefault(index)?.Item is not { } item)
        {
            return;
        }

        Busy = true;
        Message = "Saving…";
        try
        {
            _list = await list.SetAsync(item.Entry.Key, !item.Done);
            Rows = Render(_list);
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(Summary));
            Message = ToolText.Line($"{(item.Done ? "Reopened" : "Completed")} {item.Entry.Key}");
        }
        catch (Exception ex)
        {
            Message = ToolText.Line($"Save failed · {ex.Message}");
        }
        finally
        {
            Busy = false;
        }
    }

    private static List<ProfileChecklistRow> Render(ProfileChecklist list)
    {
        var rows = new List<ProfileChecklistRow>();
        if (list.Problem is { } problem)
        {
            rows.Add(new(ToolText.Detail(problem), Diagnostic: true));
        }

        foreach (var diagnostic in list.Preview.Diagnostics)
        {
            rows.Add(new(ToolText.Detail(diagnostic.ToString()), Diagnostic: true));
        }

        if (list.Groups.Count == 0)
        {
            rows.Add(new("No tasks in this profile."));
        }

        foreach (var group in list.Groups)
        {
            rows.Add(new(ToolText.Line($"{group.Name} · {group.Completed}/{group.Items.Count}"), Heading: true));
            foreach (var item in group.Items)
            {
                var origin = item.Origin.Length == 0 ? "" : $"\n    {item.Origin}";
                var date = item.Tick?.On is { } on ? FormattableString.Invariant($" · {on:yyyy-MM-dd}") : "";
                rows.Add(new(ToolText.Printable($"[{(item.Done ? 'x' : ' ')}] {item.Entry.Key}{date}\n    {item.Entry.Value}{origin}"), item));
            }
        }

        return rows;
    }
}
