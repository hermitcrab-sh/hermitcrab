using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>What removing a setting does with its chezmoi script (<see cref="RepoActions.ScriptOnRemove"/>).</summary>
/// <param name="Script">The script its <c>apply</c> names, as the spec writes it.</param>
/// <param name="Goes">It's taken out with the setting.</param>
/// <param name="UsedBy">The other items that name it too; it stays for them.</param>
/// <param name="Changed">It's where HermitCrab writes the setting's script and nothing else names it, but it isn't one
/// HermitCrab writes: it was changed, or it's the person's own. It stays.</param>
/// <param name="Missing">The repo hasn't got it, so there's nothing to take out or keep.</param>
/// <param name="Seen">What it held when this was worked out, for the removal to see it's still that.</param>
/// <param name="Unreadable">It's where HermitCrab writes the setting's script, but it couldn't be read, so what it holds
/// isn't known. It stays.</param>
public sealed record SettingScriptFate(string Script, bool Goes, IReadOnlyList<string> UsedBy, bool Changed = false, bool Missing = false, string? Seen = null,
    bool Unreadable = false);

public sealed partial class RepoActions
{
    /// <summary>
    /// Take <paramref name="item"/> out of the spec repo, the counterpart of the adds: its entry in <c>hermitcrab.yaml</c>,
    /// and what stands for it in the repo's other files.
    /// <list type="bullet">
    /// <item>A package: its line in the Brewfile or a profile's, its resource in the WinGet configuration or a profile's,
    /// or its <c>[tools]</c> entry in mise's config (in its source, which chezmoi names).</item>
    /// <item>A toolchain: its mise entry or WinGet resource when nothing left in the spec stands for that too, and the
    /// chezmoi scripts its installer wrote when no toolchain left uses them. The tool an installer runs (fnm, mise) stays in
    /// the package file: something else may use it.</item>
    /// <item>A dotfile: <c>chezmoi forget</c>, which takes it out of the source and leaves the file where it is.</item>
    /// <item>A font: its files in <c>fonts/</c>, and the scripts that install fonts when it was the last one.</item>
    /// <item>A setting: its entry, and its chezmoi script when that's where HermitCrab writes it, no item left names it, and
    /// it holds what HermitCrab writes for a setting (<see cref="ScriptOnRemove"/>), since chezmoi would otherwise go on
    /// running it. A script elsewhere, shared, or changed stays.</item>
    /// <item>A manual step or wish: just its entry.</item>
    /// </list>
    /// Removing never uninstalls or takes anything off the machine ("Nothing is removed automatically", and "Removing and
    /// uninstalling", in how-it-works). Every file is worked
    /// out and read back before any is written, and what can't be taken out cleanly is refused. Nothing is committed.
    /// A package linked to another OS's (<see cref="CatalogItem.Linked"/>) goes on its own, the other staying unlinked.
    /// </summary>
    public Task<SetupResult> RemoveAsync(CatalogItem item, CancellationToken ct = default) => RemoveAsync(item, false, null, ct);

    /// <summary><see cref="RemoveAsync(CatalogItem, CancellationToken)"/>, saying what happens to the other OS's package
    /// a package is linked to: with <paramref name="withLinked"/> it goes too, from its own file and the spec, in the same
    /// all-or-nothing write; without, it stays, and the link comes off the Brewfile line when that's the one staying.</summary>
    public Task<SetupResult> RemoveAsync(CatalogItem item, bool withLinked, CancellationToken ct = default) => RemoveAsync(item, withLinked, null, ct);

    /// <summary><see cref="RemoveAsync(CatalogItem, CancellationToken)"/> for a setting whose question said what happens to
    /// its script (<paramref name="asked"/>, from <see cref="ScriptOnRemoveAsync"/>): the script goes only when it still
    /// would and still holds what the question saw. Anything that changed since keeps it.</summary>
    public Task<SetupResult> RemoveAsync(CatalogItem item, SettingScriptFate? asked, CancellationToken ct = default) => RemoveAsync(item, false, asked, ct);

