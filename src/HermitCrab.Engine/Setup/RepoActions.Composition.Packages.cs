using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    private static string? OptionalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static ProfileField PackageField(PackageRef package, string? version = null, string? note = null, int? stage = null)
    {
        if (package.Kind == PackageSourceKind.Mise)
        {
            var runtime = RuntimeCatalog.All.SingleOrDefault(r => r.MiseTool == package.Id);
            if (runtime is null || stage is not null || OptionalText(note) is not null)
            {
                throw new InvalidOperationException("Only known mise runtimes without a package note or stage can be saved as toolchains.");
            }

            return ToolchainField(runtime.Id, ToolchainInstaller.Mise, OptionalText(version) ?? "latest", null);
        }

        if (OptionalText(version) is not null || stage is < 1)
        {
            throw new InvalidOperationException("Use a positive stage and leave the version empty for native packages.");
        }

        var field = package.Kind switch
        {
            PackageSourceKind.BrewFormula => new ProfileField("cli", $"brew:{package.Id}"),
            PackageSourceKind.BrewCask => new ProfileField("apps", $"cask:{package.Id}"),
            PackageSourceKind.Winget when !package.Id.Contains('+') => new ProfileField("apps", $"winget:{package.Id}"),
            _ => throw new InvalidOperationException($"Cannot represent {package.SourceLabel} package {package.Id} in this file."),
        };
        return field with { Note = OptionalText(note), Stage = stage };
    }

    // A single declaration (including an alias) can install different native packages on several systems.
    private static bool FitsPackage(ProfileField field, Recipe recipe)
    {
        var matched = false;
        foreach (var os in Enum.GetValues<TargetOs>())
        {
            if (field.PackageOs is { } only && os != only ||
                ProfileGeneration.PackageIdentity(field.Id, os) is not { } package ||
                !RecipeMatch.OwnOs(package.Backend, package.Cask ? "cask" : null).Contains(os))
            {
                continue;
            }

            if (!RecipeMatch.Covers(recipe, package.Backend, package.Id, [os]))
            {
                return false;
            }
            matched = true;
        }
        return matched;
    }

    private Recipe? OfferedRecipe(ProfileField field) => field.Section is not ("apps" or "cli") ? null
        : field.Recipe is { } pinned ? RecipeCatalog.Find(pinned, Library)
        : InUse.Recipes.Where(r => FitsPackage(field, r))
            .OrderBy(r => r.Id, StringComparer.Ordinal).ThenByDescending(r => r.Version).FirstOrDefault();

    private string? CompositionPackageProblem(PackageHit hit)
    {
        try
        {
            var field = PackageField(hit.Ref);
            return PackageSearch.Listing(workspace.AllItems, hit) is not null ||
                workspace.AllItems.Any(i => i.Id.Equals(field.Key, StringComparison.OrdinalIgnoreCase) ||
                    i.Kind == ItemKind.Package && i.Id.Split('.', 2).Last().Equals(field.Id, StringComparison.OrdinalIgnoreCase))
                ? $"{hit.Id} is already in {SpecLoader.FileName}." : null;
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    private Task<SetupResult> AddCompositionPackagesAsync(IReadOnlyList<PackageAddition> additions,
        IReadOnlyList<ForeignPackage>? marks, CancellationToken ct) =>
        ChangeCompositionAsync(draft =>
        {
            if (additions.Count == 0 || marks is { Count: > 0 })
            {
                throw new InvalidOperationException("Choose packages without legacy counterpart marks.");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var addition in additions)
            {
                var package = addition.Package.Ref;
                if (PackageRefusal(addition.Package, addition.Destination) is { } problem)
                {
                    throw new InvalidOperationException(problem);
                }

                if (addition.Destination.Profile is not null)
                {
                    throw new InvalidOperationException($"Cannot save a native profile file for {package.Id}.");
                }

                if (addition.Counterpart is { } pair && (!CanLink(package, pair) || !additions.Any(a => a.Package.Ref == pair)))
                {
                    throw new InvalidOperationException("Select both native packages together. A legacy package link cannot be saved here.");
                }

                if (!seen.Add($"{package.Backend}:{package.Id}"))
                {
                    throw new InvalidOperationException($"Choose {package.Id} only once.");
                }

                var field = PackageField(package, addition.Version, addition.Note, addition.Stage);
                if (addition.Recipe is { } pin && (field.Section == "toolchains" ||
                    RecipeCatalog.Find(pin, Library) is not { } recipe || !FitsPackage(field, recipe)))
                {
                    throw new InvalidOperationException($"Cannot use {pin} for {package.Id}.");
                }
                draft.Add(field with { Recipe = addition.Recipe });
            }
        }, ct);

    private async Task<IReadOnlyList<string>> CompositionDotfilesAsync(CancellationToken ct)
    {
        if (workspace.CompositionIsFresh)
        {
            return [];
        }

        await new ProfileEditor(SourceYaml).VerifySourceAsync(Context.Transport, Context.SourceDirectory, SourceYaml, ct).ConfigureAwait(false);
        var names = await Context.Transport.ListDirectoryAsync(Context.SourceDirectory, ct).ConfigureAwait(false) ?? [];
        var managed = SpecIds;
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!name.StartsWith("dot_", StringComparison.Ordinal) || name.Contains('/') || name.Contains('\\') || name.Any(char.IsControl))
            {
                continue;
            }

            var source = name.EndsWith(".tmpl", StringComparison.Ordinal) ? name[..^5] : name;
            var id = "." + source[4..];
            if (id.Length > 1 && !id.EndsWith('.') && !id.EndsWith(".tmpl", StringComparison.Ordinal)
                && !managed.Contains($"dotfiles.{id}") && await HasOneSourceAsync(RepoPath(source), ct).ConfigureAwait(false))
            {
                files.Add(id);
            }
        }

        return [.. files];
    }

    private async Task<bool> HasOneSourceAsync(string path, CancellationToken ct)
    {
        var plain = await Context.Transport.GetPathKindAsync(path, ct).ConfigureAwait(false);
        var template = await Context.Transport.GetPathKindAsync(path + ".tmpl", ct).ConfigureAwait(false);
        return (plain, template) is (PathKind.File, PathKind.None) or (PathKind.None, PathKind.File);
    }

    // A composition references source assets. Adding a reference must never invoke chezmoi,
    // install fonts or copy a live home file over an existing template.
    private async Task<SetupResult> SaveAssetsAsync(string section, IReadOnlyList<string> files, CancellationToken ct)
    {
        try
        {
            var draft = new CompositionDraft(this);
            foreach (var file in files)
            {
                draft.Add(new(section, file));
            }

            await draft.Editor.VerifySourceAsync(Context.Transport, Context.SourceDirectory,
                workspace.CompositionIsFresh ? null : SourceYaml, ct).ConfigureAwait(false);
            foreach (var file in files)
            {
                var source = section == "fonts" ? file :
                    string.Join('/', file.Split('/').Select(p => p.StartsWith('.') ? "dot_" + p[1..] : p));
                var path = Context.SourceDirectory;
                foreach (var part in source.Split('/'))
                {
                    path = Backends.BackendResults.Combine(path, part, Context.Target);
                    if (await Context.Transport.GetPathKindAsync(path, ct).ConfigureAwait(false) == PathKind.Link)
                    {
                        return new SetupResult($"Refusing a link in {source}.");
                    }
                }

                if (section == "fonts")
                {
                    var kind = await Context.Transport.GetPathKindAsync(path, ct).ConfigureAwait(false);
                    if (kind != PathKind.Directory && (kind != PathKind.File || !RepoFonts.IsFontFile(RepoFonts.FileName(file))))
                    {
                        return new SetupResult("Choose an existing font under fonts/ in the source directory.");
                    }
                }
                else if (!await HasOneSourceAsync(path, ct).ConfigureAwait(false))
                {
                    return new SetupResult($"Expected exactly one existing source for {file}, either {source} or {source}.tmpl.");
                }
            }

            return await SaveDraftAsync(draft, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (EditFailure(e))
        {
            return new SetupResult(e.Message);
        }
    }
}
