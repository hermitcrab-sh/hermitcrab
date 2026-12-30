using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Spec;

public sealed partial class ProfilePreviewViewModel
{
    private Action<int>? _toggle;

    private static ProfileField Choice(Tweak tweak) => tweak.Id switch
    {
        "windows-file-extensions-shown" => new("settings", "show-file-extensions", "true", "windows"),
        "windows-file-extensions-hidden" => new("settings", "show-file-extensions", "false", "windows"),
        "windows-advertising-id-off" => new("settings", "advertising-id", "false", "windows"),
        "finder-appleshowallfiles" => new("settings", "show-hidden-files", "true", "macos"),
        _ => new("settings", tweak.Id, "true", tweak.Os),
    };

    private static IReadOnlyList<Tweak> Catalog(string platform) =>
        TweakCatalog.LibraryFor(Enum.Parse<TargetOs>(platform, true), LibraryLoader.Current);

    private static string Slot(ProfileField field, IReadOnlyList<Tweak> library) =>
        library.FirstOrDefault(t => t.Id == field.Id || t.Slot == field.Id || Choice(t).Id == field.Id)?.Slot ?? field.Id;

    private static string Approval(Tweak tweak) => tweak.MachineSlot is not null ? "Administrator approval · "
        : tweak.ByHand is not null ? "Manual · " : "";

    private static void CheckSlot(ProfileEditor draft, string owner, bool exceptions, ProfileField? before, ProfileField after)
    {
        var library = Catalog(after.Platform!);
        var slot = Slot(after, library);
        var conflict = draft.Fields(owner, exceptions).FirstOrDefault(f => f.Platform == after.Platform &&
            f != before && Slot(f, library) == slot);
        if (conflict is not null)
        {
            throw new InvalidOperationException($"Already configured by {conflict.Key}. Edit that choice first.");
        }
    }

    private void SearchSettings(string platform, Action<ProfileField> commit)
    {
        Input("Search the settings library · Enter lists all", "", query =>
        {
            var matches = Catalog(platform).Where(t => TweakCatalog.Matches(t, query) ||
                t.Id.Contains(query, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Title).ToList();
            if (matches.Count == 0)
            {
                throw new InvalidOperationException("No matching settings. Try another search.");
            }

            Pick("Library · Review before generation", [.. matches.Select(t => $"{Approval(t)}{t.Title} · {t.Id}")],
                i => commit(Choice(matches[i])));
        });
    }

    private void Preset(bool exceptions)
    {
        var library = Catalog("windows");
        var preset = WindowsPreset.From(WindowsRecommendations.For(LibraryLoader.Current));
        var choices = preset.Ids.Select(id => library.FirstOrDefault(t => t.Id == id)
            ?? throw new InvalidOperationException($"Preset needs missing setting {id}.")).ToList();
        var selected = new HashSet<int>();
        var owner = exceptions ? Preview.SelectedProfile! : Group!;
        var existing = _draft!.Fields(owner, exceptions).Where(f => f.Platform == "windows")
            .Select(f => Slot(f, library)).ToHashSet(StringComparer.Ordinal);

        void Draw(int index)
        {
            Pick($"Windows recommendations · {selected.Count} selected",
                [.. choices.Select((t, i) => (existing.Contains(t.Slot) ? "[set] " : selected.Contains(i) ? "[x] " : "[ ] ") +
                    Approval(t) + t.Title)], _ =>
                {
                    if (selected.Count == 0)
                    {
                        throw new InvalidOperationException("Use Space to select individual recommendations.");
                    }

                    var draft = _draft!;
                    foreach (var at in selected.Order())
                    {
                        var field = Choice(choices[at]);
                        CheckSlot(draft, owner, exceptions, null, field);
                        draft = draft.Change(owner, exceptions, null, field);
                    }

                    Stage(draft, Preview.SelectedProfile, Group);
                    ShowEntries(exceptions);
                }, index);
            _toggle = i =>
            {
                if (existing.Contains(choices[i].Slot))
                {
                    throw new InvalidOperationException("This setting is already configured. Edit it separately.");
                }

                if (!selected.Add(i))
                {
                    selected.Remove(i);
                }

                Draw(i);
            };
            RefreshEditor();
        }

        Draw(0);
    }

    private static IEnumerable<PreviewLine> SettingReview(ProfileEditor draft, ProfilePreview preview)
    {
        var settings = preview.Groups.SelectMany(g => draft.Fields(g))
            .Concat(preview.Profiles.Keys.SelectMany(draft.DirectFields))
            .Concat(preview.Profiles.Keys.SelectMany(p => draft.Fields(p, true)))
            .Where(f => f.Platform is not null).Distinct().ToList();
        if (settings.Any(s => s.Platform == "windows"))
        {
            foreach (var note in WindowsRecommendations.Notes)
            {
                yield return new(note);
            }
        }

        foreach (var field in settings)
        {
            if (field.Check is not null)
            {
                yield return new($"{field.Key} · Review scripts · {field.Check} → {field.Apply}");
                continue;
            }

            var tweak = Catalog(field.Platform!).FirstOrDefault(t => t.Id == field.Id ||
                Choice(t) is var choice && choice.Id == field.Id && choice.Value == field.Value ||
                t.Slot == field.Id && t.Choice == field.Value);
            yield return new(tweak is null ? $"{field.Key} · Verify choice and pin before generation."
                : $"{Approval(tweak)}{tweak.Title} · Library {tweak.Ref} · Review pin before generation.", Diagnostic: tweak?.MachineSlot is not null);
        }
    }
}
