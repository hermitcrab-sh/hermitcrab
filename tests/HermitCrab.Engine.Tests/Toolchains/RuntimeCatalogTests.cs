using System.Text.RegularExpressions;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Toolchains;

[TestClass]
public sealed class RuntimeCatalogTests
{
    private static Runtime Find(string id) => RuntimeCatalog.Find(id)!;

    [TestMethod]
    public void Mise_installs_every_runtime_fnm_only_node_and_official_means_each_oss_own_installer()
    {
        RuntimeCatalog.All.Select(r => r.Id).Should().Equal("node", "python", "dotnet", "rust");
        Find("node").Offered(TargetOs.MacOS).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Fnm, ToolchainInstaller.Official);
        Find("node").Offered(TargetOs.Linux).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Fnm);
        Find("node").Offered(TargetOs.Windows).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Fnm);
        Find("python").Offered(TargetOs.Windows).Should().Equal(ToolchainInstaller.Mise, ToolchainInstaller.Official);

        Find("dotnet").Installer(ToolchainInstaller.Official, TargetOs.Windows)!.WingetFor("10").Should().Be("Microsoft.DotNet.SDK.10");
        Find("node").Installer(ToolchainInstaller.Official, TargetOs.MacOS)!.Sudo.Should().BeTrue();
        Find("python").Installer(ToolchainInstaller.Official, TargetOs.MacOS)!.Sudo.Should().BeTrue();
        Find("rust").Installer(ToolchainInstaller.Official, TargetOs.MacOS)!.Sudo.Should().BeFalse();
    }

    /// <summary>John's call: system-wide, where IDEs like Rider look, by default; per user when the spec says so.</summary>
    [TestMethod]
    public void Official_dotnet_on_a_mac_is_microsofts_pkg_unless_the_spec_asks_for_the_per_user_script()
    {
        var dotnet = Find("dotnet");

        dotnet.Installer(ToolchainInstaller.Official, TargetOs.MacOS).Should().BeEquivalentTo(
            new { Owner = "Microsoft's .pkg installer", Script = "install-dotnet-pkg", Sudo = true, Variant = "system" });
        dotnet.Installer(ToolchainInstaller.Official, TargetOs.MacOS, "user").Should().BeEquivalentTo(
            new { Owner = "Microsoft's dotnet-install script", Script = "install-dotnet-official", Sudo = false });
        dotnet.Installer(ToolchainInstaller.Official, TargetOs.Linux)!.Owner.Should().Be("Microsoft's dotnet-install script", "Linux stays as it was");
        dotnet.Installer(ToolchainInstaller.Official, TargetOs.Windows, "user").Should().BeNull();
        dotnet.Choices(TargetOs.MacOS).Select(i => (i.Via, i.Variant)).Should().Equal(("mise", null), ("official", "system"), ("official", "user"));
        dotnet.Variants(ToolchainInstaller.Official).Should().Equal("system", "user");
    }

    /// <summary>John's call: python.org deprecated its full installer in 3.14; the install manager replaces it, from
    /// python.org's MSI (the docs' advanced install), which an administrator installs once into Program Files.</summary>
    [TestMethod]
    public void Official_python_on_windows_is_the_install_manager_from_its_msi()
    {
        var manager = Find("python").Installer(ToolchainInstaller.Official, TargetOs.Windows)!;

        manager.Should().BeEquivalentTo(new { Owner = "the Python install manager", Script = "install-python-manager", Winget = (string?)null });
        RuntimeCatalog.MsiFor(manager).Should().Be(new InstallMsi(
            "https://www.python.org/ftp/python/pymanager/python-manager-26.4.msi", "AB8C6B8A484525B000E8E9453FDE0ED6CDEF762DD433622725696A8E1EF2DF4E"));
        manager.Probe!.Alternatives.Should().Equal("{programfiles}\\PyManager\\pymanager.exe");
        manager.Shell.Should().Contain("%LocalAppData%\\Python\\bin");
        RuntimeCatalog.All.SelectMany(r => r.Installs).Where(i => RuntimeCatalog.MsiFor(i) is not null).Should().Equal(manager);
    }

    [TestMethod]
    public void Every_script_probe_and_version_the_catalog_names_is_there_and_usable()
    {
        foreach (var runtime in RuntimeCatalog.All)
        {
            runtime.Versions.Should().NotBeEmpty(runtime.Id);
            runtime.Offers(ToolchainInstaller.Mise).Should().BeTrue(runtime.Id);
            foreach (var install in runtime.Installs)
            {
                install.Os.Should().NotBeEmpty().And.OnlyContain(o => o == "macos" || o == "windows" || o == "linux");
                install.Owner.Should().NotBeEmpty();
                if (install.Script is { } script)
                {
                    RuntimeCatalog.Scripts.Should().ContainKey(script);
                }

                if (install.Probe is { } probe)
                {
                    new Regex(probe.Pattern).GetGroupNumbers().Should().HaveCountGreaterThan(1, $"{runtime.Id}'s {install.Owner} probe needs a version group");
                    install.Remove.Should().NotBeNullOrEmpty($"a found {install.Owner} needs removal guidance");
                }

                if (install.Via == "official" && install.RunsOn(TargetOs.Windows))
                {
                    (install.Winget ?? install.Script).Should().NotBeNull("official on Windows is a WinGet package or an installer's script");
                }

                if (install.NeedsTool is { } tool)
                {
                    RuntimeCatalog.Tools.Should().ContainKey(tool);
                }
            }
        }

        RuntimeCatalog.Tools.Keys.Should().BeEquivalentTo("homebrew", "mise", "fnm");
    }
}
