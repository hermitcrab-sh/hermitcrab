using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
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

    /// <summary>What fixing the item would do (<c>fix: chezmoi apply → …</c> in the narrow layout), or why it
    /// can't be fixed; null for an item that isn't drifted or missing.</summary>
    [ObservableProperty]
    private string? _fixPath;

    /// <summary>The check's own output for a setting ("got"), else null.</summary>
    public string? CheckOutput => Item is { Kind: ItemKind.Setting } item ? Got(item.Result?.Detail, item.Item.Item.Check) : null;

    /// <summary>Key/value facts, in the design's order: state, kind, os, source, then installed, newest and as of for an
    /// installed package, check, apply, expected, got for a setting, and the last local result for an item that
    /// can't be checked here.</summary>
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
            FixPath = null;
            IsLoadingDiff = false;
            OnPropertyChanged(nameof(Facts));
            OnPropertyChanged(nameof(CheckOutput));
        });

        if (item is not { IsFixable: true, Result: { } result })
        {
            return;
        }

        await LoadFixPathAsync(result, loading.Token).ConfigureAwait(false);
        if (item.Kind != ItemKind.Dotfile || loading.IsCancellationRequested)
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

    // What `f` would do, worked out the same way the fix itself is: "Re-run .chezmoiscripts/run_onchange_…".
    private async Task LoadFixPathAsync(ItemResult result, CancellationToken ct)
    {
        string? path;
        try
        {
            var plan = await new Fixer().PlanAsync([result], workspace.Context, ct).ConfigureAwait(false);
            path = plan.Actions.FirstOrDefault()?.Description ?? plan.Refused.FirstOrDefault()?.Summary;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ct.IsCancellationRequested)
        {
            ui.Post(() => FixPath = path);
        }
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

        if (item.Result?.Version is { } version)
        {
            AddVersions(facts, version);
        }

        if (spec.Kind == ItemKind.Toolchain)
        {
            AddToolchain(facts, spec, item.Result?.Toolchain);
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

    // runtime · installed by · shell, then each other install with how it goes: HermitCrab only ever says so.
    private void AddToolchain(List<(string, string)> facts, SpecItem spec, ToolchainFindings? findings)
    {
        if (RuntimeCatalog.Find(spec.Runtime) is not { } runtime || spec.Via is not { } via)
        {
            return;
        }

        facts.Add(("runtime", $"{runtime.Name} {spec.Version}"));
        var install = runtime.Installer(spec, workspace.Context.Target.Os);
        facts.Add(("installed by", install?.Owner ?? $"{RuntimeCatalog.Describe(via)}, not set up for this OS"));
        AddIf(facts, "shell", install?.Shell);
        foreach (var other in findings?.Others ?? [])
        {
            facts.Add(("also", $"{other.Owner}: {other.What}"));
            facts.Add(("remove", other.Remove));
        }
    }

    // installed · newest · as of: what the package manager said, and how fresh its idea of "newest" is.
    private void AddVersions(List<(string, string)> facts, PackageVersion version)
    {
        facts.Add(("installed", version.UpdatesItself
            ? $"{version.Installed} (as {version.Index} installed it; the app updates itself)"
            : version.Installed));
        facts.Add(("newest", version switch
        {
            { Newest: null, Index: "mise" } => "unknown: mise outdated didn't answer",
            { Newest: null } => $"unknown: no {version.Index} source lists it",
            { UpdateAvailable: true, Pinned: true } => $"{version.Newest} · update available, but it's pinned",
            { UpdateAvailable: true } => $"{version.Newest} · update available",
            _ when version.Newest == version.Installed => $"{version.Newest} · up to date",
            _ => version.Newest!,
        }));
        facts.Add(("as of", version.Index switch
        {
            "Homebrew" when version.IndexUpdatedAt is { } at => $"Homebrew's index from {Format(at)}; brew update refreshes it",
            "Homebrew" => "Homebrew's index as of its last brew update",
            "mise" => "mise outdated, within the version the config asks for",
            var index => $"{index}'s sources, last refresh unknown",
        }));
    }

    // A setting's detail is "$ <check>\n<output>"; "got" is the output alone.
    private static string? Got(string? detail, string? check)
    {
        if (detail is null)
        {
            return null;
        }

        // The detail was made printable when it was stored, so the prefix has to be too, or a check with a tab or an
        // escape in it would never match.
        var prefix = ToolText.Printable($"$ {check}");
        var rest = detail.StartsWith(prefix, StringComparison.Ordinal) ? detail[prefix.Length..] : detail;
        return rest.Trim() is { Length: > 0 } text ? text : null;
    }

    private string When(DateTimeOffset? at) => at is { } t ? " · " + Format(t) : "";

    private string Format(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone).ToString("MMM d HH:mm", CultureInfo.InvariantCulture);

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
