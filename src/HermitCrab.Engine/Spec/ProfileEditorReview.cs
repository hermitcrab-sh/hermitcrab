using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

public sealed record ProfileEditReview(IReadOnlyList<string> Affected, IReadOnlyList<string> Changes,
    IReadOnlyList<string> Errors);

public sealed partial class ProfileEditor
{
    private static readonly SemaphoreSlim Writer = new(1, 1);

    public ProfileEditReview Review(string? original)
    {
        var previous = original is null ? null : new ProfileEditor(original);
        var before = previous?._parsed;
        var errors = new HashSet<string>(StringComparer.Ordinal);
        var changes = new List<string>();
        var affected = new HashSet<string>(StringComparer.Ordinal);

        foreach (var group in _parsed.Groups.Keys.Union(before?.Groups.Keys.AsEnumerable() ?? []))
        {
            if (before is null || !_parsed.Groups.ContainsKey(group) || !before.Groups.ContainsKey(group) ||
                !Fields(group).SequenceEqual(previous!.Fields(group)))
            {
                IncludeUsers(_parsed, group);
                if (before is not null)
                {
                    IncludeUsers(before, group);
                }
            }
        }

        void IncludeUsers(ProfileParser parser, string group) =>
            affected.UnionWith(parser.Profiles.Where(p => p.Value.Includes.Contains(group)).Select(p => p.Key));

        foreach (var field in AllFields())
        {
            try
            {
                CheckPath(field);
            }
            catch (InvalidOperationException error)
            {
                errors.Add(error.Message);
            }
        }

        foreach (var name in _parsed.Profiles.Keys.Union(before?.Profiles.Keys.AsEnumerable() ?? []))
        {
            var old = before?.Profiles.GetValueOrDefault(name);
            var current = _parsed.Profiles.GetValueOrDefault(name);
            if (old is null || current is null || !old.Includes.SequenceEqual(current.Includes) ||
                !old.Excludes.SetEquals(current.Excludes) || !Fields(name, true).SequenceEqual(previous!.Fields(name, true)) ||
                !DirectFields(name).SequenceEqual(previous.DirectFields(name)))
            {
                affected.Add(name);
                changes.Add($"{name} · {Summary(old)} → {Summary(current)}");
            }

            foreach (var os in Enum.GetValues<TargetOs>())
            {
                var preview = current is null ? null : ProfileComposer.Preview(Yaml, name, os);
                foreach (var diagnostic in preview?.Diagnostics ?? [])
                {
                    if (diagnostic.Severity == DiagnosticSeverity.Error)
                    {
                        errors.Add($"{name} · {os} · {diagnostic}");
                    }
                    else if (os == TargetOs.MacOS)
                    {
                        changes.Add(diagnostic.ToString());
                    }
                }

                if (!affected.Contains(name))
                {
                    continue;
                }

                var prior = old is null ? null : ProfileComposer.Preview(original!, name, os);
                var left = Values(prior);
                var right = Values(preview);
                foreach (var key in left.Keys.Union(right.Keys))
                {
                    if (left.GetValueOrDefault(key) != right.GetValueOrDefault(key))
                    {
                        changes.Add($"{name} · {os} · {key} · {left.GetValueOrDefault(key, "—")} → {right.GetValueOrDefault(key, "—")}");
                    }
                }
            }
        }

        return new([.. affected.Order(StringComparer.Ordinal)], changes, [.. errors]);

        static Dictionary<string, string> Values(ProfilePreview? preview) =>
            (preview?.Items ?? []).ToDictionary(i => i.Key, i => $"{i.Value} ({i.Override ?? string.Join(", ", i.Groups)})" +
                (i.Choice is ProfileComposer.PackageChoice { Note: { } note } ? $" · {note}" : ""));

        static string Summary(ProfileComposer.Definition? definition) => definition is null ? "absent"
            : $"groups [{string.Join(", ", definition.Includes)}], excludes [{string.Join(", ", definition.Excludes)}]";
    }

    public static async Task<bool> IsFreshAsync(ITransport transport, string source, CancellationToken ct = default)
    {
        var separator = (await Workspace.DescribeForEditingAsync(transport, ct)).Os == TargetOs.Windows ? '\\' : '/';
        var folder = await SafeFolderAsync(transport, source, separator, ct, allowMissing: true);
        return await EmptyOrMissingAsync(transport, folder, ct);
    }

    private static async Task<bool> EmptyOrMissingAsync(ITransport transport, string folder, CancellationToken ct) =>
        (await transport.GetPathKindAsync(folder, ct)) switch
        {
            PathKind.None => true,
            PathKind.Directory => await transport.ListDirectoryAsync(folder, ct) is { } names && names.All(n => n == ".git"),
            _ => false,
        };