    private async Task<SetupResult> RemoveAsync(CatalogItem item, bool withLinked, SettingScriptFate? asked, CancellationToken ct)
    {
        if (IsComposition)
        {
            return await ChangeCompositionAsync(d => d.Remove(item), ct).ConfigureAwait(false);
        }

        if (!item.InSpec && item.Native is null)
        {
            return new SetupResult($"{item.Id} isn't in the spec repo.");
        }

        var linked = item.Kind == ItemKind.Package ? item.Linked : null;
        IReadOnlyList<CatalogItem> going = withLinked && linked is not null ? [item, linked] : [item];
        var specPath = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        string? spec = null;
        IReadOnlyList<SpecItem> remaining;
        foreach (var each in going.Where(i => i.InSpec))
        {
            if ((spec ?? await Context.Transport.ReadFileAsync(specPath, ct).ConfigureAwait(false)) is not { } yaml)
            {
                return new SetupResult($"There's no {SpecLoader.FileName} in the spec repo.");
            }

            var (text, problem) = WithoutSpecItem(yaml, each.Id);
            if (problem is not null)
            {
                return new SetupResult(problem);
            }

            spec = text!;
        }

        remaining = spec is not null
            ? SpecLoader.Parse(spec, specPath).Spec!.Items
            : [.. workspace.AllItems.Where(i => i.InSpec && !going.Contains(i)).Select(i => i.Item)];

        foreach (var each in going)
        {
            if (NeededBy(each, remaining) is { Count: > 0 } dependents)
            {
                return new SetupResult(NeededProblem(each, dependents));
            }
        }

        var removal = new Removal();
        foreach (var each in going)
        {
            var trouble = each.Kind switch
            {
                ItemKind.Package when each.Native is { } native =>
                    await TakeOutAsync(each.Item.Backend, native.File, native.Id, each.Id, removal, ct).ConfigureAwait(false),
                ItemKind.Toolchain => await TakeOutToolchainAsync(each, remaining, removal, ct).ConfigureAwait(false),
                _ => null,
            };
            if (trouble is not null)
            {
                return new SetupResult(trouble);
            }
        }

        string? settingScript = null;
        if (item.Kind == ItemKind.Setting
            && await ReadScriptOnRemoveAsync(item.Item, remaining, path => Context.Transport.ReadFileAsync(RepoPath(path), ct), InUse).ConfigureAwait(false) is { } fate)
        {
            var scriptFile = RepoPath(ChezmoiScript.ApplyPath(fate.Script));
            if (fate.Goes && asked is not null && (!asked.Goes || asked.Seen != fate.Seen))
            {
                removal.Notes.Add($"Its script {fate.Script} stays in the repo: it changed after you were asked. {StillRuns}");
            }
            else if (fate.Goes)
            {
                removal.Deletes.Add(scriptFile);
                settingScript = fate.Script;
            }
            else if (ScriptStays(fate) is { } stays)
            {
                removal.Notes.Add(stays);
            }
        }

        if (item is { Kind: ItemKind.Font, Native: not null }
            && !workspace.Items.Any(i => i is { Kind: ItemKind.Font, Native: not null } && !ReferenceEquals(i, item)))
        {
            await DeleteIfThereAsync(RepoFonts.Oses.Select(RepoFonts.SourcePath), removal, ct).ConfigureAwait(false);
        }

        if (!withLinked && linked is not null && await UnlinkAsync(item, linked, removal, ct).ConfigureAwait(false) is { } unlinkable)
        {
            return new SetupResult(unlinkable);
        }

        // All of it or none: what each file held first is kept, and a failure part way puts every file back, so the
        // repo is never left with the item gone from one file and still in another.
        var touched = removal.Writes.Select(w => w.Path).Concat(removal.Deletes).Concat(spec is null ? [] : [specPath]).Distinct().ToList();
        var before = new List<(string Path, string? Text)>();
        foreach (var path in touched)
        {
            before.Add((path, await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)));
        }

