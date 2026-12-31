using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Snapshot the reviewed inputs. Only this selection may enter a temporary chezmoi source.</summary>
internal sealed class ProfileStage(ITransport transport, TargetInfo target, string source)
{
    private readonly Dictionary<string, string> _texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _assets = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> _dotfileSources = new(StringComparer.Ordinal);

    // chezmoi status can evaluate templates anywhere in its source, even with --exclude=scripts.
    // Built-in checks get generated package lists and plain assets only.
    internal bool HasTemplates => _assets.Keys.Any(path => path.EndsWith(".tmpl", StringComparison.OrdinalIgnoreCase));

    // Only read executable assets for a requested review. Bind the displayed text to the
    // same bytes that staging and the existing revalidation will require.
    internal async Task<IReadOnlyDictionary<string, string>> CheckSourcesAsync(IEnumerable<string> scripts,
        bool dotfiles, CancellationToken ct)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var templates = _assets.Keys.Where(path => path.EndsWith(".tmpl", StringComparison.OrdinalIgnoreCase));
        foreach (var relative in scripts.Concat(dotfiles ? templates : []).Distinct(StringComparer.Ordinal))
        {
            var path = await CheckedPathAsync(source, relative, ct).ConfigureAwait(false);
            var text = await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            if (text is null || !_assets.TryGetValue(relative, out var digest) ||
                Digest(text) != digest && Digest("\uFEFF" + text) != digest)
            {
                throw new InvalidDataException($"Cannot verify {relative} as UTF-8. Review the source again.");
            }
            sources.Add(relative, text);
        }
        return sources;

        static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    internal string Script(string apply) => _texts[apply];

    // Even listing scripts can evaluate templates. Include only the selected script and its assets.
    internal ProfileStage ForSetting(string? apply, ProfileComposer.CustomSetting? custom)
    {
        var stage = new ProfileStage(transport, target, source);
        stage.AddText(".chezmoiignore", _texts[".chezmoiignore"]);
        if (apply is not null)
        {
            stage.AddText(apply, _texts[apply]);
        }
        if (custom is not null)
        {
            stage._assets[custom.Check] = _assets[custom.Check];
            stage._assets[custom.Apply] = _assets[custom.Apply];
        }
        return stage;
    }

    internal ProfileStage ForBuiltIns()
    {
        var stage = new ProfileStage(transport, target, source);
        foreach (var (path, text) in _texts)
        {
            if (path == ".chezmoiignore" || Path.GetFileName(path) is Workspace.BrewfileName or Workspace.WingetConfigurationName)
            {
                stage.AddText(path, text);
            }
        }
        foreach (var (path, digest) in _assets)
        {
            if (!path.StartsWith(".hermitcrab/", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".tmpl", StringComparison.OrdinalIgnoreCase))
            {
                stage._assets.Add(path, digest);
            }
        }
        return stage;
    }

    internal void AddText(string relative, string text)
    {
        Validate(relative);
        if (!_texts.TryAdd(relative, text) || _assets.ContainsKey(relative))
        {
            throw new InvalidDataException($"Duplicate output {relative}.");
        }
    }

