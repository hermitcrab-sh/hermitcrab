using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;

namespace HermitCrab.Ui.Spec;

public sealed partial class ProfilePreviewViewModel
{
    private sealed record Row(ProfileField? Declared, ProfileField? Inherited, string Key, string Label,
        string? Refusal = null, bool HasGroupDeclaration = false);

    private const string FreshPackageWarning = "A fresh override replaces inherited setup and can add the package on other operating systems.";
    private List<Row> _entryRows = [];

    private static string Describe(ProfileField field) => field.IsList ? field.Key
        : field.Via is not null ? $"{field.Key} · {field.Value} via {field.Via}" + (field.Default is null ? "" : $" · default {field.Default}")
        : $"{field.Key} · {field.Value}";

    private void ShowEntries(bool exceptions, int index = 0)
    {
        var draft = _draft!;
        var profile = Preview.SelectedProfile!;
        var owner = exceptions ? profile : Group!;
        var declared = draft.Fields(owner, exceptions);
        _entryRows = [];
        string title;
        if (!exceptions)
        {
            var users = Preview.Profiles.Keys.Where(p => Includes(p, owner));
            title = $"{owner} · Used by {string.Join(", ", users.DefaultIfEmpty("no profiles"))}";
            _entryRows.AddRange(declared.Select(field => new Row(field, null, field.Key, Describe(field))));
        }
        else
        {
            title = $"Exceptions · {profile} · Enter to override";
            var inherited = Preview.Profiles[profile].SelectMany(g => draft.Fields(g).Select(f => (Group: g, Field: f)))
                .ToLookup(item => item.Field.Key);
            var direct = draft.DirectFields(profile).Where(f => f.Section is "apps" or "cli").ToLookup(f => f.Key);
            var excluded = draft.Exclusions(profile);
            foreach (var key in inherited.Select(i => i.Key).Union(declared.Select(f => f.Key)).Union(excluded))
            {
                var replacements = declared.Where(f => f.Key == key).ToList();
                var replacement = replacements.FirstOrDefault() ?? direct[key].FirstOrDefault();
                var applicable = inherited[key].Where(i => i.Field.PackageOs is null || i.Field.PackageOs == Os).ToList();
                var source = applicable.FirstOrDefault().Field;
                var sources = string.Join(", ", applicable.Select(i => $"{i.Group} = {i.Field.Value}"));
                string? refusal = null;
                if (direct.Contains(key))
                {
                    refusal = $"Profile {profile} declares {key} directly. Edit that entry in {SpecLoader.FileName}.";
                }
                else if (replacements.Count > 1 && replacement?.Section is ("apps" or "cli"))
                {
                    refusal = $"Multiple overrides for {key}. Edit them in {SpecLoader.FileName}.";
                }
                else if (replacement?.PackageOs is { } other && other != Os)
                {
                    var name = RuntimeCatalog.DisplayOs(other);
                    refusal = $"Override for {name} only. Switch the preview to {name} to edit it.";
                }
                else if (replacement is null && source is null && inherited.Contains(key))
                {
                    refusal = $"No declaration for {RuntimeCatalog.DisplayOs(Os)}. Switch the preview OS to edit this package.";
                }
                else if (replacement is null && source?.Section is ("apps" or "cli") && applicable.Any(i => i.Field != source))
                {
                    var section = source.Section == "apps" ? "Apps" : "CLI";
                    var conflict = $"Multiple declarations for {RuntimeCatalog.DisplayOs(Os)}.";
                    refusal = excluded.Contains(key) ? "Press x to restore this item before overriding."
                        : inherited[key].Any(i => i.Field.PackageOs is not null)
                            ? $"{conflict} Set an override for {key} with os: {RuntimeCatalog.OsName(Os)} in {SpecLoader.FileName}. Add can include this package on other operating systems."
                            : $"{conflict} Press a Add, choose {section} and enter {source.Id}. {FreshPackageWarning}";
                }

                var label = replacement is null || direct.Contains(key) ? key : $"Override · {Describe(replacement)}";
                if (excluded.Contains(key))
                {
                    label = "Excluded · " + label;
                }

                _entryRows.Add(new(replacement, source, key, $"{label} · {refusal ?? sources}", refusal, inherited.Contains(key)));
            }
        }

        Pick(title, [.. _entryRows.Select(r => r.Label)], _ => EntryAction('e'), index);
        _entries = true;
        _exceptions = exceptions;
        RefreshEditor();
    }