        string? forgotten = null;
        var changed = new List<(string Path, string? Text)>();
        try
        {
            foreach (var (path, text) in removal.Writes)
            {
                changed.Add(before.First(b => b.Path == path));   // before: a write can fail half done
                await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
            }

            foreach (var path in removal.Deletes)
            {
                changed.Add(before.First(b => b.Path == path));
                await Context.Transport.DeleteFileAsync(path, ct).ConfigureAwait(false);
            }

            if (spec is not null)
            {
                changed.Add(before.First(b => b.Path == specPath));
                await Context.Transport.WriteFileAsync(specPath, spec, ct).ConfigureAwait(false);
                removal.From.Add(SpecLoader.FileName);
            }

            // Last, as it can't be put back: chezmoi edits only its source, and the file stays in the home directory as it is.
            if (item.Kind == ItemKind.Dotfile && item.Native is { } managed)
            {
                var target = BackendResults.Combine(Context.Target.HomeDirectory, managed.Id, Context.Target);
                var run = await ToolLocator.RunAsync(Context.Transport, ToolLocator.Chezmoi(Context.Target),
                    exe => new CommandRequest(exe, ["--source", Context.SourceDirectory, "--no-tty", "forget", "--force", "--", target]) { Timeout = GitTimeout }, ct).ConfigureAwait(false);
                if (!run.Ok)
                {
                    await RestoreAsync(changed).ConfigureAwait(false);
                    return new SetupResult(BackendResults.FirstLine(run.Message("chezmoi forget failed.")));
                }

                forgotten = "~/" + managed.Id;
            }

            // Last too: a font's files aren't text, so they aren't kept to be put back.
            if (item.Kind == ItemKind.Font && item.Native is { } font)
            {
                if (await DeleteFontAsync(BackendResults.Combine(Context.SourceDirectory, font.Id, Context.Target)).ConfigureAwait(false) is { } kept)
                {
                    await RestoreAsync(changed).ConfigureAwait(false);
                    return new SetupResult($"Couldn't take all of {font.Id} out of the repo: {kept}");
                }

                removal.From.Insert(0, $"{RepoFonts.DirectoryName}/");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await RestoreAsync(changed).ConfigureAwait(false);
            return new SetupResult($"Couldn't take {item.Id} out ({e.Message}), so every file is as it was.");
        }

        return new SetupResult(null, Summary(item, removal, forgotten, going.Count > 1 ? $"{item.Id} and {linked!.Id}" : item.Id, settingScript, TargetOs));
    }

    /// <summary>What removing <paramref name="setting"/> does with the chezmoi script its <c>apply</c> names, given the
    /// spec's <paramref name="others"/> and what the script holds (<paramref name="text"/>, null when the repo hasn't got
    /// it): it goes too when it's where HermitCrab writes that setting's script, no other item names it, and it holds
    /// exactly what HermitCrab writes for it, since chezmoi would otherwise go on running it on every machine that hasn't
    /// yet. For a setting from the library (it has a <c>tweak</c>) that's exactly a published library setting's script
    /// (<see cref="IsLibraryScript(string, LibraryFile)"/>), so an edited command in it keeps it. For one with a set
    /// command of its own, whose command isn't recorded, it's HermitCrab's wrapper around any command
    /// (<see cref="IsSettingScriptFile"/>, as the load warning goes by). <paramref name="text"/> matters only then: a
    /// shared script, or one elsewhere, stays whatever it holds. <paramref name="library"/> is the one in use, the current
    /// one when null. Null for a setting with no script.</summary>
    public static SettingScriptFate? ScriptOnRemove(SpecItem setting, IEnumerable<SpecItem> others, string? text, LibraryFile? library = null)
    {
        var fate = Unread(setting, others);
        return fate is { Goes: true } ? Read(setting, fate, text, library ?? LibraryLoader.Current) : fate;
    }

    /// <summary><see cref="ScriptOnRemove"/> for <paramref name="item"/> as the repo is now: what the remove question
    /// shows, and hands back to <see cref="RemoveAsync(CatalogItem, SettingScriptFate?, CancellationToken)"/> on a yes.</summary>
    public static Task<SettingScriptFate?> ScriptOnRemoveAsync(Workspace workspace, CatalogItem item, CancellationToken ct = default)
    {
        if (workspace.CompositionYaml is not null)
        {
            return Task.FromResult<SettingScriptFate?>(null);
        }

        var context = workspace.Context;
        return ReadScriptOnRemoveAsync(item.Item, workspace.AllItems.Where(i => i.InSpec && !ReferenceEquals(i, item)).Select(i => i.Item),
            path => context.Transport.ReadFileAsync(BackendResults.Combine(context.SourceDirectory, path, context.Target), ct), LibraryLoader.Current);
    }

