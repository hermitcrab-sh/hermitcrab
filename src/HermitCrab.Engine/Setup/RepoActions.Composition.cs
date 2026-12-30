using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    public bool IsComposition => workspace.CompositionYaml is not null;
    public string? EditGroup { get; set; }

    private const string LegacyOperation = "This operation edits legacy files. Edit the declarations in hermitcrab.yaml instead.";
    private static SetupResult LegacyOnly() => new(LegacyOperation);

    private static bool EditFailure(Exception e) => e is InvalidOperationException or IOException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private string SourceYaml => workspace.CompositionYaml ??
        throw new InvalidOperationException("Open a composable file first.");

    private ProfilePreview CompositionPreview(string yaml) =>
        ProfileComposer.Preview(yaml, ProfileComposer.IsFlat(yaml) ? ProfileComposer.FlatProfile : workspace.Profile, TargetOs);

    // Start from the exact text that populated the picker. Generated entries can combine
    // several declarations or include defaults absent from the original.
    private readonly record struct FieldOwner(string Name, bool Direct = false);

    private sealed class CompositionDraft
    {
        private readonly bool _flat;
        private readonly string? _group;
        private readonly IReadOnlyList<string> _included;

        public ProfileEditor Editor { get; private set; }
        public ProfilePreview Preview { get; }

        public CompositionDraft(RepoActions actions)
        {
            var yaml = actions.SourceYaml;
            Editor = new(yaml);
            Preview = actions.CompositionPreview(yaml);
            _flat = ProfileComposer.IsFlat(yaml);
            if (!_flat && actions.SettingsProfile is null && Preview.Profiles.Count > 1)
            {
                throw new InvalidOperationException("Select a profile first.");
            }
            _group = _flat ? ProfileComposer.FlatGroup : actions.EditGroup;
            _included = _flat ? [ProfileComposer.FlatGroup] :
                Preview.SelectedProfile is { } profile && Preview.Profiles.TryGetValue(profile, out var groups)
                    ? [.. groups.Distinct(StringComparer.Ordinal)] : [];
            if (Preview.SelectedProfile is null || _group is not null && !_included.Contains(_group, StringComparer.Ordinal))
            {
                throw new InvalidOperationException("Choose a group included by the selected profile.");
            }
        }

        private FieldOwner Destination => _included.Count == 0 ? new(Preview.SelectedProfile!, Direct: true) :
            new(_group ?? (_included.Count == 1 ? _included[0] :
                throw new InvalidOperationException("Choose a group for the new entry first.")));

        public (FieldOwner Owner, ProfileField Field) Existing(string key)
        {
            var entry = Preview.Items.SingleOrDefault(i => i.Key == key);
            if (!_flat && entry is not null &&
                Editor.DirectFields(Preview.SelectedProfile!).Where(f => f.Key == key).ToArray() is [var local])
            {
                return (new FieldOwner(Preview.SelectedProfile!, Direct: true), local);
            }
            if (entry is null || entry.Override is not null)
            {
                throw new InvalidOperationException($"Cannot edit {key} here. Check the selected profile and its overrides.");
            }

            var owners = entry.Groups.Where(g => _group is null || g == _group).Distinct(StringComparer.Ordinal).ToList();
            if (owners.Count != 1 || Editor.Fields(owners[0]).Where(f => f.Key == key).ToArray() is not [var field])
            {
                throw new InvalidOperationException($"Choose a single group declaring {key}. Check for duplicate entries.");
            }

            return (new FieldOwner(owners[0]), field);
        }

        private void CheckNew(string key)
        {
            if (Preview.Items.Any(i => i.Key == key) ||
                !_flat && Preview.SelectedProfile is { } profile && Editor.Exclusions(profile).Contains(key))
            {
                throw new InvalidOperationException($"{key} is already configured or excluded. Review it before adding.");
            }
        }

        public void Add(ProfileField field)
        {
            CheckNew(field.Key);
            Change(Destination, null, field);
        }

        private void Change(FieldOwner owner, ProfileField? before, ProfileField? after) =>
            Editor = owner.Direct ? Editor.ChangeDirect(owner.Name, before, after) :
                Editor.Change(owner.Name, false, before, after);

        public void Replace(FieldOwner owner, ProfileField before, ProfileField? after)
        {
            if (after is not null && before.Key != after.Key)
            {
                CheckNew(after.Key);
            }

            if (before != after)
            {
                Change(owner, before, after);
            }
        }

        public void Remove(CatalogItem item)
        {
            var (owner, field) = Existing(item.Id);
            Replace(owner, field, null);
        }
    }

    private async Task<SetupResult> ChangeCompositionAsync(Action<CompositionDraft> change, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var draft = new CompositionDraft(this);
            change(draft);
            return await SaveDraftAsync(draft, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (EditFailure(e))
        {
            return new SetupResult(e.Message);
        }
    }

    private async Task<SetupResult> SaveDraftAsync(CompositionDraft draft, CancellationToken ct)
    {
        var original = workspace.CompositionIsFresh ? null : SourceYaml;
        await draft.Editor.SaveAsync(Context.Transport, Context.SourceDirectory, original, ct).ConfigureAwait(false);
        return new SetupResult(null, draft.Editor.Yaml == original ? "Nothing changed."
            : $"Saved {SpecLoader.FileName}. Nothing applied.");
    }

    public ProfileField? ProfileToolchain(string runtime)
    {
        if (!IsComposition)
        {
            return null;
        }

        try
        {
            return new CompositionDraft(this).Existing($"toolchains.{runtime}").Field;
        }
        catch (Exception e) when (EditFailure(e))
        {
            return null;
        }
    }

    private static ProfileField ToolchainField(string runtime, ToolchainInstaller via, string versions, string? preferred) =>
        new("toolchains", runtime, string.Join(", ", versions.Split(',', StringSplitOptions.TrimEntries)),
            Via: RuntimeCatalog.ViaName(via), Default: string.IsNullOrWhiteSpace(preferred) ? null : preferred.Trim());

    public Task<SetupResult> SaveProfileToolchainAsync(string runtime, ToolchainInstaller via, string versions,
        string? preferred, string? originalRuntime = null, CancellationToken ct = default) =>
        ChangeCompositionAsync(draft =>
        {
            var next = ToolchainField(runtime, via, versions, preferred);
            if (originalRuntime is null)
            {
                draft.Add(next);
            }
            else
            {
                var (owner, field) = draft.Existing($"toolchains.{originalRuntime}");
                draft.Replace(owner, field, next);
            }
        }, ct);
}