    private void EntryAction(char action)
    {
        var exceptions = _exceptions;
        if (action == 'a')
        {
            AddField(exceptions);
            return;
        }

        if (_entryRows.ElementAtOrDefault(_index) is not { } row)
        {
            Notice = "No entries · a Add";
            return;
        }

        var profile = Preview.SelectedProfile!;
        if (action == 'x' && exceptions)
        {
            // Exclusions apply to the whole key, even when no single OS declaration can be edited.
            if (row.Declared?.Section is ("apps" or "cli") && !_draft!.Exclusions(profile).Contains(row.Key))
            {
                Notice = row.Refusal ?? (row.HasGroupDeclaration
                    ? "Remove the package override before excluding it across all operating systems."
                    : "Only this profile declares the package. Press d to remove it.");
                return;
            }
            Stage(_draft!.Exclude(profile, row.Key), profile);
            ShowEntries(true, _index);
        }
        else if (row.Refusal is { } reason)
        {
            Notice = reason;
        }
        else if (action == 'd')
        {
            if (row.Declared is null)
            {
                Notice = "Inherited · x excludes this item from the profile.";
                return;
            }

            SaveField(exceptions, row.Declared, null);
        }
        else if (action == 'e' && (row.Declared ?? row.Inherited) is { } field)
        {
            if (exceptions && _draft!.Exclusions(profile).Contains(row.Key))
            {
                Notice = "Press x to restore this item before overriding.";
                return;
            }

            EditField(exceptions, row.Declared, field);
        }
    }

    private void SaveField(bool exceptions, ProfileField? before, ProfileField? after)
    {
        var owner = exceptions ? Preview.SelectedProfile! : Group!;
        if (after is { Section: "settings" })
        {
            CheckSlot(_draft!, owner, exceptions, before, after);
        }

        var draft = _draft!.Change(owner, exceptions, before, after);
        Stage(draft, Preview.SelectedProfile, Group);
        ShowEntries(exceptions, after is null ? _index : draft.Fields(owner, exceptions).ToList().FindIndex(f => f.Key == after.Key));
    }

    private void AddField(bool exceptions)
    {
        string[] sections = ["apps", "cli", "toolchains", "settings", "dotfiles", "fonts", "folders", "manual", "wishes"];
        Pick(exceptions ? "New profile override" : $"Add to {Group}",
            ["Apps", "CLI", "Toolchains", "Settings", "Dotfiles", "Fonts", "Folders · Windows", "Tasks · Manual", "Tasks · Wishes"],
            i => EditField(exceptions, null, new(sections[i], "")));
    }

