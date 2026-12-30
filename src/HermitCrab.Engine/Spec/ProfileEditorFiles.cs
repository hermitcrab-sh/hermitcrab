using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

public sealed record ProfileEditorFile(string Path, string Content, bool Generated, string? Key = null);

public sealed partial class ProfileEditor
{
    public static async Task<string?> ReadSourceAsync(ITransport transport, string source, TargetOs os, CancellationToken ct = default)
    {
        var separator = os == TargetOs.Windows ? '\\' : '/';
        if (await transport.GetPathKindAsync(source.TrimEnd('/', '\\'), ct) == PathKind.None)
        {
            return null;
        }

        var folder = await SafeFolderAsync(transport, source, separator, ct);
        return await ReadYamlFileAsync(transport, folder + separator + SpecLoader.FileName, ct);
    }

    // Accept ordinary UNC repositories for reading. Device namespaces and ambiguous path
    // segments must never be treated as repositories, even when they contain legacy files.
    internal static bool IsWindowsSourcePath(string path)
    {
        if (!WindowsFolders.IsValidPath(path))
        {
            return false;
        }
        var tail = path[(path.StartsWith(@"\\", StringComparison.Ordinal) ? 2 : 3)..].TrimEnd('\\');
        return tail.Length == 0 || tail.Split('\\').All(part =>
            part.Length > 0 && !part.Contains(':') && !part.EndsWith('.') && !part.EndsWith(' ') && !Reserved(part));
    }

    // Legacy sources may live behind a linked directory or on a UNC share. Only a composition
    // or an empty editor destination needs the stricter directory checks before opening.
    public static async Task<(string? Yaml, bool Fresh)> InspectStartupAsync(ITransport transport, string source, TargetOs os,
        bool openEditor, CancellationToken ct = default)
    {
        var separator = os == TargetOs.Windows ? '\\' : '/';
        var folder = source.TrimEnd('/', '\\');
        if (os == TargetOs.Windows)
        {
            folder = folder.Replace('/', '\\');
        }

        var path = folder + separator + SpecLoader.FileName;
        if (openEditor && await transport.GetPathKindAsync(path, ct) == PathKind.None)
        {
            // A populated legacy repo can contain only a Brewfile or dotfiles. A missing, empty or
            // git-only destination must pass the editor's stricter checks before its first read.
            if (os == TargetOs.Windows ? !IsWindowsSourcePath(folder)
                : !folder.StartsWith('/') || folder.Any(char.IsControl) || folder.Split('/').Any(part => part is "." or ".."))
            {
                throw new InvalidOperationException("Choose an absolute source directory without traversal.");
            }
            var entries = await transport.ListDirectoryAsync(folder, ct);
            if (entries is null || entries.All(name => name == ".git"))
            {
                return (null, await IsFreshAsync(transport, source, ct));
            }
        }

        var yaml = await ReadYamlFileAsync(transport, path, ct);
        if (yaml is not null && ProfileComposer.IsComposition(yaml))
        {
            await SafeFolderAsync(transport, folder, separator, ct);
        }
        if (openEditor && yaml is null && await EmptyOrMissingAsync(transport, folder, ct))
        {
            await SafeFolderAsync(transport, source, separator, ct, allowMissing: true);
            return (null, true);
        }
        return (yaml, false);
    }

