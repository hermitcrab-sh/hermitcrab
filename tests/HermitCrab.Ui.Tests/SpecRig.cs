using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Tests;

/// <summary>Profile declarations, generated package and mise files, scripts and fleet history on a fake Mac.</summary>
internal static class SpecRig
{
    public const string WorkBrew = ".hermitcrab/generated/work/macos/Brewfile";
    public const string HomeBrew = ".hermitcrab/generated/home/macos/Brewfile";
    public const string WorkWinget = ".hermitcrab/generated/work/windows/configuration.dsc.yaml";
    public const string HomeWinget = ".hermitcrab/generated/home/windows/configuration.dsc.yaml";
    public const string WorkMise = ".hermitcrab/generated/work/macos/config.toml";

    public const string Spec = """
        groups:
          tools:
            cli:
              - id: ripgrep
                note: Fast grep.

            settings:
              macos:
                caps-to-escape:
                  check: .hermitcrab/settings/check.sh
                  apply: .hermitcrab/settings/set.sh
        profiles:
          work: {includes: [tools]}
          home: {includes: []}
        """;

    public const string Brewfile = """
        tap "homebrew/bundle"
        brew "git"
        brew "ripgrep"
        cask "ghostty"

        """;

    public static readonly CatalogItem Ripgrep = new(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew, Note = "Fast grep.", Location = new(4, 9) },
        new NativeEntry("ripgrep") { Subtype = "brew", File = WorkBrew, Location = new(3, 1) }) { InSpec = true };

    public static readonly CatalogItem Git = new(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew },
        new NativeEntry("git") { Subtype = "brew", File = WorkBrew, Location = new(2, 1) });

    public static readonly CatalogItem Awscli = new(new SpecItem("awscli", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["work"] },
        new NativeEntry("awscli") { Subtype = "brew", File = WorkBrew, Profile = "work", Location = new(1, 1) });

    public static readonly CatalogItem Caps = new(new SpecItem("caps-to-escape", ItemKind.Setting)
    {
        Os = [TargetOs.MacOS],
        Check = "hidutil property --get UserKeyMapping",
        Apply = ".chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl",
        Location = new(9, 9),
    }, null) { InSpec = true };

    public static readonly CatalogItem Zshrc = StatusRig.Zshrc;

    public static StatusRig.Rig Build(StatusRig.Rig? rig = null)
    {
        rig ??= StatusRig.Build(items: [Ripgrep, Git, Awscli, Caps, Zshrc], profile: "work", repoProfiles: ["work", "home"]);
        rig.Transport
            .WithFile("/repo/hermitcrab.yaml", Spec)
            .WithFile("/repo/" + WorkBrew, Brewfile)
            .WithFile("/repo/" + HomeBrew, "cask \"steam\"\n")
            .WithFile("/repo/" + WorkWinget, "properties:\n  configurationVersion: 0.2.0\n")
            .WithFile("/repo/" + WorkMise, "[tools]\nnode = \"22\"\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", "brew bundle\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", "winget configure\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl", "#!/bin/sh\nhidutil property --set '{}'\n")
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("status"),
                Results.Ok($" M {WorkBrew}\n?? {HomeBrew}\n M fleet/test-mac.yaml\n"))
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("diff") && c.Arguments.Contains(WorkBrew),
                Results.Ok("diff --git a/Brewfile b/Brewfile\n@@ -2,0 +3 @@\n+brew \"ripgrep\"\n"));
        return rig;
    }

    public const string ProfileSpec = """
        groups:
          tools:
            cli:
              - id: ripgrep
                note: Fast grep.
          keyboard:
            settings:
              macos:
                caps-to-escape:
                  check: .hermitcrab/settings/check.sh
                  apply: .hermitcrab/settings/set.sh
        profiles:
          work: {includes: [tools]}
          home: {includes: [keyboard]}
        """;

    public static StatusRig.Rig BuildProfiles()
    {
        var caps = new CatalogItem(Caps.Item with { Profiles = ["home"] }, null) { InSpec = true };
        var rig = StatusRig.Build(items: [Ripgrep, Git, caps], profile: "work", repoProfiles: ["work", "home"]);
        rig.Transport
            .WithFile("/repo/hermitcrab.yaml", ProfileSpec)
            .WithFile("/repo/" + WorkBrew, "brew \"ripgrep\"\n")
            .WithFile("/repo/" + HomeBrew, "cask \"steam\"\n")
            .WithFile("/repo/" + WorkMise, "[tools]\nnode = \"22\"\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", "brew bundle\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl", "#!/bin/sh\nhidutil property --set '{}'\n")
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("status"), Results.Ok(""));
        return rig;
    }

    /// <summary>The first rig's repo on a machine with no profile, of a repo without any: no tags, no filter.</summary>
    public static StatusRig.Rig BuildWithoutProfiles() =>
        Build(StatusRig.Build(items: [Ripgrep, Git, Caps, Zshrc], profile: null, repoProfiles: []));

    /// <summary>The rig's repo with another machine's fleet file beside this Mac's (which the check writes, and
    /// <see cref="Build"/>'s git status has changed), as git lists them.</summary>
    public static StatusRig.Rig WithFleet(StatusRig.Rig rig)
    {
        rig.Transport
            .WithFile("/repo/fleet/build-box.yaml", "host: build-box\n")
            .Expect(c => c.Executable == "git" && c.Arguments.Contains("ls-files"), Results.Ok("fleet/build-box.yaml\nfleet/test-mac.yaml\n"));
        return rig;
    }

    public static async Task<SpecViewModel> Checked(StatusRig.Rig rig)
    {
        await rig.Status.CheckAsync();
        return new SpecViewModel(rig.Status);
    }
}
