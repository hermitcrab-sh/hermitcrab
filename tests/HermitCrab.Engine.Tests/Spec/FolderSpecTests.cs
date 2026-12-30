using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

[TestClass]
public sealed class FolderSpecTests
{
    private static string Source(string folder, string path) =>
        $"groups: {{base: {{folders: {{{folder}: '{path}'}}}}}}\nprofiles: {{home: {{includes: [base]}}}}";

    [TestMethod]
    [DataRow("documents", @"D:\Documents")]
    [DataRow("documents", "C:/Data/Documents")]
    [DataRow("downloads", @"\\nas\home\Downloads")]
    [DataRow("documents", @"C:\Data\My Documents\")]
    [DataRow("dropbox", @"C:\Data\Dropbox (Personal)")]
    public void Windows_folders_preserve_the_whole_path_and_are_filtered_elsewhere(string folder, string path)
    {
        var yaml = Source(folder, path);
        SpecLoader.Parse(yaml).Diagnostics.Should().BeEmpty();
        var entry = ProfileComposer.Preview(yaml, "home", TargetOs.Windows).Items.Single();
        entry.Kind.Should().Be(ItemKind.Folder);
        entry.Key.Should().Be("folders." + folder);
        entry.Value.Should().Be(path);
        ProfileComposer.Preview(yaml, "home", TargetOs.MacOS).Items.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("onedrive", @"C:\Data\X")]
    [DataRow("documents", "")]
    [DataRow("documents", @"Data\Documents")]
    [DataRow("documents", "~/Documents")]
    [DataRow("documents", @"%USERPROFILE%\Documents")]
    [DataRow("documents", @"C:\Data\Doc|uments")]
    [DataRow("downloads", "C:Data")]
    public void A_folder_needs_a_known_name_and_an_absolute_path(string folder, string path)
    {
        var result = SpecLoader.Parse(Source(folder, path));
        result.Ok.Should().BeFalse();
        result.Diagnostics.Should().Contain(d => d.Message.Contains(folder));
    }

    [TestMethod]
    public void Two_locations_for_one_folder_need_separate_profiles_or_an_override()
    {
        const string yaml = """
            groups:
              a: {folders: {documents: 'C:\Data\Documents'}}
              b: {folders: {documents: 'D:\Documents'}}
            profiles:
              home: {includes: [a]}
              work: {includes: [b]}
            """;
        SpecLoader.Parse(yaml, SpecLoader.FileName, TargetOs.Windows).Ok.Should().BeTrue();
        var both = yaml + "\n  both: {includes: [a, b]}";
        SpecLoader.Parse(both, SpecLoader.FileName, TargetOs.Windows).Diagnostics.Should().Contain(d => d.Message.Contains("folders.documents"));
        ProfileComposer.PreviewForMachine(both, "both", TargetOs.Windows, [], "folders: {documents: 'D:/Docs'}")
            .Items.Single().Value.Should().Be("D:/Docs");
    }
}
