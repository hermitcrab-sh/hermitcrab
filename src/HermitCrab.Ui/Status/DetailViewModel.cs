using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Status;

/// <summary>
/// The detail panes for the selected item (design 2a's <c>[4] &lt;id&gt;</c> and <c>[5] chezmoi diff</c>): its
/// facts, its note, what its check said, and for a drifted or missing dotfile the diff, loaded on demand.
/// Moving the selection cancels a diff still loading, so the pane never shows the previous item's diff.
/// </summary>
public sealed partial class DetailViewModel(Workspace workspace, IUiDispatcher ui, TimeProvider clock) : ObservableObject
{
    private CancellationTokenSource? _loading;

    [ObservableProperty]
    private ItemViewModel? _item;

    /// <summary>The unified diff (<c>-</c> on disk, <c>+</c> after apply), or null.</summary>
    [ObservableProperty]
    private string? _diff;

    [ObservableProperty]
    private bool _isLoadingDiff;

    /// <summary>Key/value facts, in the design's order: state, kind, os, source, then check, apply, expected, got
    /// for a setting, and the last local result for an item that can't be checked here.</summary>
    public IReadOnlyList<(string Key, string Value)> Facts => Item is null ? [] : BuildFacts(Item);

    /// <summary>Show <paramref name="item"/>; returns once its diff (if any) has loaded or been superseded.</summary>
    public async Task ShowAsync(ItemViewModel? item)
    {
        if (_loading is not null)
        {
            await _loading.CancelAsync().ConfigureAwait(false);
        }

        var loading = new CancellationTokenSource();
        _loading = loading;
        ui.Post(() =>
        {
            Item = item;
            Diff = null;
            IsLoadingDiff = false;
            OnPropertyChanged(nameof(Facts));
        });

        if (item is not { Kind: ItemKind.Dotfile, IsFixable: true })
        {
            return;
        }

        ui.Post(() => IsLoadingDiff = true);
        string? diff;
        try
        {
            diff = await ChezmoiBackend.DiffAsync(item.Item, workspace.Context, loading.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (loading.IsCancellationRequested)
        {
            return;   // the selection moved on while this loaded
        }

        ui.Post(() =>
        {
            Diff = diff;
            IsLoadingDiff = false;
        });
    }

    private IReadOnlyList<(string, string)> BuildFacts(ItemViewModel item)
    {
        var spec = item.Item.Item;
        var facts = new List<(string, string)>
        {
            ("state", item.Group?.Label() ?? "not checked"),
            ("kind", item.BackendLabel.Length > 0 ? $"{item.KindLabel} · {item.BackendLabel}" : item.KindLabel),
            ("os", spec.Os.Count == 0 ? "all" : string.Join(", ", spec.Os.Select(Name))),
        };

        if (item.Item.Native is { } native)
        {
            facts.Add(("source", native.Id));
        }

        if (spec.Kind == ItemKind.Setting)
        {
            AddIf(facts, "check", spec.Check);
            AddIf(facts, "apply", spec.Apply);
            AddIf(facts, "expected", spec.Expected);
            AddIf(facts, "got", Got(item.Result?.Detail, spec.Check));
        }

        if (item.Group == DisplayGroup.CantCheck && workspace.LastResult(item.Id) is { State: not ItemState.CantCheckHere } last)
        {
            facts.Add(("last local result", $"{DisplayGroups.For(last.State).Glyph()} {DisplayGroups.For(last.State).Label()}{When(last.At)}"));
        }

        return facts;
    }

    // A setting's detail is "$ <check>\n<output>"; "got" is the output alone.
    private static string? Got(string? detail, string? check)
    {
        if (detail is null)
        {
            return null;
        }

        var prefix = $"$ {check}";
        var rest = detail.StartsWith(prefix, StringComparison.Ordinal) ? detail[prefix.Length..] : detail;
        return rest.Trim() is { Length: > 0 } text ? text : null;
    }

    private string When(DateTimeOffset? at) =>
        at is { } t ? " · " + TimeZoneInfo.ConvertTime(t, clock.LocalTimeZone).ToString("MMM d HH:mm", CultureInfo.InvariantCulture) : "";

    private static void AddIf(List<(string, string)> facts, string key, string? value)
    {
        if (value is { Length: > 0 })
        {
            facts.Add((key, value));
        }
    }

    private static string Name(TargetOs os) => os switch
    {
        TargetOs.MacOS => "macos",
        TargetOs.Windows => "windows",
        _ => "linux",
    };
}