    private void EditField(bool exceptions, ProfileField? before, ProfileField field)
    {
        void Commit(ProfileField result) => SaveField(exceptions, before, result);

        switch (field.Section)
        {
            case "apps" or "cli":
                var warning = exceptions && before is null && field.Id.Length == 0 ? $" · {FreshPackageWarning}" : "";
                Input($"{field.Section} · Package name or ID · /query searches the local catalog{warning}", field.Id, id =>
                {
                    if (!id.StartsWith('/'))
                    {
                        Commit(field with { Id = id });
                        return;
                    }

                    var query = id[1..].Trim();
                    var matches = LibraryLoader.Current.Recipes.SelectMany(r => r.Packages.Select(p =>
                        (Name: $"{r.Title} · {p.Os} · {p.Backend} · {p.Id}", p.Id)))
                        .Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        .Distinct().OrderBy(p => p.Name).ToList();
                    if (matches.Count == 0)
                    {
                        throw new InvalidOperationException("No local matches. Enter a package name or ID directly.");
                    }

                    Pick("Local catalog · select package ID", [.. matches.Select(p => p.Name)],
                        i => Commit(field with { Id = matches[i].Id }));
                });
                break;
            case "fonts" or "dotfiles":
                Input(field.Section == "fonts" ? "File or family under fonts/" : "Path relative to home · e.g. .gitconfig",
                    field.Id, id => Commit(field with { Id = id }));
                break;
            case "folders":
                Choose("Known folder · Windows", WindowsFolders.Names, field.Id, id =>
                    Input(id == "dropbox" ? "Absolute path · Dropbox moves are manual" : "Absolute Windows destination",
                        field.Value, value => Commit(field with { Id = id, Value = value })));
                break;
            case "manual" or "wishes":
                Input($"{field.Section} · Stable task ID", field.Id, id =>
                    Input(field.Section == "manual" ? "Instructions" : "Desired outcome", field.Value,
                        value => Commit(field with { Id = id, Value = value })));
                break;
            case "toolchains":
                Choose("Runtime", [.. RuntimeCatalog.All.Select(r => r.Id)], field.Id, id =>
                {
                    var runtime = RuntimeCatalog.Find(id)!;
                    var installers = Enum.GetValues<ToolchainInstaller>().Where(runtime.Offers).Select(RuntimeCatalog.ViaName).ToList();
                    Choose($"{id} · Installer", installers, field.Via, via =>
                        Input($"{id} via {via} · Versions separated by commas · e.g. {string.Join(", ", runtime.Versions.Take(2))}",
                            field.Value, value =>
                            {
                                var selection = field with { Id = id, Value = value, Via = via, Default = null };
                                if (via == "official")
                                {
                                    Commit(selection);
                                    return;
                                }

                                Choose("Default version", ["No explicit default", .. selection.Versions], field.Default,
                                    version => Commit(selection with { Default = version == "No explicit default" ? null : version }));
                            }));
                });
                break;
            case "settings": Setting(field, Commit, exceptions, before is null); break;
        }
    }

    private void Choose(string label, IReadOnlyList<string> values, string? selected, Action<string> accept) =>
        Pick(label, values, i => accept(values[i]), values.ToList().FindIndex(v => v == selected));

    private void Setting(ProfileField field, Action<ProfileField> commit, bool exceptions, bool adding)
    {
        Choose("Settings · Target OS", ["windows", "macos", "linux"], field.Platform ?? RuntimeCatalog.OsName(Os), platform =>
        {
            var choices = Catalog(platform).Where(t => Choice(t).Id != t.Id).ToList();
            var options = new List<string> { "Typed choice", "Custom scripts", "Search library" };
            options.AddRange(choices.Select(t => $"{t.Title} · {Choice(t).Id} = {Choice(t).Value}"));
            if (platform == "windows" && adding)
            {
                options.Add("Windows recommendations · select from preset");
            }

            Pick($"{platform} · Review definitions before generation",
                options, choice =>
                {
                    if (choice == 2)
                    {
                        SearchSettings(platform, commit);
                        return;
                    }

                    if (choice >= 3 + choices.Count)
                    {
                        Preset(exceptions);
                        return;
                    }

                    if (choice >= 3)
                    {
                        commit(Choice(choices[choice - 3]));
                        return;
                    }

                    Input("Setting key", field.Id, id =>
                    {
                        if (choice == 0)
                        {
                            Input("Choice · boolean, number or text · quote numeric strings", field.Check is null ? field.Value : "",
                                text => commit(new("settings", id, text, platform)));
                            return;
                        }

                        const string directory = ".hermitcrab/settings/";
                        Input("Check script under " + directory, field.Check ?? directory, check =>
                            Input("Apply script under " + directory, field.Apply ?? directory, apply =>
                                Input("Optional note", field.Note ?? "", note =>
                                    commit(new("settings", id, Platform: platform, Check: check, Apply: apply, Note: note)))));
                    });
                }, field.Check is null ? 0 : 1);
        });
    }
}