    // ScriptOnRemove, reading the script only when what it holds decides it: where HermitCrab writes it and no other item
    // names it. A script that can't be read stays, since what it holds isn't known.
    private static async Task<SettingScriptFate?> ReadScriptOnRemoveAsync(SpecItem setting, IEnumerable<SpecItem> others, Func<string, Task<string?>> read,
        LibraryFile library)
    {
        var fate = Unread(setting, others);
        if (fate is not { Goes: true })
        {
            return fate;
        }

        try
        {
            return Read(setting, fate, await read(ChezmoiScript.ApplyPath(fate.Script)).ConfigureAwait(false), library);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return fate with { Goes = false, Unreadable = true };
        }
    }

    // What removing setting does with its script before the script is read: Goes when it's where HermitCrab writes that
    // setting's script and no other item names it, so it goes if it holds what HermitCrab writes.
    private static SettingScriptFate? Unread(SpecItem setting, IEnumerable<SpecItem> others)
    {
        if (setting.Kind != ItemKind.Setting || setting.Apply is not { Length: > 0 } script)
        {
            return null;
        }

        var users = others.Where(o => !ReferenceEquals(o, setting) && !string.Equals(o.Id, setting.Id, StringComparison.Ordinal)
                && ChezmoiScript.SameScript(o.Apply, script))
            .Select(o => o.Id).ToList();
        var path = ChezmoiScript.ApplyPath(script);
        var ours = Oses(setting).Any(os => string.Equals(path, ScriptPath(setting.Id, os), StringComparison.Ordinal));
        return new SettingScriptFate(script, ours && users.Count == 0, users);
    }

    private static SettingScriptFate Read(SpecItem setting, SettingScriptFate fate, string? text, LibraryFile library) =>
        text is null ? fate with { Goes = false, Missing = true }
        : !(setting.Tweak is not null ? IsLibraryScript(text, library) : IsSettingScriptFile(ChezmoiScript.ApplyPath(fate.Script), text))
            ? fate with { Goes = false, Changed = true }
        : fate with { Seen = text };

    /// <summary>Why a script that doesn't go with its setting stays, in a sentence or two; null when it goes, or the repo
    /// hasn't got it.</summary>
    public static string? ScriptStays(SettingScriptFate fate) => fate switch
    {
        { Goes: true } or { Missing: true } => null,
        { UsedBy.Count: > 0 } => $"Its script {fate.Script} stays in the repo, for {Names(fate.UsedBy)}.",
        { Changed: true } => $"Its script {fate.Script} stays in the repo: it isn't one HermitCrab writes, so it was changed or it's your own. {StillRuns}",
        { Unreadable: true } => $"Its script {fate.Script} stays in the repo: it couldn't be read, so HermitCrab can't tell it's one it wrote.",
        _ => $"Its script {fate.Script} stays in the repo: HermitCrab didn't write it there, so it may be yours.",
    };

    private const string StillRuns = "chezmoi still runs it on machines that haven't run it yet.";

