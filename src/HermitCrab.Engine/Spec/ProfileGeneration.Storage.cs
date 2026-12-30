using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HermitCrab.Engine.Spec;

public static partial class ProfileGeneration
{
    private const string Manifest = Generated + "/manifest.tsv";
    private const string Header = "# HermitCrab generated files v1\n";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static string ReadYaml(string root) =>
        File.ReadAllText(CheckedPath(Path.GetFullPath(root), SpecLoader.FileName), Utf8);

    private static bool SafeComponent(string part) =>
        part.Length > 0 && part is not ("." or "..") && !part.EndsWith('.') && part.Trim() == part
        && !part.Equals(".git", StringComparison.OrdinalIgnoreCase)
        && !part.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c))
        && !Regex.IsMatch(part, @"^(?:con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string CheckedPath(string root, string path)
    {
        if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Choose an existing source directory without links: {root}");
        }

        var current = root;
        foreach (var part in path.Split('/'))
        {
            if (!SafeComponent(part))
            {
                throw new IOException($"Unsafe source path: {path}");
            }

            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException($"Refusing link in {path}.");
                }
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException)
            {
                if (new FileInfo(current).LinkTarget is not null)
                {
                    throw new IOException($"Refusing broken link in {path}.");
                }
            }
        }

        return current;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // Ownership follows generated text across Git checkouts. Snapshot still covers every
    // original byte, including user rules and line endings, for the write-time concurrency check.
    private static string OwnershipHash(string path, string text)
    {
        if (path == Ignore)
        {
            text = IgnoreBlock(text) is { } range ? text[range] : "";
        }
        return Hash(Utf8.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal)));
    }

    private static string? Read(ProfileGenerationPlan plan, string path)
    {
        var full = CheckedPath(plan.Input.Root, path);
        try
        {
            var bytes = File.ReadAllBytes(full);
            plan.Snapshot[path] = Hash(bytes);
            return Utf8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException)
        {
            plan.Snapshot[path] = null;
            return null;
        }
    }

    private static void Review(ProfileGenerationPlan plan)
    {
        if (plan.Input.Local is not null)
        {
            plan.Files = plan.Outputs.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new ProfileGenerationFile(p.Key, p.Value, null)).ToList().AsReadOnly();
            return;
        }

        var previous = Read(plan, Manifest)?.Replace("\r\n", "\n", StringComparison.Ordinal);
        var owned = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (previous is not null)
        {
            if (!previous.StartsWith(Header, StringComparison.Ordinal))
            {
                throw new IOException($"Existing {Manifest} is not a HermitCrab manifest.");
            }

            foreach (var line in previous[Header.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Split('\t') is not [var hash, var path] || !Regex.IsMatch(hash, "^[0-9A-F]{64}$")
                    || !path.Split('/').All(SafeComponent) || !owned.TryAdd(path, hash))
                {
                    throw new IOException($"Invalid ownership record in {Manifest}.");
                }
            }
        }

        var files = new List<ProfileGenerationFile>();
        foreach (var (path, content) in plan.Outputs.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var before = Read(plan, path);
            if (path != SpecLoader.FileName)
            {
                if (before is not null)
                {
                    var firstIgnore = path == Ignore && IgnoreBlock(before) is null;
                    if (!owned.TryGetValue(path, out var hash) && !firstIgnore)
                    {
                        plan.Error($"Collision with existing file {path}. Move it aside or choose a fresh source.");
                        // An unowned file may contain credentials. Never put its contents into the review.
                        continue;
                    }

                    // Earlier manifests covered the entire ignore file. Accept an intact one
                    // and record just its managed block on the next reviewed write.
                    if (hash is not null && hash != OwnershipHash(path, before) && hash != plan.Snapshot[path] &&
                        !(path == Ignore && hash == OwnershipHash("", before)))
                    {
                        plan.Error($"Edited generated file {path}. Review the diff and preserve your changes before regenerating.");
                    }
                }

                owned[path] = OwnershipHash(path, content);
            }

            files.Add(new(path, content, before));
        }

        // Retire only recognized payloads in a target rebuilt in this review.
        // Shared wrappers stay in place and render empty when no longer selected.
        foreach (var (path, hash) in owned.ToArray())
        {
            var target = plan.Targets.FirstOrDefault(t => path.StartsWith(t + "/", StringComparison.Ordinal));
            if (target is null || plan.Outputs.ContainsKey(path) ||
                !Regex.IsMatch(path[(target.Length + 1)..],
                    @"\A(?:(?:(?:stage-[0-9]+|prerequisites|final)/)?(?:Brewfile|configuration\.dsc\.yaml)|config\.toml|items\.json|fonts\.json|scripts/run_[\w.-]+\.tmpl)\z"))
            {
                continue;
            }

            if (Read(plan, path) is { } old)
            {
                if (hash != plan.Snapshot[path] && hash != OwnershipHash(path, old))
                {
                    plan.Error($"Edited generated file {path} cannot be retired.");
                }
                files.Add(new(path, "", old) { Remove = true });
            }
            owned.Remove(path);
        }
        files.Add(new(Manifest, Header + string.Concat(owned.Select(p => $"{p.Value}\t{p.Key}\n")), previous));
        plan.Files = files.AsReadOnly();
    }

    public static void Write(ProfileGenerationPlan plan) => Write(plan, null);

    internal static void Write(ProfileGenerationPlan plan, Action<string>? published)
    {
        if (!plan.CanWrite)
        {
            throw new InvalidOperationException("Resolve generation errors first. Machine exceptions cannot be written to shared files.");
        }

        var fresh = Build(plan.Input);
        if (!fresh.CanWrite || !fresh.Files.SequenceEqual(plan.Files) ||
            fresh.Snapshot.Count != plan.Snapshot.Count ||
            fresh.Snapshot.Any(p => !plan.Snapshot.TryGetValue(p.Key, out var hash) || hash != p.Value))
        {
            throw new IOException("Stale generation plan. Review the source and output changes again.");
        }

        Publish(fresh, published);
    }

    // Stage on the destination volume. ReplaceFile keeps the previous file for rollback,
    // and Move without overwrite protects files that appeared after review.
    private static void Publish(ProfileGenerationPlan plan, Action<string>? published)
    {
        var root = plan.Input.Root;
        var staged = new List<(ProfileGenerationFile File, string Temp)>();
        var applied = new Stack<(ProfileGenerationFile File, string? Backup)>();
        var completed = false;
        try
        {
            foreach (var file in plan.Files.Where(f => f.Changed))
            {
                var destination = CheckedPath(root, file.Path);
                var directory = Path.GetDirectoryName(destination)!;
                Directory.CreateDirectory(directory);
                CheckedPath(root, file.Path);
                var temp = Path.Combine(directory, $".hc-{Guid.NewGuid():N}");
                if (file.Remove)
                {
                    staged.Add((file, temp));
                    continue;
                }
                using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                staged.Add((file, temp));
                stream.Write(Utf8.GetBytes(file.Content));
                if (!OperatingSystem.IsWindows() && file.Previous is not null)
                {
                    File.SetUnixFileMode(temp, File.GetUnixFileMode(destination));
                }
            }

            foreach (var (file, temp) in staged)
            {
                var destination = CheckedPath(root, file.Path);
                if (file.Previous is null)
                {
                    File.Move(temp, destination);
                    applied.Push((file, null));
                }
                else
                {
                    if (Hash(File.ReadAllBytes(destination)) != plan.Snapshot[file.Path])
                    {
                        throw new IOException($"Stale output: {file.Path}");
                    }

                    var backup = temp + ".old";
                    if (file.Remove)
                    {
                        File.Move(destination, backup);
                    }
                    else
                    {
                        File.Replace(temp, destination, backup);
                    }
                    applied.Push((file, backup));
                    if (Hash(File.ReadAllBytes(backup)) != plan.Snapshot[file.Path])
                    {
                        throw new IOException($"Concurrent edit to {file.Path}.");
                    }
                }
                published?.Invoke(file.Path);
            }

            completed = true;
        }
        finally
        {
            var failures = new List<Exception>();
            foreach (var (file, backup) in applied)
            {
                var path = file.Path;
                try
                {
                    if (completed)
                    {
                        if (backup is not null)
                        {
                            File.Delete(backup);
                        }
                    }
                    else
                    {
                        var destination = CheckedPath(root, path);
                        if (file.Remove)
                        {
                            File.Move(backup!, destination);
                            continue;
                        }
                        if (Hash(File.ReadAllBytes(destination)) != Hash(Utf8.GetBytes(file.Content)))
                        {
                            throw new IOException($"File changed during rollback: {path}. Backup: {backup}");
                        }

                        if (backup is null)
                        {
                            File.Delete(destination);
                        }
                        else
                        {
                            File.Move(backup, destination, true);
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failures.Add(e);
                }
            }

            foreach (var (_, temp) in staged)
            {
                File.Delete(temp);
            }

            if (failures.Count != 0)
            {
                throw new IOException("Check generation backups: " + string.Join(", ", failures.Select(e => e.Message)));
            }
        }
    }
}
