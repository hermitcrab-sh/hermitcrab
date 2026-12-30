using System.Diagnostics;
using System.Text.Json;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ProfileGenerationRenderTests
{
    private const string Yaml = """
        groups:
          base:
            dotfiles: [scripts/backup.sh, .workrc]
          development:
            fonts: ["fonts/Test Family"]
            toolchains:
              node: {via: fnm, versions: ["22", "24"], default: "24"}
              python: {via: mise, versions: ["3.13", "3.14"], default: "3.14"}
          dock:
            settings:
              macos:
                dock:
                  check: .hermitcrab/settings/check.sh
                  apply: .hermitcrab/settings/apply.sh
        profiles:
          office: {includes: [base, development, dock]}
          personal: {includes: [base], excludes: [dotfiles..workrc]}
        """;

    private const string Ignore = ".chezmoiignore";
    private const string Mise = "dot_config/mise/config.toml.tmpl";
    private const string MiseInstall = RepoSetup.MiseScriptName + ".sh.tmpl";
    private const string Brew = RepoSetup.PackageScriptName + ".sh.tmpl";
    private const string Winget = RepoSetup.PackageScriptName + ".ps1.tmpl";
    private static readonly string Fnm = ToolchainScripts.SourcePath("install-node-fnm", TargetOs.MacOS);
    private static readonly string WindowsFnm = ToolchainScripts.SourcePath("install-node-fnm", TargetOs.Windows);
    private static readonly string Fonts = RepoFonts.SourcePath(TargetOs.MacOS);

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("hermitcrab-profile-render-");
    private string Source => Path.Combine(root.FullName, "source");
    private string Destination => Path.Combine(root.FullName, "destination");
    private string setting = "";

    [TestInitialize]
    public void Generate()
    {
        Directory.CreateDirectory(Destination);
        Put(Ignore, "existing-rule\n");
        Put("scripts/backup.sh", "echo backup-fixture\n");
        Put("dot_workrc", "office-only\n");
        Put("fonts/Test Family/Regular/Test.ttf", "regular fixture");
        Put("fonts/Test Family/Bold.otf", "bold fixture");
        Put("fonts/Unselected.ttf", "unselected fixture");
        Put(".hermitcrab/settings/check.sh", "echo check-only\n");
        Put(".hermitcrab/settings/apply.sh", "echo office-dock\n");
        var office = Generate("office", TargetOs.MacOS);
        setting = office.Spec.Items.Single(i => i.Kind == ItemKind.Setting).Apply!;
    }

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    private void Put(string relative, string content)
    {
        var path = Path.Combine(Source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private ProfileGenerationPlan Generate(string profile, TargetOs os, string yaml = Yaml)
    {
        Put(SpecLoader.FileName, yaml);
        var plan = ProfileGeneration.Plan(Source, yaml, profile, os);
        plan.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        ProfileGeneration.Write(plan);
        return plan;
    }

    [TestMethod]
    public void Folder_script_uses_the_selected_windows_items_without_reading_the_composition_as_a_legacy_spec()
    {
        const string yaml = """
            groups: {work: {folders: {documents: 'C:\New\Documents'}}}
            profiles: {office: {includes: [work]}, personal: {includes: []}}
            """;
        Generate("office", TargetOs.Windows, yaml);
        Generate("personal", TargetOs.Windows, yaml);
        const string path = HermitCrab.Engine.Folders.WindowsFolders.SourcePath;
        Render("office", "windows", path)[path].Should().Contain(@"C:\New\Documents");
        Render("personal", "windows", path)[path].Should().BeNullOrWhiteSpace();
    }

    [TestMethod]
    public void Profiles_select_only_their_own_scripts_assets_and_mise_config()
    {
        Generate("personal", TargetOs.MacOS);
        string[] paths = [Ignore, setting, Fonts, Fnm, Mise, MiseInstall, Brew];
        var office = Render("office", "darwin", paths);
        var personal = Render("personal", "darwin", paths);

        foreach (var selection in new[] { office, personal })
        {
            var rules = selection[Ignore].Split('\n');
            rules.Should().Contain(["existing-rule", "hermitcrab.yaml", "hermitcrab.lock.json", "fonts/**"]);
            rules.Should().NotContain("**").And.NotContain("scripts/backup.sh").And.NotContain("scripts/**");
        }
        office[Ignore].Should().NotContain(".workrc").And.NotContain(".config/mise/config.toml");
        personal[Ignore].Split('\n').Should().Contain([".workrc", ".config/mise/config.toml"]);
        office[setting].Should().StartWith("#!/bin/sh\n").And.Contain("echo office-dock").And.NotContain("check-only");
        office[Fonts].Should().Contain("install_font 'fonts/Test Family/Regular/Test.ttf'")
            .And.Contain("install_font 'fonts/Test Family/Bold.otf'").And.NotContain("Unselected");
        office[Fnm].Split('\n').Where(l => l.StartsWith("fnm ", StringComparison.Ordinal))
            .Should().Equal("fnm install 24", "fnm install 22", "fnm default 24");
        office[Mise].Trim().Should().Be("[tools]\npython = [\"3.14\", \"3.13\"]");
        office[MiseInstall].Should().Contain("exec mise install");
        office[Brew].Should().Contain("exec brew bundle").And.Contain("/office/macos/Brewfile");
        foreach (var path in paths.Skip(1))
        {
            personal[path].Should().BeEmpty($"personal does not select {path}");
        }
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("unknown")]
    [DataRow("personal")]
    public void Missing_unknown_and_not_yet_generated_profiles_activate_nothing(string? profile)
    {
        var output = Render(profile, "darwin", Ignore, setting, Fonts, Fnm, Mise, MiseInstall, Brew);
        output[Ignore].Split('\n').Should().Contain("**");
        output.Where(p => p.Key != Ignore).Should().OnlyContain(p => p.Value.Length == 0);
    }

    [TestMethod]
    public void Switching_os_selects_the_matching_package_file_and_shell_only()
    {
        Generate("office", TargetOs.Windows);
        string[] paths = [setting, Fonts, Fnm, WindowsFnm, Winget, Brew];
        var windows = Render("office", "windows", paths);
        windows[Winget].Should().Contain("winget configure").And.Contain("/office/windows/configuration.dsc.yaml");
        windows[WindowsFnm].Should().Contain("fnm install 22").And.Contain("fnm default 24");
        foreach (var path in new[] { setting, Fonts, Fnm, Brew })
        {
            windows[path].Should().BeEmpty();
        }
        var mac = Render("office", "darwin", paths);
        mac[WindowsFnm].Should().BeEmpty();
        mac[Winget].Should().BeEmpty();
        mac[setting].Should().Contain("echo office-dock");
    }

    [TestMethod]
    public void Dropping_a_setting_disables_its_existing_wrapper_without_breaking_other_selectors()
    {
        Render("office", "darwin", setting)[setting].Should().Contain("echo office-dock");
        Generate("office", TargetOs.MacOS, Yaml.Replace("development, dock]", "development]", StringComparison.Ordinal));
        File.Exists(Path.Combine(Source, setting)).Should().BeTrue();
        var rendered = Render("office", "darwin", setting, Fnm);
        rendered[setting].Should().BeEmpty();
        rendered[Fnm].Should().Contain("fnm default 24");
    }

    private Dictionary<string, string> Render(string? profile, string os, params string[] paths)
    {
        var chezmoi = new[] { "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi", "/home/linuxbrew/.linuxbrew/bin/chezmoi" }
            .FirstOrDefault(File.Exists);
        if (chezmoi is null || OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Rendering requires a local chezmoi binary.");
        }

        var home = root.CreateSubdirectory("home").FullName;
        var config = Path.Combine(root.FullName, "chezmoi.toml");
        File.WriteAllText(config, "[data]\n" + (profile is null ? "" : $"profile = \"{profile}\"\n"));
        var start = new ProcessStartInfo(chezmoi, ["--source", Source, "--destination", Destination,
            "--config", config, "--persistent-state", Path.Combine(root.FullName, "state.boltdb"),
            "--no-tty", "execute-template"])
        {
            WorkingDirectory = root.FullName,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment.Clear();
        start.Environment["HOME"] = home;
        start.Environment["TMPDIR"] = root.FullName;

        // Pass another OS as template data, keeping the selectors and all their nested includes intact.
        var context = OperatingSystem.IsMacOS() && os == "darwin" ? "."
            : $"(dict \"chezmoi\" (dict \"sourceDir\" .chezmoi.sourceDir \"os\" \"{os}\")"
                + (profile is null ? ")" : " \"profile\" .profile)");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        foreach (var path in paths)
        {
            process.StandardInput.WriteLine($"{{{{ includeTemplate \"{path}\" {context} | toJson }}}}");
        }
        process.StandardInput.Close();
        if (!process.WaitForExit(TimeSpan.FromSeconds(20)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("chezmoi execute-template timed out.");
        }
        process.ExitCode.Should().Be(0, error.GetAwaiter().GetResult());
        Directory.EnumerateFileSystemEntries(Destination).Should().BeEmpty();

        var lines = output.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(paths.Length);
        return paths.Zip(lines).ToDictionary(pair => pair.First, pair =>
        {
            using var json = JsonDocument.Parse(pair.Second);
            return json.RootElement.GetString()!;
        });
    }
}
