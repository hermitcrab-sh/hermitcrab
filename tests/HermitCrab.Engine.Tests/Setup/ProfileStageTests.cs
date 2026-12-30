using HermitCrab.Engine.Setup;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class ProfileStageTests
{
    [TestMethod]
    public async Task Only_selected_assets_and_reviewed_scripts_enter_the_disposable_source()
    {
        var t = new FakeTransport().WithFile("/repo/dot_gitconfig", "selected")
            .WithFile("/repo/.chezmoiscripts/run_unknown", "unrelated")
            .WithFile("/repo/fonts/extra.otf", "unselected");
        var stage = new ProfileStage(t, t.Target, "/repo");
        await stage.AddAssetAsync("dot_gitconfig", ".gitconfig", default);
        stage.AddText(".chezmoiscripts/run_onchange_selected.sh.tmpl", "reviewed");
        var path = await stage.RunAsync(directory =>
        {
            t.Files[directory + "/dot_gitconfig"].Should().Be("selected");
            t.Files[directory + "/.chezmoiscripts/run_onchange_selected.sh.tmpl"].Should().Be("reviewed");
            t.Files.Keys.Count(k => k.StartsWith(directory)).Should().Be(2);
            return Task.FromResult(directory);
        }, default);
        t.Files.Keys.Should().NotContain(k => k.StartsWith(path));
        t.WithFile("/repo/dot_gitconfig", "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => stage.RunAsync(_ => Task.FromResult(1), default));
        t.Files.Should().HaveCount(3);
        t.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Refuses_traversal_special_chezmoi_sources_and_links_on_either_side()
    {
        var t = new FakeTransport().WithLink("/repo/fonts").WithLink("/Users/tester/.config")
            .WithFile("/repo/dot_config/file", "unsafe");
        var stage = new ProfileStage(t, t.Target, "/repo");
        foreach (var name in new[] { "../outside", "fonts/a.ttf", "run_hook", "/root", "C:/file", "exact_folder/file", ".chezmoiignore" })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => stage.AddAssetAsync(name, "file", default));
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => stage.AddAssetAsync("dot_config/file", ".config/file", default));
        await Assert.ThrowsAsync<InvalidDataException>(() => stage.AddAssetAsync("dot_config/file", ".config/chezmoi/chezmoi.toml", default));
        t.Calls.Should().BeEmpty();
    }
}
