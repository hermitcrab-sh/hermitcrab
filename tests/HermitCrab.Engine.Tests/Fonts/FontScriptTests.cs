using System.Diagnostics;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Fonts;

/// <summary>The chezmoi scripts that install fonts, rendered by the real chezmoi when it's installed. The Mac one is run,
/// with a throwaway home folder; the Windows one is read by pwsh's own parser, and tests/e2e/windows-fonts.ps1 runs it on a
/// real Windows account.</summary>
[TestClass]
public sealed class FontScriptTests
{
    private const string Spec = """
        groups:
          base: {fonts: [fonts/Noted.ttf, fonts/Mono]}
          extra: {fonts: [fonts/Work.otf]}
          windows: {fonts: [fonts/Segoe]}
        profiles:
          personal: {includes: [base]}
          work: {includes: [base, extra]}
          pc: {includes: [base, windows]}
          empty: {includes: []}
        """;

    private string _dir = "";

    [TestInitialize]
    public void CreateRepo()
    {
        _dir = Directory.CreateTempSubdirectory("hermitcrab-fonts-").FullName;
        Write("hermitcrab.yaml", Spec);
        Write("fonts/Noted.ttf", "noted\0");
        Write("fonts/Segoe/Segoe.ttf", "segoe\0");
        Write("fonts/Work.otf", "work\0");
        Write("fonts/Mono/deep/It's [wght].TTF", "mono\0");
        Write("fonts/Mono/OFL.txt", "license");
        Write("fonts/._Noted.ttf", "junk");
    }

    [TestCleanup]
    public void DeleteRepo() => Directory.Delete(_dir, recursive: true);

    [TestMethod]
    public void The_mac_script_installs_this_machines_fonts_and_only_them()
    {
        Render(TargetOs.Linux, "personal").Trim().Should().BeEmpty("off macOS the script renders empty, which chezmoi skips");
        var home = Path.Combine(_dir, "home");
        var installed = Path.Combine(home, "Library", "Fonts");
        string[] Installed() => [.. Directory.EnumerateFiles(installed).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

        var script = Render(TargetOs.MacOS, "personal");
        Sh(script, home).Should().Contain("Installed Noted.ttf");
        Installed().Should().Equal("It's [wght].TTF", "Noted.ttf");
        Sh(script, home).Should().BeEmpty("they're all there already");

        File.WriteAllText(Path.Combine(installed, "Noted.ttf"), "an older one");
        Sh(Render(TargetOs.MacOS, "work"), home).Should().Contain("Installed Noted.ttf").And.Contain("Installed Work.otf");
        File.ReadAllText(Path.Combine(installed, "Noted.ttf")).Should().Be("noted\0");
        Installed().Should().Equal("It's [wght].TTF", "Noted.ttf", "Work.otf");

        Write("fonts/Noted.ttf", "a new version\0");
        Render(TargetOs.MacOS, "personal").Should().NotBe(script, "a changed font has to make chezmoi run it again");
    }

    [TestMethod]
    public void The_windows_script_is_powershell_and_names_this_machines_fonts()
    {
        var script = Render(TargetOs.Windows, "pc");

        script.Split('\n').Where(l => l.StartsWith("Install-HermitCrabFont (Text '", StringComparison.Ordinal))
            .Select(l => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(l.Split('\'')[1])))
            .Should().Equal("fonts/Mono/deep/It's [wght].TTF", "fonts/Noted.ttf", "fonts/Segoe/Segoe.ttf");
        Parse(script);

        Directory.Delete(Path.Combine(_dir, "fonts"), recursive: true);
        Render(TargetOs.Windows, "empty").Trim().Should().BeEmpty("with no fonts there's nothing to run");
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Render(TargetOs os, string profile)
    {
        var chezmoi = new[] { "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi", "/home/linuxbrew/.linuxbrew/bin/chezmoi" }.FirstOrDefault(File.Exists);
        if (chezmoi is null || OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("chezmoi isn't installed here, so the script isn't rendered.");
        }

        var plan = ProfileGeneration.Plan(_dir, Spec, profile, os);
        plan.HasErrors.Should().BeFalse(string.Join("\n", plan.Diagnostics));
        var template = plan.Files.SingleOrDefault(f => f.Path == $"{plan.OutputDirectory}/scripts/{Path.GetFileName(RepoFonts.SourcePath(os))}")?.Content;
        if (template is null)
        {
            return "";
        }
        template.Should().Contain("fonts.json").And.NotContain("hermitcrab.yaml");
        var list = plan.Files.Single(f => f.Path == $"{plan.OutputDirectory}/fonts.json");
        Write(list.Path, list.Content);
        var config = Path.Combine(_dir, "chezmoi.toml");
        File.WriteAllText(config, $"[data]\nprofile = \"{profile}\"\n");
        return Run(new ProcessStartInfo(chezmoi, ["--source", _dir, "--config", config,
            "--persistent-state", Path.Combine(_dir, "state.boltdb"), "--no-tty", "execute-template"]), template);
    }

    private string Sh(string script, string home)
    {
        var file = Path.Combine(_dir, "install.sh");
        File.WriteAllText(file, script);
        var start = new ProcessStartInfo("/bin/sh", [file]);
        start.Environment["HOME"] = home;
        return Run(start);
    }

    private void Parse(string script)
    {
        var pwsh = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Combine(d, "pwsh")).FirstOrDefault(File.Exists);
        if (pwsh is null)
        {
            return;
        }

        var file = Path.Combine(_dir, "install.ps1");
        File.WriteAllText(file, script);
        var start = new ProcessStartInfo(pwsh, ["-NoProfile", "-NonInteractive", "-Command",
            "$t = $null; $e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile($env:HC_PS1, [ref]$t, [ref]$e); $e | ForEach-Object { $_.Message }; exit $e.Count"]);
        start.Environment["HC_PS1"] = file;
        Run(start);
    }

    // What it printed; one that fails, or runs past the timeout, fails the test.
    private static string Run(ProcessStartInfo start, string input = "")
    {
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        if (!process.WaitForExit(TimeSpan.FromSeconds(20)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{start.FileName} didn't finish in 20s.");
        }

        process.ExitCode.Should().Be(0, stdout.Result + stderr.Result);
        return stdout.Result;
    }
}
