using System.Text;
using System.Text.Json.Nodes;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Processes;
using static HermitCrab.Engine.Spec.ProfileComposer;

namespace HermitCrab.Engine.Spec;

public static partial class ProfileExchange
{
    private const int MaxAssets = 512;

    private sealed record Asset(string Path, string Role)
    {
        public bool Font => Role == "font";
        public bool Script => Role is "check" or "apply";

        public bool Matches(string path)
        {
            if (string.Equals(Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return !Font || RepoFonts.IsFontFile(RepoFonts.FileName(path));
            }

            return Font && path.StartsWith(Path + "/", StringComparison.OrdinalIgnoreCase) &&
                RepoFonts.IsFontFile(RepoFonts.FileName(path));
        }
    }

    private static IEnumerable<Asset> References(IEnumerable<Request> items, bool validate = true)
    {
        foreach (var request in items)
        {
            var value = request.Choice.Display;
            switch (request.Kind)
            {
                case ItemKind.Font:
                    yield return new Asset(value, "font");
                    break;
                case ItemKind.Dotfile:
                    var parts = value.Split('/');
                    if (validate && ((!value.StartsWith('.') && !value.StartsWith("scripts/", StringComparison.Ordinal)) ||
                        parts.Any(p => p is "." or ".." || p.StartsWith("..", StringComparison.Ordinal)) ||
                        parts.Any(p => p.EndsWith(".tmpl", StringComparison.OrdinalIgnoreCase) ||
                            p.Split('_')[0].ToLowerInvariant() is "run" or "modify" or "symlink" or "remove" or "exact" &&
                            p.Contains('_')) ||
                        parts.Any(p => p.ToLowerInvariant() is ".git" or ".ssh" or ".gnupg" or ".aws" or
                            ".env" or ".netrc" or ".git-credentials" or ".npmrc" or ".hermitcrab" ||
                            p.StartsWith(".chezmoi", StringComparison.OrdinalIgnoreCase))))
                    {
                        throw new InvalidDataException($"Unsafe or unsupported dotfile: {value}");
                    }

                    var source = string.Join("/", parts.Select(p => p.StartsWith('.') ? "dot_" + p[1..] : p));
                    if (validate)
                    {
                        ValidatePath(source);
                    }

                    yield return new Asset(source, "dotfile");
                    break;
                case ItemKind.Setting when request.Choice is CustomSetting custom:
                    // Subset validates both paths before collection or review.
                    yield return new Asset(custom.Check, "check");
                    yield return new Asset(custom.Apply, "apply");
                    break;
            }
        }
    }

    private static IEnumerable<string> FontFiles(string root, string relative)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(InRepo(root, relative)))
        {
            var name = Path.GetFileName(entry);
            if (name.StartsWith('.'))
            {
                continue;
            }

            var child = relative + "/" + name;
            if (Directory.Exists(InRepo(root, child)))
            {
                foreach (var file in FontFiles(root, child))
                {
                    yield return file;
                }
            }
            else if (RepoFonts.IsFontFile(name))
            {
                yield return child;
            }
        }
    }

    private static JsonObject Collect(string root, List<Asset> references)
    {
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var asset in references.DistinctBy(a => a.Path))
        {
            if (asset.Role == "dotfile" && Path.Exists(InRepo(root, asset.Path + ".tmpl")))
            {
                throw new InvalidDataException($"Cannot export templated dotfile {asset.Path}.tmpl. Group bundles support plain dotfiles only.");
            }

            IEnumerable<string> files = asset.Font && Directory.Exists(InRepo(root, asset.Path))
                ? FontFiles(root, asset.Path) : [asset.Path];
            var found = false;
            foreach (var path in files)
            {
                if (paths.Add(path) && paths.Count > MaxAssets)
                {
                    throw new InvalidDataException("Too many assets for a group bundle.");
                }

                found = true;
            }

            if (!found)
            {
                throw new InvalidDataException($"No font files in {asset.Path}.");
            }
        }

        var result = new JsonObject();
        var remaining = MaxBundle / 2;
        foreach (var path in paths)
        {
            var bytes = RequiredFile(InRepo(root, path), remaining);
            remaining -= bytes.Length;
            result.Add(path, Convert.ToBase64String(bytes));
        }

        return result;
    }

    private static Dictionary<string, byte[]> Decode(JsonObject assets, List<Asset> references)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var fontNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxBundle / 2;
        foreach (var (path, encoded) in assets)
        {
            ValidatePath(path);
            var asset = references.FirstOrDefault(a => a.Matches(path) && path.StartsWith(a.Path, StringComparison.Ordinal));
            if (asset is null || asset.Font && path.Contains("/.", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unreferenced asset: {path}");
            }

            if (encoded is not JsonValue data || !data.TryGetValue<string>(out var base64))
            {
                throw new InvalidDataException($"Expected base64 bytes for {path}.");
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(base64);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException($"Invalid base64 for {path}.", ex);
            }

            remaining -= bytes.Length;
            if (files.Count >= MaxAssets || remaining < 0 || !files.TryAdd(path, bytes) ||
                files.Keys.Any(other => other.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(other + "/", StringComparison.OrdinalIgnoreCase)) ||
                asset.Font && !fontNames.Add(RepoFonts.FileName(path)))
            {
                throw new InvalidDataException($"Asset collision or size limit at {path}.");
            }

            if (asset.Script && (bytes.Length > MaxText || !IsText(bytes, out var script) || string.IsNullOrWhiteSpace(script)))
            {
                throw new InvalidDataException($"Script must be reviewable UTF-8 text: {path}");
            }
        }

        foreach (var reference in references)
        {
            if (!files.Keys.Any(p => reference.Matches(p) && p.StartsWith(reference.Path, StringComparison.Ordinal)))
            {
                throw new InvalidDataException($"Missing referenced {reference.Role}: {reference.Path}");
            }
        }

        return files;
    }

    private static bool IsText(byte[] bytes, out string value)
    {
        try
        {
            value = Utf8.GetString(bytes);
            return ToolText.IsPrintable(value.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\t', ' '));
        }
        catch (DecoderFallbackException)
        {
            value = "";
            return false;
        }
    }

    private static void Show(StringBuilder output, string prefix, string text)
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            output.Append(prefix).AppendLine(ToolText.Printable(line));
        }
    }

    private static void DescribeFile(StringBuilder output, string path, byte[] bytes, string prefix, bool font)
    {
        output.AppendLine($"{prefix}{path} ({bytes.Length} bytes, SHA256 {Hash(bytes)})");
        if (!font && IsText(bytes, out var text))
        {
            Show(output, prefix, text);
        }
        else
        {
            output.AppendLine($"{prefix}Binary or non-printable content. Inspect separately before accepting.");
        }
    }
}