    private static async Task<string?> ReadYamlFileAsync(ITransport transport, string path, CancellationToken ct)
    {
        if (await transport.GetPathKindAsync(path, ct) is PathKind.Link or PathKind.Directory)
        {
            throw new InvalidOperationException($"{path} is occupied. Choose a fresh directory without links.");
        }

        return await transport.ReadFileAsync(path, ct);
    }

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".sh", ".bash", ".zsh", ".fish", ".ps1", ".cmd", ".bat", ".py", ".lua", ".vim",
        ".yaml", ".yml", ".toml", ".ini", ".conf", ".config", ".json", ".jsonc", ".md", ".xml", ".css",
    };

    private static bool TextName(string path)
    {
        var name = path.Split('/')[^1];
        if (name.EndsWith(".tmpl", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^5];
        }

        return TextExtensions.Contains(Path.GetExtension(name)) ||
            name is "Brewfile" or "dot_gitconfig" or "dot_gitignore" or "dot_zshrc" or "dot_bashrc" or
                "dot_bash_profile" or "dot_profile" or "dot_vimrc" or "dot_tmux.conf" or "dot_editorconfig" or "config";
    }

    private IEnumerable<(string Path, string Key)> Assets()
    {
        foreach (var field in AllFields())
        {
            if (field.Section == "dotfiles")
            {
                CheckPath(field);
                var path = string.Join('/', field.Id.Split('/').Select(p => p.StartsWith('.') ? "dot_" + p[1..] : p));
                if (path.StartsWith("dot_", StringComparison.Ordinal) || path.StartsWith("scripts/", StringComparison.Ordinal))
                {
                    yield return (path, field.Key);
                    yield return (path + ".tmpl", field.Key);
                }
            }
            else if (field.Check is not null && field.Apply is not null)
            {
                CheckPath(field);
                yield return (field.Check, field.Key);
                yield return (field.Apply, field.Key);
            }
        }
    }

    private static async Task<string?> ResolveAsync(ITransport transport, string folder, char separator, string relative,
        PathKind expected, CancellationToken ct)
    {
        var parts = relative.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part is "" or "." or ".." || part.Contains('\\') || part.Contains(':') || part.EndsWith('.') ||
                part.EndsWith(' ') || Reserved(part) || !ToolText.IsPrintable(part) || part.Contains('\n') ||
                part.Equals(".git", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Unsafe file name: {relative}");
            }

            folder += separator + part;
            var kind = await transport.GetPathKindAsync(folder, ct);
            if (kind == PathKind.Link)
            {
                throw new InvalidOperationException($"Refusing a link in {relative}.");
            }

            if (kind != (i == parts.Length - 1 ? expected : PathKind.Directory))
            {
                return null;
            }
        }

        return folder;
    }

    private static async Task<string?> ReadTextAsync(ITransport transport, string path, CancellationToken ct)
    {
        var text = await transport.ReadFileAsync(path, ct);
        if (text is null || text.Length > 512 * 1024 || text.Contains('\uFFFD') ||
            !ToolText.IsPrintable(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\t', ' ')))
        {
            return null;
        }

        // A decoded string alone can't distinguish UTF-8 from binary, BOM or legacy encodings.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return string.Equals(hash, await transport.HashFileAsync(path, ct), StringComparison.OrdinalIgnoreCase) ? text : null;
    }

    public async Task<IReadOnlyList<ProfileEditorFile>> ReadFilesAsync(ITransport transport, string source, string profile,
        TargetOs os, CancellationToken ct = default)
    {
        var separator = (await Workspace.DescribeForEditingAsync(transport, ct)).Os == TargetOs.Windows ? '\\' : '/';
        var folder = await SafeFolderAsync(transport, source, separator, ct);
        var files = new List<ProfileEditorFile>();
        foreach (var (path, key) in Assets().DistinctBy(a => a.Path))
        {
            if (TextName(path) && await ResolveAsync(transport, folder, separator, path, PathKind.File, ct) is { } full &&
                await ReadTextAsync(transport, full, ct) is { } text)
            {
                files.Add(new(path, text, false, key));
            }
        }

        if (_parsed.Profiles.ContainsKey(profile) && Profiles.IsValidName(profile) && !profile.Any(char.IsControl))
        {
            await GeneratedAsync($".hermitcrab/generated/{profile}/{RuntimeCatalog.OsName(os)}", 0);
        }

        return files;

        async Task GeneratedAsync(string relative, int depth)
        {
            if (depth > 3 || await ResolveAsync(transport, folder, separator, relative, PathKind.Directory, ct) is not { } directory)
            {
                return;
            }

            foreach (var name in (await transport.ListDirectoryAsync(directory, ct) ?? []).Order(StringComparer.Ordinal))
            {
                if (name.Contains('/') || files.Count >= 256)
                {
                    continue;
                }

                var path = $"{relative}/{name}";
                if (TextName(name) && await ResolveAsync(transport, folder, separator, path, PathKind.File, ct) is { } full &&
                    await ReadTextAsync(transport, full, ct) is { } text)
                {
                    files.Add(new(path, text, true));
                }
                else if (depth < 3 && !name.Contains('.'))
                {
                    await GeneratedAsync(path, depth + 1);
                }
            }
        }
    }

    public async Task SaveAssetAsync(ITransport transport, string source, ProfileEditorFile asset, string text,
        CancellationToken ct = default)
    {
        if (asset.Generated || !Assets().Any(a => a.Path == asset.Path) || !TextName(asset.Path) ||
            !ToolText.IsPrintable(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\t', ' ')))
        {
            throw new InvalidOperationException("Only referenced text assets can be edited.");
        }

        await Writer.WaitAsync(ct);
        try
        {
            await VerifySourceAsync(transport, source, Yaml, ct);
            var separator = (await Workspace.DescribeForEditingAsync(transport, ct)).Os == TargetOs.Windows ? '\\' : '/';
            var folder = await SafeFolderAsync(transport, source, separator, ct);
            if (await ResolveAsync(transport, folder, separator, asset.Path, PathKind.File, ct) is not { } full ||
                await ReadTextAsync(transport, full, ct) != asset.Content)
            {
                throw new InvalidOperationException($"{asset.Path} changed outside the editor. Reopen Files.");
            }

            if (text != asset.Content)
            {
                await transport.WriteFileAsync(full, text, ct);
            }
        }
        finally
        {
            Writer.Release();
        }
    }
}
