using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class ToolchainSpecTests
{
    private static string Source(string toolchain) =>
        $"groups: {{dev: {{toolchains: {{{toolchain}}}}}}}\nprofiles: {{work: {{includes: [dev]}}}}";

    [TestMethod]
    [DataRow("fnm")]
    [DataRow("mise")]
    public void Multiple_versions_use_the_chosen_default(string via)
    {
        var yaml = Source($"node: {{via: {via}, versions: ['22', '24'], default: '24'}}");
        SpecLoader.Parse(yaml).Diagnostics.Should().BeEmpty();
        var entry = ProfileComposer.Preview(yaml, "work", TargetOs.MacOS).Items.Single();
        entry.Key.Should().Be("toolchains.node");
        var choice = entry.Choice.Should().BeOfType<ProfileComposer.ToolchainChoice>().Which;
        choice.Runtime.Id.Should().Be("node");
        choice.Via.ToString().Should().BeEquivalentTo(via);
        choice.Versions.Should().Equal("22", "24");
        choice.Default.Should().Be("24");
    }

    [TestMethod]
    [DataRow("node: {}", "via")]
    [DataRow("node: {via: fnm, version: '24'}", "versions")]
    [DataRow("ruby: {via: mise, versions: ['3.4']}", "runtime")]
    [DataRow("node: {via: nvm, versions: ['24']}", "installer")]
    [DataRow("python: {via: fnm, versions: ['3.14']}", "installer")]
    [DataRow("python: {via: mise, versions: [3.10]}", "quote")]
    [DataRow("node: {via: fnm, versions: [24]}", "quote")]
    [DataRow("node: {via: fnm, versions: ['24; echo unexpected']}", "Invalid version")]
    [DataRow("node: {via: fnm, versions: ['24', '24']}", "Duplicate")]
    [DataRow("node: {via: fnm, versions: []}", "version")]
    [DataRow("node: {via: fnm, versions: ['24'], installer: user}", "installer")]
    [DataRow("node: {via: mise, versions: ['24'], backend: mise}", "backend")]
    [DataRow("go: {via: official, versions: [latest]}", "release line")]
    [DataRow("go: {via: official, versions: ['1.27'], default: '1.27'}", "default")]
    [DataRow("node: {via: fnm, versions: ['22', '24']}", "default")]
    [DataRow("node: {via: mise, versions: ['22', '24'], default: '20'}", "default")]
    [DataRow("node: {via: fnm, versions: ['22'], default: true}", "default")]
    public void Invalid_declarations_explain_the_problem(string toolchain, string reason)
    {
        var result = SpecLoader.Parse(Source(toolchain));
        result.Ok.Should().BeFalse();
        result.Diagnostics.Should().Contain(d => d.Message.Contains(reason));
    }

    [TestMethod]
    public void Numeric_strings_keep_significant_zeros()
    {
        var preview = ProfileComposer.Preview(Source("python: {via: mise, versions: ['3.10']}"), "work", TargetOs.Linux);
        preview.Items.Single().Value.Should().Contain("3.10");
    }

    [TestMethod]
    public void The_target_os_limits_official_installers()
    {
        var yaml = Source("node: {via: official, versions: ['24']}");
        SpecLoader.Parse(yaml, SpecLoader.FileName, TargetOs.Windows).Diagnostics.Should().Contain(d => d.Message.Contains("Windows"));
        SpecLoader.Parse(yaml, SpecLoader.FileName, TargetOs.MacOS).Ok.Should().BeTrue();
    }

    [TestMethod]
    [DataRow("go", "official", "1.27", "1.26.4")]
    [DataRow("node", "fnm", "22", "24")]
    public void Versions_in_separate_profiles_do_not_conflict(string runtime, string via, string first, string second)
    {
        var yaml = $$"""
            groups:
              a: {toolchains: { {{runtime}}: {via: {{via}}, versions: ['{{first}}'] } } }
              b: {toolchains: { {{runtime}}: {via: {{via}}, versions: ['{{second}}'] } } }
            profiles:
              home: {includes: [a]}
              work: {includes: [b]}
            """;
        SpecLoader.Parse(yaml, SpecLoader.FileName, TargetOs.Linux).Ok.Should().BeTrue();
        SpecLoader.Parse(yaml + "\n  both: {includes: [a, b]}", SpecLoader.FileName, TargetOs.Linux).Ok.Should().BeFalse();
    }
}