    private static (string Folder, int Root) ValidateFolder(string source, char separator)
    {
        var windows = separator == '\\';
        var folder = (windows ? source.Replace('/', '\\') : source).TrimEnd(separator);
        var root = windows ? 3 : 1;
        if (folder.Length <= root || folder[root - 1] != separator || folder.Any(char.IsControl) ||
            (windows ? !char.IsAsciiLetter(folder[0]) || folder[1] != ':' : folder.Contains('\\')) ||
            folder[root..].Split(separator).Any(part => part is "" or "." or ".." ||
                windows && (part.EndsWith('.') || part.EndsWith(' ') || Reserved(part) ||
                    part.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0)))
        {
            throw new InvalidOperationException("Choose an absolute source directory without traversal.");
        }

        return (folder, root);
    }

    // Only legacy Clone and Draft may initialize a missing default under a linked directory.
    // This never grants permission to open an empty editor or save a composition.
    public static async Task<bool> MissingUnderLinkAsync(ITransport transport, string source, TargetOs os, CancellationToken ct = default)
    {
        try
        {
            var separator = os == TargetOs.Windows ? '\\' : '/';
            var (folder, root) = ValidateFolder(source, separator);
            var parent = folder[..(root - 1)];
            var linked = false;
            foreach (var segment in folder[root..].Split(separator))
            {
                parent += separator + segment;
                var kind = await transport.GetPathKindAsync(parent, ct);
                if (parent == folder)
                {
                    return linked && kind == PathKind.None;
                }
                if (kind == PathKind.Link && await transport.LinksToDirectoryAsync(parent, ct))
                {
                    linked = true;
                }
                else if (kind is not (PathKind.Directory or PathKind.None))
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            // A failed lookup cannot establish that the destination is absent.
        }
        return false;
    }

    private static async Task<string> SafeFolderAsync(ITransport transport, string source, char separator,
        CancellationToken ct, bool allowMissing = false)
    {
        var (folder, root) = ValidateFolder(source, separator);
        // Inspect ancestors before descendants so that a link cannot redirect the checks.
        var parent = folder[..(root - 1)];
        foreach (var segment in folder[root..].Split(separator))
        {
            parent += separator + segment;
            var kind = await transport.GetPathKindAsync(parent, ct);
            if (kind != PathKind.Directory && !(allowMissing && kind == PathKind.None))
            {
                throw new InvalidOperationException($"Expected a directory without links: {parent}.");
            }
        }

        return folder;
    }

    public async Task VerifySourceAsync(ITransport transport, string source, string? original, CancellationToken ct = default)
    {
        var separator = (await Workspace.DescribeForEditingAsync(transport, ct)).Os == TargetOs.Windows ? '\\' : '/';
        var folder = await SafeFolderAsync(transport, source, separator, ct, allowMissing: original is null);
        foreach (var field in AllFields())
        {
            CheckPath(field);
            foreach (var asset in new[] { field.Check, field.Apply, field.Section == "fonts" ? field.Id : null }.OfType<string>())
            {
                var part = folder;
                foreach (var segment in asset.Split('/'))
                {
                    part += separator + segment;
                    if (await transport.GetPathKindAsync(part, ct) == PathKind.Link)
                    {
                        throw new InvalidOperationException($"Refusing a link in {asset}.");
                    }
                }
            }
        }

        var path = folder + separator + SpecLoader.FileName;
        var kind = await transport.GetPathKindAsync(path, ct);
        if (original is null)
        {
            if (kind != PathKind.None || !await EmptyOrMissingAsync(transport, folder, ct))
            {
                throw new InvalidOperationException($"{path} or its directory is occupied. Choose an empty --source directory.");
            }
        }
        else if (kind != PathKind.File || await transport.ReadFileAsync(path, ct) != original)
        {
            throw new InvalidOperationException($"{path} changed outside this editor. Reopen it to review the changes.");
        }
    }

    public async Task SaveAsync(ITransport transport, string source, string? original, CancellationToken ct = default)
    {
        if (Review(original).Errors.FirstOrDefault() is { } error)
        {
            throw new InvalidOperationException(error);
        }

        await Writer.WaitAsync(ct);
        try
        {
            var separator = (await Workspace.DescribeForEditingAsync(transport, ct)).Os == TargetOs.Windows ? '\\' : '/';
            var destination = separator == '\\' ? source.Replace('/', '\\') : source;
            var path = destination.TrimEnd(separator) + separator + SpecLoader.FileName;
            await VerifySourceAsync(transport, source, original, ct);
            if (original is null)
            {
                // Copy refuses an occupied destination even if another editor created it after review.
                await transport.WithTempDirectoryAsync(async folder =>
                {
                    var temp = folder + separator + SpecLoader.FileName;
                    await transport.WriteFileAsync(temp, Yaml, ct);
                    await VerifySourceAsync(transport, source, null, ct);
                    await transport.CopyFileAsync(temp, path, ct);
                    return true;
                });
            }
            else if (original != Yaml)
            {
                await transport.WriteFileAsync(path, Yaml, ct);
            }
        }
        finally
        {
            Writer.Release();
        }
    }
}
