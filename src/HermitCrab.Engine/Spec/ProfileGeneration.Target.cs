using System.Text.RegularExpressions;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Spec.ProfileComposer;

namespace HermitCrab.Engine.Spec;

public static partial class ProfileGeneration
{
    private static readonly Dictionary<string, (string Brew, string Winget, bool Cask)> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vscode"] = ("visual-studio-code", "Microsoft.VisualStudioCode", true),
        ["chrome"] = ("google-chrome", "Google.Chrome", true),
        ["docker"] = ("docker-desktop", "Docker.DockerDesktop", true),
        ["rider"] = ("rider", "JetBrains.Rider", true),
        ["teams"] = ("microsoft-teams", "Microsoft.Teams", true),
        ["slack"] = ("slack", "SlackTechnologies.Slack", true),
        ["git"] = ("git", "Git.Git", false),
        ["ripgrep"] = ("ripgrep", "BurntSushi.ripgrep.MSVC", false),
        ["jq"] = ("jq", "jqlang.jq", false),
        ["mise"] = ("mise", "jdx.mise", false),
        ["fnm"] = ("fnm", "Schniz.fnm", false),
    };

    internal static (string Id, PackageBackend Backend, bool Cask)? PackageIdentity(string id, TargetOs os)
    {
        if (Aliases.TryGetValue(id, out var alias))
        {
            return os == TargetOs.Windows ? (alias.Winget, PackageBackend.Winget, false) : (alias.Brew, PackageBackend.Brew, alias.Cask);
        }
        return id.Split(':', 2) switch
        {
            ["winget", var name] => (name, PackageBackend.Winget, false),
            ["brew" or "cask", var name] => (name, PackageBackend.Brew, id.StartsWith("cask:", StringComparison.Ordinal)),
            _ => null,
        };
    }

    private sealed partial class Target(ProfileGenerationPlan plan, ProfilePreview preview, TargetOs os, HashSet<string> excludes)
    {
        public string Directory { get; } = $"{Generated}/{preview.SelectedProfile}/{RuntimeCatalog.OsName(os)}";
        public List<SpecItem> Items { get; } = [];
        public List<NativeSource> Sources { get; } = [];
        private readonly Dictionary<string, (SpecItem Item, bool Cask)> packages = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> prerequisites = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<NativeEntry> fonts = [];
        private readonly List<NativeEntry> dots = [];
        private readonly List<string> mise = [];
        private readonly Dictionary<string, string> scripts = new(StringComparer.Ordinal);
        private bool Windows => os == TargetOs.Windows;
        private PackageBackend Manager => Windows ? PackageBackend.Winget : PackageBackend.Brew;
        private string Extension => Windows ? ".ps1.tmpl" : ".sh.tmpl";

        public void Render(List<string> dotfiles)
        {
            foreach (var entry in preview.Items)
            {
                var item = new SpecItem(entry.Key, entry.Kind) { Os = [os], Location = entry.Locations.LastOrDefault() };
                switch (entry.Choice)
                {
                    case ToolchainChoice runtime:
                        Runtime(item, runtime);
                        break;
                    case PackageChoice package:
                        Package(item with { Stage = package.Stage, Note = package.Note, Recipe = package.Recipe,
                            SetupCheck = package.SetupCheck, SetupLaunch = package.SetupLaunch, SetupWait = package.SetupWait }, package.Id);
                        break;
                    case TextChoice text when entry.Kind == ItemKind.Package:
                        Package(item, text.Text);
                        break;
                    case TextChoice text when entry.Kind == ItemKind.Font:
                        Font(item, text.Text);
                        break;
                    case TextChoice text when entry.Kind == ItemKind.Dotfile:
                        Dotfile(item, text.Text);
                        break;
                    case TextChoice text when entry.Kind == ItemKind.Folder:
                        var folder = entry.Key["folders.".Length..];
                        if (text.Text.Split('/', '\\').Any(p => p is "." or "..") ||
                            folder == WindowsFolders.Dropbox && !WindowsFolders.EndsInDropbox(text.Text))
                        {
                            plan.Error($"Unsafe destination for {entry.Key}: {text.Text}", item.Location);
                        }
                        Items.Add(item with { Folder = folder, Path = text.Text });
                        if (folder == WindowsFolders.Dropbox)
                        {
                            Warn("Move Dropbox manually in Dropbox preferences.", item.Location);
                        }
                        else
                        {
                            scripts[WindowsFolders.SourcePath] = WindowsFolders.Script();
                            Warn($"Review the current location of {folder} before moving it to {text.Text}.", item.Location);
                        }
                        break;
                    case TextChoice text:
                        Items.Add(item with { Note = text.Text });
                        break;
                    default:
                        if (entry.Kind != ItemKind.Setting)
                        {
                            plan.Error($"Missing typed choice for {entry.Key}.", item.Location);
                        }
                        break;
                }
            }

            Settings();
            Packages();
            Assets(dotfiles);
            Scripts();
            foreach (var duplicate in Items.GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                plan.Error($"Conflicting effective ID {duplicate.Key}.", duplicate.Last().Location);
            }
        }

        private void Warn(string message, SourceLocation at) => plan.Problems.Add(new(DiagnosticSeverity.Warning, message, at));

        private void Package(SpecItem item, string id)
        {
            if (PackageIdentity(id, os) is not { } package)
            {
                plan.Error($"Unknown package {id}. Use brew:name, cask:name or winget:Publisher.Name.", item.Location);
                return;
            }
            if (id.Split(':', 2) is [var manager, var native])
            {
                if (!Regex.IsMatch(native, manager == "winget" ? @"\A[A-Za-z0-9][A-Za-z0-9_.-]*\z"
                    : @"\A[A-Za-z0-9][A-Za-z0-9_+@.-]*(?:/[A-Za-z0-9][A-Za-z0-9_+@.-]*){0,2}\z"))
                {
                    plan.Error($"Invalid native package ID for {manager}.", item.Location);
                    return;
                }
            }

            if (package.Backend != Manager)
            {
                return;
            }
            if (package.Cask && os == TargetOs.Linux)
            {
                Warn($"Skipping macOS cask {package.Id} on Linux.", item.Location);
                return;
            }
            AddPackage(item with { Id = package.Id, Backend = Manager }, package.Cask);
        }

        private void AddPackage(SpecItem item, bool cask)
        {
            if (packages.TryGetValue(item.Id, out var other))
            {
                if (cask != other.Cask || item.Kind != other.Item.Kind || item.Stage != other.Item.Stage ||
                    item.Recipe != other.Item.Recipe || item.Note != other.Item.Note || item.SetupCheck != other.Item.SetupCheck ||
                    item.SetupLaunch != other.Item.SetupLaunch || item.SetupWait != other.Item.SetupWait)
                {
                    plan.Error($"Conflicting requests for {item.Id} at {other.Item.Location} and {item.Location}.", item.Location);
                }
                return;
            }
            packages.Add(item.Id, (item, cask));
        }

        private void Require(string id, SourceLocation at)
        {
            if (excludes.Any(key => key is not null && (key.StartsWith("cli.", StringComparison.Ordinal) || key.StartsWith("apps.", StringComparison.Ordinal))
                && (key.EndsWith("." + id, StringComparison.OrdinalIgnoreCase) || key.EndsWith(":" + id, StringComparison.OrdinalIgnoreCase)
                    || Aliases.TryGetValue(key[(key.IndexOf('.') + 1)..], out var alias) && (Windows ? alias.Winget : alias.Brew) == id)))
            {
                plan.Error($"Required prerequisite {id} was excluded.", at);
            }
            prerequisites.Add(id);
            if (!packages.ContainsKey(id))
            {
                AddPackage(new(id, ItemKind.Package) { Backend = Manager, Os = [os], Location = at }, false);
            }
        }

        private void Runtime(SpecItem item, ToolchainChoice choice)
        {
            var install = choice.Runtime.Installer(choice.Via, os);
            if (install is null)
            {
                plan.Error($"Unsupported installer for {item.Id}.", item.Location);
                return;
            }

            if (install.NeedsTool is { } key)
            {
                var tool = RuntimeCatalog.Tools[key];
                if ((Windows ? tool.Winget : tool.Brew) is { } toolId && !(Windows && tool.WingetByScript))
                {
                    Require(toolId, item.Location);
                }
            }

            if (install.Script is { } script)
            {
                if (!Windows)
                {
                    foreach (var dependency in RuntimeCatalog.Scripts[script].BrewPrerequisites)
                    {
                        Require(dependency, item.Location);
                    }
                }

                var path = ToolchainScripts.SourcePath(script, os);
                scripts[path] = ToolchainScripts.For(choice.Runtime, install).Single(f => f.Path == path).Text;
            }

            if (install.Sudo || install.Winget is not null)
            {
                Warn($"Review administrator approval before installing {choice.Runtime.Name}.", item.Location);
            }

            var versions = choice.Versions.OrderByDescending(v => v == choice.Default).ThenBy(v => v, StringComparer.Ordinal).ToList();
            if (install.Mise is { } name)
            {
                mise.Add($"{name} = [{string.Join(", ", versions.Select(v => $"\"{v}\""))}]\n");
            }

            foreach (var version in versions)
            {
                if (Windows && choice is { Runtime.Id: "dotnet", Via: ToolchainInstaller.Official }
                    && !Regex.IsMatch(version, @"\A[1-9][0-9]*\z"))
                {
                    plan.Error("Official .NET on Windows requires an SDK major, for example \"10\".", item.Location);
                    continue;
                }

                var winget = install.WingetFor(version);
                var runtime = item with { Id = $"{item.Id}.{version}", Runtime = choice.Runtime.Id,
                    Via = choice.Via, Version = version, Default = choice.Default == version,
                    Backend = install.Mise is not null ? PackageBackend.Mise : winget is not null ? PackageBackend.Winget : null };
                Items.Add(runtime);
                if (winget is not null)
                {
                    prerequisites.Add(winget);
                    AddPackage(runtime with { Id = winget }, false);
                }
            }
        }

        private void Packages()
        {
            var ordered = packages.Values.OrderBy(p => prerequisites.Contains(p.Item.Id) ? 0 : p.Item.Stage ?? int.MaxValue)
                .ThenBy(p => p.Item.Id, StringComparer.Ordinal).ToList();
            Items.AddRange(ordered.Select(p => p.Item).Where(i => i.Kind == ItemKind.Package));
            if (ordered.Count > 0)
            {
                var name = Windows ? Workspace.WingetConfigurationName : Workspace.BrewfileName;
                var path = $"{Directory}/{name}";
                string Native(IEnumerable<(SpecItem Item, bool Cask)> rows) => Windows
                    ? RepoSetup.WingetConfiguration([.. rows.Select(p => (p.Item.Id, "winget"))])
                    : string.Concat(rows.Select(p => $"{(p.Cask ? "cask" : "brew")} \"{p.Item.Id}\"\n"));
                var text = Native(ordered);
                plan.Add(path, text);
                var source = Windows ? WingetConfigurationParser.Parse(text).ToNativeSource(path) : BrewfileParser.Parse(text, path);
                Sources.Add(plan.Input.FlatStage
                    ? source with { Entries = [.. source.Entries.Select(e => e with { File = path })] }
                    : source.ForProfile(preview.SelectedProfile!));
                foreach (var stage in ordered.GroupBy(p => prerequisites.Contains(p.Item.Id) ? 0 : p.Item.Stage))
                {
                    var prefix = stage.Key switch { 0 => "prerequisites", null => "final", int n => $"stage-{n:D10}" };
                    plan.Add($"{Directory}/{prefix}/{name}", Native(stage));
                }

                PackageScript(name);
            }

            if (mise.Count != 0)
            {
                var content = "[tools]\n" + string.Concat(mise.Order(StringComparer.Ordinal));
                var path = $"{Directory}/config.toml";
                plan.Add(path, content);
                Sources.Add(MiseConfigParser.Parse(content, path));
                Selector(plan, Directory, "dot_config/mise/config.toml.tmpl", "config.toml", false);
                scripts[RepoSetup.MiseScriptName + Extension] = Windows ? RepoSetup.MiseWindowsScript : RepoSetup.MiseScript;
            }
        }
    }
}
