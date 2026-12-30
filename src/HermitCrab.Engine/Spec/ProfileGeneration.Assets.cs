using System.Text.RegularExpressions;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

public static partial class ProfileGeneration
{
    private static string Destination(string text)
    {
        var target = text.StartsWith("~/", StringComparison.Ordinal) ? text[2..] : text;
        if (!target.Split('/').All(p => SafeComponent(p) && !p.Contains('[') && !p.Contains(']')
            && !p.Contains('{') && !p.Contains('}') && !p.StartsWith('!') && !p.StartsWith('#')
            && !Regex.IsMatch(p, "^(?:dot|private|exact|readonly|executable|symlink|remove|modify|create|run|encrypted|literal|empty)_"))
            || target.StartsWith(".hermitcrab/", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("fonts/", StringComparison.OrdinalIgnoreCase)
            || target.EndsWith(".tmpl", StringComparison.OrdinalIgnoreCase)
            || target is "hermitcrab.yaml" or "hermitcrab.lock.json" or "Brewfile" or "configuration.dsc.yaml")
        {
            throw new IOException($"Unsafe or reserved dotfile destination: {text}");
        }
        return target;
    }

    private sealed partial class Target
    {
        private void Dotfile(SpecItem item, string text)
        {
            var target = Destination(text);
            var source = string.Join('/', target.Split('/').Select(p => p.StartsWith('.') ? "dot_" + p[1..] : p));
            var matches = new[] { source, source + ".tmpl" }
                .Where(p => File.Exists(CheckedPath(plan.Input.Root, p))).ToArray();
            if (matches.Length != 1)
            {
                plan.Error($"Expected exactly one source for {text}: {source} or {source}.tmpl.", item.Location);
                return;
            }

            if (dots.Any(d => d.Id.Equals(target, StringComparison.OrdinalIgnoreCase)))
            {
                plan.Error($"Duplicate dotfile destination {target}.", item.Location);
                return;
            }

            Remember(matches[0], target);
            Items.Add(item with { Path = "~/" + target });
            dots.Add(new(target));
        }

        private void Remember(string source, string destination)
        {
            using var stream = File.OpenRead(CheckedPath(plan.Input.Root, source));
            plan.Snapshot[source] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            plan.References[source] = destination;
        }

        private void Font(SpecItem item, string path)
        {
            var files = FontFiles(path).Order(StringComparer.Ordinal).ToArray();
            if (files.Length == 0)
            {
                plan.Error($"Missing font file or empty font family {path}.", item.Location);
                return;
            }

            foreach (var file in files)
            {
                Remember(file, file);
            }
            Items.Add(item with { Path = path });
            fonts.Add(new(path) { Files = files, Os = RepoFonts.Oses });
        }

        private IEnumerable<string> FontFiles(string path)
        {
            var full = CheckedPath(plan.Input.Root, path);
            if (System.IO.Directory.Exists(full))
            {
                foreach (var file in System.IO.Directory.EnumerateFileSystemEntries(full))
                {
                    var name = Path.GetFileName(file);
                    if (!name.StartsWith('.'))
                    {
                        foreach (var child in FontFiles($"{path}/{name}"))
                        {
                            yield return child;
                        }
                    }
                }
            }
            else if (File.Exists(full) && RepoFonts.IsFontFile(Path.GetFileName(path)))
            {
                yield return path;
            }
        }

        private void Assets(List<string> dotfiles)
        {
            var selected = dots.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            if (mise.Count != 0 && (selected.Contains(MiseConfigParser.TargetPath) ||
                File.Exists(CheckedPath(plan.Input.Root, "dot_config/mise/config.toml"))))
            {
                plan.Error("Generated mise configuration conflicts with an existing dotfile.");
            }

            var ignored = dotfiles.Select(Destination).Where(d => !selected.Contains(d)).Distinct().ToList();
            if (mise.Count == 0 && !selected.Contains(MiseConfigParser.TargetPath))
            {
                ignored.Add(MiseConfigParser.TargetPath);
            }
            plan.Add($"{Directory}/ignore", string.Concat(ignored.Select(p => p + "\n")));
            Sources.Add(new(NativeSourceKind.Chezmoi, "chezmoi", dots));
            Sources.Add(new(NativeSourceKind.Fonts, "fonts/", fonts));
            if (fonts.Count > 0)
            {
                var files = fonts.SelectMany(f => f.Files).Order(StringComparer.Ordinal).ToArray();
                if (files.Select(RepoFonts.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
                {
                    plan.Error("Selected font files would overwrite one another. Choose distinct file names.");
                }

                plan.Add($"{Directory}/fonts.json", JsonStrings(files));
                var script = RepoFonts.Script(os);
                // The legacy script scans the entire repo. Keep its OS-specific installation
                // body, but feed it an explicit allowlist, including files nested in a family.
                var body = script.IndexOf("{{- if $files -}}", StringComparison.Ordinal);
                scripts[RepoFonts.SourcePath(os)] = "{{ if true -}}\n"
                    + """{{- $source := .chezmoi.sourceDir | replace "\\" "/" -}}""" + "\n"
                    + $"{{{{- $files := include \"{Directory}/fonts.json\" | fromJson -}}}}\n"
                    + script[body..];
            }
        }
    }
}