    /// <summary>A warning for each script in <c>.chezmoiscripts/</c> that is exactly in the form HermitCrab writes for a
    /// setting (<see cref="IsSettingScript"/>) and that no item in <paramref name="items"/> names: what's left when a
    /// setting is taken out of <c>hermitcrab.yaml</c> by hand. chezmoi still runs it on each machine that hasn't yet. Told
    /// by what the file holds, never by its name, so a package, toolchain, mise, font or folder script never is one. One
    /// that's exactly a library setting's script (<see cref="IsLibraryScript(string, LibraryFile)"/>, against
    /// <paramref name="library"/>, the current one when null) is called a setting's script. Any other, a command inside
    /// HermitCrab's wrapper, may be the person's own, written the same way, so it's only said to look like one, and
    /// deleting it is advised only if it isn't theirs. Nothing is deleted. A folder or file that can't be read is passed
    /// over, so it never stops the repo loading.</summary>
    internal static async Task<IReadOnlyList<SpecDiagnostic>> LeftoverSettingScriptsAsync(ITransport transport, TargetInfo target, string sourceDirectory,
        IReadOnlyList<SpecItem> items, CancellationToken ct, LibraryFile? library = null)
    {
        library ??= LibraryLoader.Current;
        IReadOnlyList<string>? names;
        try
        {
            names = await transport.ListDirectoryAsync(BackendResults.Combine(sourceDirectory, ScriptsFolder, target), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return [];
        }

        var warnings = new List<SpecDiagnostic>();
        foreach (var name in (names ?? []).Where(n => n.StartsWith("run_onchange_", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var script = $"{ScriptsFolder}/{name}";
            if (items.Any(i => ChezmoiScript.SameScript(i.Apply, script))
                || await ReadOrNullAsync(transport, BackendResults.Combine(sourceDirectory, script, target), ct).ConfigureAwait(false) is not { } text
                || !IsSettingScriptFile(script, text))
            {
                continue;
            }

            warnings.Add(new SpecDiagnostic(DiagnosticSeverity.Warning, IsLibraryScript(text, library)
                ? $"{script} is a setting's script, but no item in {SpecLoader.FileName} names it. chezmoi still runs it on each machine that hasn't run it yet. Delete it from the repo to stop that, or add the setting again."
                : $"{script} looks like a script HermitCrab writes for a setting, but no item in {SpecLoader.FileName} uses it. chezmoi still runs it on each machine that hasn't run it yet. If it isn't your own, delete it from the repo to stop that, or add the setting again.", null));
        }

        return warnings;
    }

    // A file's text, or null when it's missing or can't be read: a folder, or no permission.
    private static async Task<string?> ReadOrNullAsync(ITransport transport, string path, CancellationToken ct)
    {
        try
        {
            return await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    private const string ScriptsFolder = ".chezmoiscripts";

    // Every file a removal that failed part way had changed, back as it was; one that wasn't there is deleted again. A
    // file that won't go back doesn't stop the rest.
    private async Task RestoreAsync(List<(string Path, string? Text)> changed)
    {
        foreach (var (path, text) in changed)
        {
            try
            {
                if (text is null)
                {
                    await Context.Transport.DeleteFileAsync(path, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    await Context.Transport.WriteFileAsync(path, text, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Nothing more can be done here; the other files still go back.
            }
        }
    }

    // What a removal writes and deletes, worked out before any of it is done, and what the summary says of it.
    private sealed class Removal
    {
        public List<(string Path, string Text)> Writes { get; } = [];

        public List<string> Deletes { get; } = [];

        /// <summary>The files it's taken out of, as a person names them.</summary>
        public List<string> From { get; } = [];

        /// <summary>Sentences for the end of the summary.</summary>
        public List<string> Notes { get; } = [];

        public bool Mise { get; set; }
    }

    private static string Summary(CatalogItem item, Removal removal, string? forgotten, string who, string? settingScript, TargetOs here)
    {
        var summary = new StringBuilder();
        if (forgotten is not null)
        {
            summary.Append($"Stopped managing {forgotten} with chezmoi");
            summary.Append(removal.From.Count > 0 ? $" and removed it from {Names(removal.From)}." : ".");
        }
        else
        {
            summary.Append($"Removed {who} from {Names(removal.From)}.");
        }

        if (settingScript is not null)
        {
            summary.Append($" Also took out its script {settingScript}, so chezmoi won't run it on machines that haven't run it yet.");
        }
        else if (removal.Deletes.Count > 0)
        {
            summary.Append(removal.Deletes.Count == 1 ? " Also took out the chezmoi script that installed it." : " Also took out the chezmoi scripts that installed it.");
        }

        switch (item.Kind)
        {
            case ItemKind.Package or ItemKind.Toolchain:
                summary.Append(" It stays installed on this machine; HermitCrab just stops managing it.");
                break;
            case ItemKind.Dotfile:
                summary.Append(" The file stays on this machine as it is.");
                break;
            case ItemKind.Font:
                summary.Append(" It stays installed on this machine.");
                break;
            case ItemKind.Setting:
                summary.Append(item.Item.AppliesTo(here) ? " The setting stays as it is on this machine."
                    : $" The setting stays as it is on each {Counterparts.OsName(item.Item.Os.FirstOrDefault())} machine.");
                break;
        }

        if (removal.Mise)
        {
            summary.Append($" chezmoi apply takes it out of ~/{MiseConfigParser.TargetPath} here too, so mise stops providing it.");
        }

        foreach (var note in removal.Notes)
        {
            summary.Append(' ').Append(note);
        }

        return summary.ToString();
    }

    // One native file without one entry, ready to write; the file goes in the summary's list.
    private async Task<string?> TakeOutAsync(PackageBackend? backend, string? file, string id, string who, Removal removal, CancellationToken ct)
    {
        var (path, text, problem) = await WithoutNativeEntriesAsync(backend, file, [id], who, ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return problem;
        }

        removal.Writes.Add((path!, text!));
        removal.From.Add(backend switch
        {
            PackageBackend.Mise => MiseConfigName,
            PackageBackend.Brew => file ?? "the Brewfile",
            _ => file ?? Workspace.WingetConfigurationName,
        });
        removal.Mise |= backend == PackageBackend.Mise;
        return null;
    }

    // A toolchain's entry in a native file and the scripts its installer wrote, each only when nothing left in the spec
    // still uses it.
    private async Task<string?> TakeOutToolchainAsync(CatalogItem item, IReadOnlyList<SpecItem> remaining, Removal removal, CancellationToken ct)
    {
        var toolchain = item.Item;
        if (RuntimeCatalog.Find(toolchain.Runtime) is not { } runtime)
        {
            return null;
        }

        // Its own entry, as the catalog matched it. Off Windows the catalog doesn't give an official toolchain its WinGet
        // resource, though a WinGet configuration has it when the toolchain was added on Windows: the shared one, or a
        // profile's.
        var (backend, entry, file) = item.Native is { } native ? (toolchain.Backend, native.Id, native.File)
            : Oses(toolchain).Contains(TargetOs.Windows) && NativeName(toolchain, PackageBackend.Winget) is { } package
              && await WingetFileListingAsync(package, toolchain, ct).ConfigureAwait(false) is { } listing
                ? ((PackageBackend?)PackageBackend.Winget, (string?)package, listing.File)
                : ((PackageBackend?)null, (string?)null, (string?)null);
        if (backend is { } listedIn && entry is not null)
        {
            var others = remaining.Where(r => StandsFor(r, listedIn, entry)).Select(r => r.Id).ToList();
            if (others.Count > 0)
            {
                removal.Notes.Add($"{entry} stays in {(listedIn == PackageBackend.Mise ? MiseConfigName : file ?? (listedIn == PackageBackend.Brew ? "the Brewfile" : Workspace.WingetConfigurationName))}, for {Names(others)}.");
            }
            else
            {
                var problem = await TakeOutAsync(listedIn, file, entry, item.Id, removal, ct).ConfigureAwait(false);
                if (problem is not null)
                {
                    return problem;
                }
            }
        }

        var installs = Oses(toolchain).Select(os => runtime.Installer(toolchain, os)).OfType<RuntimeInstall>().ToList();
        foreach (var install in installs.Where(i => i.Script is not null).DistinctBy(i => i.Script))
        {
            var users = remaining.Where(r => Uses(r, i => i.Script == install.Script)).Select(r => r.Id).ToList();
            if (users.Count > 0)
            {
                removal.Notes.Add($"The chezmoi script that installs it stays, for {Names(users)}.");
                continue;
            }

            await DeleteIfThereAsync(ToolchainScripts.For(runtime, install).Select(s => s.Path), removal, ct).ConfigureAwait(false);
        }

        // mise's scripts run mise install for everything in its config, so they go only with the last of it.
        if (toolchain.Via == ToolchainInstaller.Mise && !remaining.Any(r => r.Backend == PackageBackend.Mise || r.Via == ToolchainInstaller.Mise)
            && await MiseToolsLeftAsync(removal, ct).ConfigureAwait(false) == 0)
        {
            await DeleteIfThereAsync([RepoSetup.MiseScriptName + ".sh.tmpl", RepoSetup.MiseScriptName + ".ps1.tmpl"], removal, ct).ConfigureAwait(false);
        }

        foreach (var needs in installs.Select(i => i.NeedsTool).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (RuntimeCatalog.Tools.TryGetValue(needs, out var tool) && !remaining.Any(r => Uses(r, i => i.NeedsTool == needs)))
            {
                removal.Notes.Add($"{tool.Name} itself stays in the package file, in case anything else uses it.");
            }
        }

        return null;
    }

    // The WinGet configuration that lists package: the shared one (File null, as a catalog entry has it), else a profile's
    // the toolchain applies to (any of the repo's, when it names none). Null when none does.
    private async Task<(string? File, bool Found)?> WingetFileListingAsync(string package, SpecItem toolchain, CancellationToken ct)
    {
        var profiles = toolchain.Profiles.Count > 0 ? toolchain.Profiles : workspace.RepoProfiles;
        foreach (var file in new string?[] { null }.Concat(profiles.Where(Profiles.IsValidName).Select(Profiles.WingetConfigurationName)))
        {
            var path = BackendResults.Combine(Context.SourceDirectory, file ?? Workspace.WingetConfigurationName, Context.Target);
            if (await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is { } text
                && WingetConfigurationParser.Parse(text).Packages.Any(p => string.Equals(p.PackageId, package, StringComparison.OrdinalIgnoreCase)))
            {
                return (file, true);
            }
        }

        return null;
    }

    // How many tools mise's config has once this removal is written; -1 when that can't be told (no source chezmoi
    // names, or an encrypted one), which keeps its scripts.
    private async Task<int> MiseToolsLeftAsync(Removal removal, CancellationToken ct)
    {
        if (await MiseConfigSourceAsync(ct).ConfigureAwait(false) is not { } source || source.Contains("encrypted_", StringComparison.Ordinal))
        {
            return -1;
        }

        var text = Pending(removal.Writes, source) ?? await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false);
        return text is null ? 0 : MiseConfigParser.ReadTools(text).Count;
    }

    private async Task DeleteIfThereAsync(IEnumerable<string> relatives, Removal removal, CancellationToken ct)
    {
        foreach (var relative in relatives)
        {
            var path = BackendResults.Combine(Context.SourceDirectory, relative, Context.Target);
            if (await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not null)
            {
                removal.Deletes.Add(path);
            }
        }
    }

    // The OSes an item is for: those it names, or every one.
    private static IEnumerable<TargetOs> Oses(SpecItem item) => item.Os.Count > 0 ? item.Os : Enum.GetValues<TargetOs>();

    // A toolchain whose installer, on some OS it's for, is one match says yes to.
    /// <summary>The toolchains among <paramref name="remaining"/> whose installer runs <paramref name="package"/> (fnm or
    /// mise in the Brewfile, say): taking it out would leave them nothing to install them with on a new machine.</summary>
    internal static IReadOnlyList<string> NeededBy(CatalogItem package, IReadOnlyList<SpecItem> remaining)
    {
        if (package.Kind != ItemKind.Package || package.Native is not { } native)
        {
            return [];
        }

        var name = native.Id[(native.Id.LastIndexOf('/') + 1)..];
        bool Installs(RuntimeInstall install) =>
            install.NeedsTool is { } needs && RuntimeCatalog.Tools.TryGetValue(needs, out var tool)
            && string.Equals(package.Item.Backend switch
            {
                PackageBackend.Brew => tool.Brew,
                PackageBackend.Winget when !tool.WingetByScript => tool.Winget,
                _ => null,
            }, name, StringComparison.OrdinalIgnoreCase);
        return [.. remaining.Where(r => Uses(r, Installs)).Select(r => r.Id)];
    }

    internal static string NeededProblem(CatalogItem package, IReadOnlyList<string> dependents) =>
        $"{Names(dependents)} {(dependents.Count == 1 ? "is" : "are")} installed with {package.Id}, so it stays: without it a new machine couldn't install {(dependents.Count == 1 ? "it" : "them")}. Remove {Names(dependents)} first.";

    private static bool Uses(SpecItem item, Func<RuntimeInstall, bool> match) =>
        item.Kind == ItemKind.Toolchain && RuntimeCatalog.Find(item.Runtime) is { } runtime
        && Oses(item).Any(os => runtime.Installer(item, os) is { } install && match(install));

    // The native entry a toolchain stands for in backend's file: mise's tool, or the WinGet package official installs.
    private static string? NativeName(SpecItem toolchain, PackageBackend backend) =>
        RuntimeCatalog.Find(toolchain.Runtime) is not { } runtime ? null
        : backend == PackageBackend.Mise ? toolchain.Via == ToolchainInstaller.Mise ? runtime.MiseTool : null
        : backend == PackageBackend.Winget && toolchain.Via == ToolchainInstaller.Official
            ? runtime.Installer(ToolchainInstaller.Official, TargetOs.Windows, toolchain.Installer)?.WingetFor(toolchain.Version)
            : null;

    // Another item that also stands for entry: a package of that name, or a toolchain the same entry installs.
    private static bool StandsFor(SpecItem item, PackageBackend backend, string entry) => item.Kind switch
    {
        ItemKind.Package => item.Backend == backend && string.Equals(item.Id, entry, StringComparison.OrdinalIgnoreCase),
        ItemKind.Toolchain => string.Equals(NativeName(item, backend), entry, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    // "a", "a and b", "a, b and c".
    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= 1 ? string.Join("", names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    /// <summary><c>hermitcrab.yaml</c> without the item <paramref name="id"/> (matched exactly, as the loader keeps ids):
    /// its <c>- </c> line and every line indented deeper than that dash, less the blank lines at the end, so the blank
    /// lines between items stay. The last item leaves <c>items: []</c>. Read back to prove that exactly that item went and
    /// nothing else moved; anything else, a spec with errors or an item not written as a block, is refused.</summary>
    internal static (string? Text, string? Problem) WithoutSpecItem(string yaml, string id)
    {
        var before = SpecLoader.Parse(yaml);
        if (before.Spec is null)
        {
            return (null, $"{SpecLoader.FileName} has errors, so {id} can't be taken out of it safely; edit it by hand.");
        }

        if (before.Spec.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal)) is not { Location: { } at })
        {
            return (null, $"Couldn't find {id} in {SpecLoader.FileName}; edit it by hand.");
        }

        // The mapping starts after its dash, on the same line: `  - id: x`.
        var lines = yaml.Split('\n').ToList();
        var start = at.Line - 1;
        var prefix = start < lines.Count ? lines[start][..Math.Clamp(at.Column - 1, 0, lines[start].Length)] : "";
        if (prefix.Trim() != "-")
        {
            return (null, $"Couldn't find where {id} starts in {SpecLoader.FileName}; edit it by hand.");
        }

        var dash = prefix.IndexOf('-');
        var end = start + 1;
        while (end < lines.Count && (lines[end].Trim().Length == 0 || lines[end].TakeWhile(c => c == ' ').Count() > dash))
        {
            end++;
        }

        while (end > start + 1 && lines[end - 1].Trim().Length == 0)
        {
            end--;
        }

        lines.RemoveRange(start, end - start);

        // `items:` with nothing under it reads as no list at all; say it's an empty one, as a new spec does.
        if (before.Spec.Items.Count == 1 && lines.FindIndex(l => ItemsKey().IsMatch(l)) is var key and >= 0)
        {
            var rest = lines[key]["items:".Length..];
            lines[key] = "items: []" + (rest.Trim().Length == 0 ? rest.TrimStart(' ', '\t') : rest);
        }

        var text = string.Join('\n', lines);
        var after = SpecLoader.Parse(text);
        if (after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return (null, RefusalFor(text, after, $"Taking {id} out", $"Taking {id} out would have left {SpecLoader.FileName} unreadable, so nothing was written; edit it by hand."));
        }

        return after.Spec!.Items.Select(i => i.Id).SequenceEqual(before.Spec.Items.Select(i => i.Id).Where(i => i != id), StringComparer.Ordinal)
            ? (text, null)
            : (null, $"Couldn't take {id} out of {SpecLoader.FileName} cleanly; edit it by hand.");
    }

    // The spec's top-level `items:` key with nothing after it but a comment.
    [GeneratedRegex(@"^items:[ \t]*(#.*)?\r?$")]
    private static partial Regex ItemsKey();
}
