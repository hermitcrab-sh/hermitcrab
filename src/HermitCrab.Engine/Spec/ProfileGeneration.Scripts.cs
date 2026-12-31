using System.Text;
using System.Text.Json;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

public static partial class ProfileGeneration
{
    private static string Json(Action<Utf8JsonWriter> emit)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            emit(writer);
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static string JsonStrings(IEnumerable<string> values) => Json(writer =>
    {
        writer.WriteStartArray();
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }
        writer.WriteEndArray();
    });

    private const string Ignore = ".chezmoiignore";
    private const string Begin = "# BEGIN HermitCrab profile selection\n";
    private const string End = "# END HermitCrab profile selection\n";

    private static string Choose(string[] profiles) =>
        "{{- $hc := \"\" -}}\n" +
        "{{- if and (hasKey . \"profile\") (has .profile (list " +
        string.Join(' ', profiles.Select(p => $"\"{p}\"")) + ")) -}}\n" +
        "{{- $hc = printf \".hermitcrab/generated/%s/%s\" .profile (.chezmoi.os | replace \"darwin\" \"macos\") -}}\n" +
        "{{- end -}}\n";

    private static void Selector(ProfileGenerationPlan plan, string directory, string path, string name, bool template)
    {
        if (plan.Input.FlatStage)
        {
            // Only the selected OS payload enters the temporary source. No chezmoi profile is assigned.
            var payload = $"{directory}/{name}";
            plan.Add(path, template ? plan.Outputs[payload] : "{{ include \"" + payload + "\" }}");
            return;
        }

        var profiles = plan.Preview.Profiles.Keys.Order(StringComparer.Ordinal).ToArray();
        var include = template ? "includeTemplate $payload ." : "include $payload";
        plan.Add(path, Choose(profiles)
            + "{{- $active := printf \"%s/active.json\" $hc -}}\n"
            + "{{- if and $hc (stat (joinPath .chezmoi.sourceDir $active)) "
            + $"(has \"{name}\" (include $active | fromJson)) -}}}}\n"
            + $"{{{{- $payload := printf \"%s/{name}\" $hc -}}}}\n"
            + "{{ " + include + " }}{{ end -}}\n");
    }

    private static Range? IgnoreBlock(string text)
    {
        var begin = Begin.TrimEnd('\n');
        var end = End.TrimEnd('\n');
        var first = text.IndexOf(begin, StringComparison.Ordinal);
        var last = text.IndexOf(end, StringComparison.Ordinal);
        if (first < 0 && last < 0)
        {
            return null;
        }

        if (first < 0 || last <= first || first > 0 && text[first - 1] != '\n' || text[last - 1] != '\n' ||
            text.LastIndexOf(begin, StringComparison.Ordinal) != first || text.LastIndexOf(end, StringComparison.Ordinal) != last ||
            !LineEndsAt(first + begin.Length) || !LineEndsAt(last + end.Length))
        {
            throw new IOException($"Damaged selection block in {Ignore}.");
        }
        return first..(text.IndexOf('\n', last) + 1);

        bool LineEndsAt(int i) => text.AsSpan(i).StartsWith("\n") || text.AsSpan(i).StartsWith("\r\n");
    }

    private static void Selectors(ProfileGenerationPlan plan, string[] profiles)
    {
        var ignore = Read(plan, Ignore) ?? "";
        var block = Begin + "hermitcrab.yaml\nhermitcrab.lock.json\nfonts/**\nfleet/**\nBrewfile\nconfiguration.dsc.yaml\n"
            + "{{/* keep the preceding newline */}}\n" + Choose(profiles)
            + "{{- $ignore := printf \"%s/ignore\" $hc -}}\n"
            + "{{ if and $hc (stat (joinPath .chezmoi.sourceDir $ignore)) }}\n"
            + "{{ include $ignore }}{{ else }}\n**\n{{ end }}\n" + End;
        // Ignore rules are order-sensitive. Leave the user's prefix and suffix in place.
        plan.Add(Ignore, IgnoreBlock(ignore) is { } range
            ? ignore[..range.Start] + block + ignore[range.End..]
            : ignore + (ignore.Length > 0 && !ignore.EndsWith('\n') ? "\n" : "") + block);
    }

    private sealed partial class Target
    {
        private void Scripts()
        {
            var active = new List<string>();
            if (mise.Count > 0)
            {
                active.Add("config.toml");
            }
            if (scripts.Count > 0)
            {
                var data = $"{Directory}/items.json";
                plan.Add(data, ScriptInputs());
                foreach (var (path, text) in scripts)
                {
                    var name = "scripts/" + Path.GetFileName(path);
                    active.Add(name);
                    var body = path == Folders.WindowsFolders.SourcePath || path.StartsWith(ToolchainScripts.Prefix, StringComparison.Ordinal)
                        ? text.Replace("\"hermitcrab.yaml\"", $"\"{data}\"", StringComparison.Ordinal)
                        : text;
                    plan.Add($"{Directory}/{name}", body);
                    Selector(plan, Directory, path, name, true);
                }
            }
            plan.Add($"{Directory}/active.json", JsonStrings(active.Order(StringComparer.Ordinal)));
        }

        // The shipped toolchain and folder templates expect the legacy items shape.
        // Export only the fields these scripts consume, never notes, settings or checks.
        private string ScriptInputs() => Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartArray("items");
            foreach (var item in Items.Where(i => i.Kind is ItemKind.Toolchain or ItemKind.Folder))
            {
                writer.WriteStartObject();
                if (item.Kind == ItemKind.Toolchain)
                {
                    writer.WriteString("kind", "toolchain");
                    writer.WriteString("runtime", item.Runtime);
                    writer.WriteString("version", item.Version);
                    writer.WriteString("via", RuntimeCatalog.ViaName(item.Via!.Value));
                    writer.WriteBoolean("default", item.Default);
                }
                else
                {
                    writer.WriteString("kind", "folder");
                    writer.WriteString("folder", item.Folder);
                    writer.WriteString("path", item.Path);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        });

        private void PackageScript(string name)
        {
            var path = $"{Directory}/{name}";
            var hash = $"# {{{{ include \"{path}\" | sha256sum }}}}\n";
            scripts[RepoSetup.PackageScriptName + Extension] = Windows
                ? hash + "$ErrorActionPreference = 'Stop'\n"
                    + """$source = '{{ .chezmoi.sourceDir | replace "'" "''" }}'""" + "\n"
                    + $"winget configure -f (Join-Path $source '{path}')\nexit $LASTEXITCODE\n"
                : "#!/bin/sh\nset -eu\n" + hash
                    + """source='{{ .chezmoi.sourceDir | replace "'" "'\\''" }}'""" + "\n"
                    + "command -v brew >/dev/null 2>&1 || PATH=\"/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH\"\n"
                    + $"exec brew bundle --file=\"$source/{path}\" --no-upgrade\n";
        }

        private void Settings()
        {
            if (!preview.Items.Any(i => i.Kind == ItemKind.Setting))
            {
                return;
            }
            Read(plan, ProfileSettings.FileName);
            var input = plan.Input;
            var settings = Task.Run(() => ProfileSettings.ResolveForGenerationAsync(new LocalTransport(), input.Root,
                input.Yaml, preview, os, input.FlatStage, missingPins: input.MissingPins)).GetAwaiter().GetResult();
            plan.Problems.AddRange(settings.Diagnostics);
            Items.AddRange(settings.Items);
            foreach (var (path, content) in settings.Scripts)
            {
                if (Read(plan, path) != content)
                {
                    plan.Error($"Setting script changed during review: {path}.");
                }
                plan.References[path] = path;
                plan.ReviewScripts[path] = content;
            }
            foreach (var (path, wrapper) in settings.Files)
            {
                if (!scripts.TryAdd(path, wrapper))
                {
                    plan.Error($"Duplicate script target: {path}.");
                }
            }
        }
    }
}
