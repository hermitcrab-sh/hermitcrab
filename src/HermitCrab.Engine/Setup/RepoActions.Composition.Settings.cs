using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    private Task<SetupResult> AddCompositionItemAsync(ItemKind kind, string id, string? note, string? check,
        string? set, string? tweak, int? stage, string? launch, CancellationToken ct) =>
        ChangeCompositionAsync(draft =>
        {
            if (kind is ItemKind.Manual or ItemKind.Wish)
            {
                draft.Add(new(kind == ItemKind.Manual ? "manual" : "wishes", id, OptionalText(note) ?? id));
                return;
            }

            if (kind != ItemKind.Setting || stage is not null || OptionalText(launch) is not null)
            {
                throw new InvalidOperationException("Choose a manual step, wish or setting without a stage or launch command.");
            }

            if (tweak is null)
            {
                var extension = TargetOs == TargetOs.Windows ? ".ps1" : ".sh";
                if (check is null || set is null || !check.EndsWith(extension, StringComparison.Ordinal) ||
                    !set.EndsWith(extension, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Choose check and apply {extension} files under .hermitcrab/settings/.");
                }

                draft.Add(new("settings", id, Platform: RuntimeCatalog.OsName(TargetOs), Check: check, Apply: set, Note: OptionalText(note)));
                return;
            }

            var library = TweakCatalog.LibraryFor(TargetOs, InUse);
            var selected = library.SingleOrDefault(t => t.Id == tweak);
            if (selected is null || selected.Id != id || check?.Trim() != selected.Check.Trim() ||
                set is not null && set.Trim() != selected.Set.Trim() ||
                OptionalText(note) is not null && note != selected.Description && note != selected.Title)
            {
                throw new InvalidOperationException("Choose the original library setting. Custom settings need separate check and apply files.");
            }

            PutChoice(draft, library, selected);
            VerifyChoices(draft, [selected]);
        }, ct);

    private Task<SetupResult> SaveCompositionSettingsAsync(IReadOnlyList<WindowsChoice> choices, CancellationToken ct) =>
        ChangeCompositionAsync(draft =>
        {
            var library = TweakCatalog.LibraryFor(TargetOs.Windows, InUse);
            var slots = new Dictionary<string, Tweak>(StringComparer.Ordinal);
            foreach (var choice in choices)
            {
                var selected = library.SingleOrDefault(t => t.Ref == choice.Pin);
                if (selected is null || !slots.TryAdd(selected.Slot, selected))
                {
                    throw new InvalidOperationException($"Missing or duplicate choice {choice.Pin}. Review the selection again.");
                }

                PutChoice(draft, library, selected);
            }

            VerifyChoices(draft, slots.Values);
        }, ct);

    private void VerifyChoices(CompositionDraft draft, IEnumerable<Tweak> selected)
    {
        var saved = CompositionPreview(draft.Editor.Yaml).Items.ToDictionary(i => i.Key, StringComparer.Ordinal);
        foreach (var tweak in selected)
        {
            var key = ProfileSettings.Field(tweak).Key;
            if (!saved.TryGetValue(key, out var entry) || ProfileSettings.FindTweak(entry, TargetOs, InUse)?.Ref != tweak.Ref)
            {
                throw new InvalidOperationException($"Cannot save {tweak.Ref} unambiguously. Review the choice and its profile.");
            }
        }
    }

    // Resolve scalar choices by type. A custom script or an unknown scalar occupying a
    // known slot protects it from the picker even if its key uses an alias.
    private static bool NamesSlot(ProfileEntry entry, Tweak tweak)
    {
        var id = entry.Key.Split('.', 3)[^1];
        return id.Equals(tweak.Id, StringComparison.OrdinalIgnoreCase) ||
            id.Equals(tweak.Slot, StringComparison.OrdinalIgnoreCase) ||
            $"{tweak.Os}-{id}".Equals(tweak.Slot, StringComparison.OrdinalIgnoreCase) ||
            id.Equals(ProfileSettings.Field(tweak).Id, StringComparison.OrdinalIgnoreCase);
    }

    private void PutChoice(CompositionDraft draft, IReadOnlyList<Tweak> library, Tweak selected)
    {
        var field = ProfileSettings.Field(selected);
        var choices = library.Where(t => t.Slot == selected.Slot).ToList();
        var existing = draft.Preview.Items.Where(i => i.Kind == ItemKind.Setting && choices.Any(t => NamesSlot(i, t))).ToList();
        if (existing.Count == 0)
        {
            draft.Add(field);
        }
        else if (existing is [var entry] && ProfileSettings.FindTweak(entry, TargetOs, InUse) is { } current &&
            current.Slot == selected.Slot && current.Id != selected.Id)
        {
            var (owner, before) = draft.Existing(entry.Key);
            draft.Replace(owner, before, field);
        }
        else
        {
            throw new InvalidOperationException($"Keeping {existing[0].Key}. Review the current choice or custom setting first.");
        }
    }

    private IReadOnlyList<SpecItem> CompositionWindowsSettings()
    {
        if (TargetOs != TargetOs.Windows)
        {
            return [];
        }

        var library = TweakCatalog.LibraryFor(TargetOs, InUse);
        return [.. CompositionPreview(SourceYaml).Items.Where(i => i.Kind == ItemKind.Setting).Select(entry =>
        {
            var tweak = ProfileSettings.FindTweak(entry, TargetOs, InUse);
            var slot = tweak is null ? library.FirstOrDefault(t => NamesSlot(entry, t))?.Slot : null;
            return new SpecItem(slot ?? entry.Key, ItemKind.Setting)
            {
                Os = [TargetOs.Windows],
                Profiles = workspace.Profile is { } name ? [name] : [],
                Tweak = tweak?.Id,
                TweakVersion = tweak?.Version ?? 1,
                Check = tweak?.Check,
                Location = entry.Locations.LastOrDefault(),
            };
        })];
    }

    private bool CanChangeCompositionSetting(SpecItem item, Tweak pin)
    {
        try
        {
            var draft = new CompositionDraft(this);
            var entry = draft.Preview.Items.Single(i => i.Kind == ItemKind.Setting &&
                i.Locations.LastOrDefault() == item.Location && ProfileSettings.FindTweak(i, TargetOs, InUse)?.Ref == pin.Ref);
            _ = draft.Existing(entry.Key);
            return true;
        }
        catch (Exception e) when (EditFailure(e))
        {
            return false;
        }
    }
}