    internal async Task AddAssetAsync(string relative, string destination, CancellationToken ct)
    {
        Validate(relative);
        Validate(destination);
        if (destination.StartsWith(".config/chezmoi/", StringComparison.OrdinalIgnoreCase)
            || relative.Split('/').Any(part => part.StartsWith("run_", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("remove_", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("exact_", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("modify_", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("symlink_", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith(".chezmoi", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException($"Unsafe profile asset {relative}.");
        }

        var path = await CheckedPathAsync(source, relative, ct).ConfigureAwait(false);
        if (!relative.StartsWith("fonts/", StringComparison.Ordinal) && !relative.StartsWith(".hermitcrab/", StringComparison.Ordinal))
        {
            await CheckedPathAsync(target.HomeDirectory, destination, ct).ConfigureAwait(false);
            _dotfileSources.Add(destination, relative);
        }

        var digest = await transport.HashFileAsync(path, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Missing profile asset {relative}.");
        if (!_assets.TryAdd(relative, digest) || _texts.ContainsKey(relative))
        {
            throw new InvalidDataException($"Duplicate asset {relative}.");
        }
    }

    internal async Task CheckFleetAsync(CancellationToken ct) =>
        await CheckedPathAsync(source, FleetFile.RepoPath(FleetFile.NormalizeHost(target.Hostname)), ct).ConfigureAwait(false);

    internal IEnumerable<string> Inputs()
    {
        foreach (var (key, value) in _texts.Concat(_assets).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            yield return key;
            yield return value;
        }
    }

    internal IEnumerable<string> CheckFiles(ProfileEntry entry, CatalogItem item)
    {
        if (item.Item.Apply is { } apply)
        {
            yield return _texts[apply];
        }
        if (entry.Choice is ProfileComposer.CustomSetting script)
        {
            yield return _assets[script.Check];
            yield return _assets[script.Apply];
        }
        if (entry.Kind == ItemKind.Font && item.Native is { } font)
        {
            foreach (var path in font.Files)
            {
                yield return path;
                yield return _assets[path];
            }
        }
        if (entry.Kind == ItemKind.Dotfile && item.Native is { } dotfile)
        {
            if (HasTemplates)
            {
                // chezmoi evaluates the whole source. A template can read any staged file.
                foreach (var input in Inputs())
                {
                    yield return input;
                }
            }
            else
            {
                var path = _dotfileSources[dotfile.Id];
                yield return path;
                yield return _assets[path];
            }
        }
    }

    // A check can change the temporary tree, including adding new chezmoi hooks. Walk only known
    // directories, refuse links before descending and compare exact file bytes, including the BOM.
    internal async Task VerifyAsync(string directory, CancellationToken ct)
    {
        var files = _texts.ToDictionary(p => p.Key, p => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(p.Value))),
            StringComparer.Ordinal);
        foreach (var asset in _assets)
        {
            files.Add(asset.Key, asset.Value);
        }

        var folders = new HashSet<string>(StringComparer.Ordinal) { "" };
        foreach (var path in files.Keys)
        {
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                folders.Add(path[..slash]);
            }
        }

        await VerifyFolderAsync(directory, "").ConfigureAwait(false);
        if (files.Count != 0 || folders.Count != 0)
        {
            throw Changed();
        }

        async Task VerifyFolderAsync(string folder, string relative)
        {
            ct.ThrowIfCancellationRequested();
            if (!folders.Remove(relative) || await transport.GetPathKindAsync(folder, ct).ConfigureAwait(false) != PathKind.Directory)
            {
                throw Changed();
            }
            var children = await transport.ListDirectoryAsync(folder, ct).ConfigureAwait(false) ?? throw Changed();
            foreach (var name in children)
            {
                var key = relative.Length == 0 ? name : relative + "/" + name;
                var path = BackendResults.Combine(folder, name, target);
                if (folders.Contains(key))
                {
                    await VerifyFolderAsync(path, key).ConfigureAwait(false);
                }
                else if (!files.Remove(key, out var digest) ||
                    await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) != PathKind.File ||
                    await transport.HashFileAsync(path, ct).ConfigureAwait(false) != digest)
                {
                    throw Changed();
                }
            }
        }

        static InvalidDataException Changed() => new("The staged source changed. Review it again before applying.");
    }

    internal Task<T> RunAsync<T>(Func<string, Task<T>> run, CancellationToken ct) =>
        transport.WithTempDirectoryAsync(async directory =>
        {
            foreach (var (relative, digest) in _assets)
            {
                ct.ThrowIfCancellationRequested();
                var path = await CheckedPathAsync(source, relative, ct).ConfigureAwait(false);
                var copy = BackendResults.Combine(directory, relative, target);
                await transport.CopyFileAsync(path, copy, ct).ConfigureAwait(false);
                if (await transport.HashFileAsync(copy, ct).ConfigureAwait(false) != digest)
                {
                    throw new InvalidDataException($"{relative} changed. Review the profile again.");
                }
            }

            foreach (var (relative, text) in _texts)
            {
                ct.ThrowIfCancellationRequested();
                await transport.WriteFileAsync(BackendResults.Combine(directory, relative, target), text, ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            await VerifyAsync(directory, ct).ConfigureAwait(false);
            return await run(directory).ConfigureAwait(false);
        });

    private async Task<string> CheckedPathAsync(string root, string relative, CancellationToken ct)
    {
        var parts = relative.Split('/');
        var path = root;
        for (var i = 0; i < parts.Length; i++)
        {
            path = BackendResults.Combine(path, parts[i], target);
            var kind = await transport.GetPathKindAsync(path, ct).ConfigureAwait(false);
            if (kind != PathKind.None && kind != (i == parts.Length - 1 ? PathKind.File : PathKind.Directory))
            {
                throw new InvalidDataException($"Refusing link or unexpected path at {path}.");
            }
        }

        return path;
    }

    private static void Validate(string relative)
    {
        if (relative.Any(char.IsControl) || relative.Contains('\\') || relative.Contains(':') ||
            relative.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')))
        {
            throw new InvalidDataException($"Unsafe profile path {relative}.");
        }
    }
}
