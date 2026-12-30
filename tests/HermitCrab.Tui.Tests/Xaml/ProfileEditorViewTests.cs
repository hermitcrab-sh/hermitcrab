using Avalonia.Input;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Shell;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class ProfileEditorViewTests
{
    private const string Path = "/repo/hermitcrab.yaml";
    private const string Yaml = """
        groups:
          work: {manual: {vpn: Sign in}} # shared
        profiles:
          home: {includes: []}
          office: {includes: [work]}
        """;

    private static ShellWindow Window(FakeTransport fake) =>
        new(fake, "/repo", () => throw new InvalidOperationException("No preferences in the editor."));

    private static Task Type(char c) => XamlHost.Ui(() => XamlHost.Console.Type(c));
    private static Task Enter() => XamlHost.Ui(() => XamlHost.Console.Press(Key.Enter, '\r'));
    private static Task Escape() => XamlHost.Ui(() => XamlHost.Console.Press(Key.Escape, '\u001b'));

    [TestMethod]
    public async Task Files_tree_reviews_cancels_and_saves_only_the_selected_asset_line()
    {
        const string yaml = "groups: {base: {dotfiles: [.gitconfig]}}\nprofiles: {p: {includes: [base]}}";
        const string asset = "/repo/dot_gitconfig";
        const string original = "[user]\r\nname = old\r\n";
        var fake = new FakeTransport().WithFile(Path, yaml).WithFile(asset, original);
        await using var window = await XamlHost.Open(() => Window(fake));
        await window.WaitFor("Preview · p");
        await Type('f');
        await window.WaitFor("dot_gitconfig");
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await window.WaitFor("name = old");
        await Enter();
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        foreach (var cancel in new[] { true, false })
        {
            await Type('E');
            await window.WaitFor("Edit dot_gitconfig:2");
            await XamlHost.Ui(() => window.Console.Paste("name = new"));
            await Enter();
            await window.WaitFor("+ name = new");
            fake.Files[asset].Should().Be(original);
            if (cancel)
            {
                await Escape();
                await window.WaitFor("[2] dot_gitconfig");
            }
        }

        await Type('s');
        await window.WaitFor("Saved dot_gitconfig");
        fake.Files[asset].Should().Be("[user]\r\nname = new\r\n");
        fake.Files[Path].Should().Be(yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Compact_matrix_can_review_and_cancel_without_writing_or_activating()
    {
        var fake = new FakeTransport().WithFile(Path, Yaml);
        await using var window = await XamlHost.Open(() => Window(fake), 50, 24);
        await window.WaitFor("[ ] work");
        await Type('e');
        await window.WaitFor("Draft · home");
        await Type(' ');
        await window.WaitFor("[x] work");
        await Type('v');
        await window.WaitFor("Affected profiles · home");
        await Escape();
        await window.WaitFor("Draft · home");
        await Escape();
        await window.WaitFor("Draft discarded");
        fake.Files[Path].Should().Be(Yaml);
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Blank_repository_can_create_group_type_q_toggle_and_save_once()
    {
        var fake = new FakeTransport().WithFolder("/repo");
        await using var window = await XamlHost.Open(() => Window(fake));
        await window.WaitFor("Create a profile");
        await Type('b');
        await window.WaitFor("Draft · personal");
        await Type('g');
        await Type('n');
        await window.WaitFor("New group");
        foreach (var c in "quality")
        {
            await Type(c);
        }

        await Enter();
        await window.WaitFor("quality · 0");
        await Type('p');
        await Type(' ');
        await Type('v');
        await window.WaitFor("s Save YAML only");
        fake.Files.Should().BeEmpty();
        await Type('s');
        await window.WaitFor("Saved YAML only");
        ProfileComposer.Preview(fake.Files[Path], "personal", TargetOs.MacOS).Profiles["personal"].Should().Equal("quality");
        fake.Files.Should().ContainSingle();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Group_form_accepts_an_app_and_protects_an_external_edit_after_review()
    {
        var fake = new FakeTransport().WithFile(Path, Yaml);
        await using var window = await XamlHost.Open(() => Window(fake));
        await window.WaitFor("Preview · home");
        await Type('e');
        await Enter();
        await window.WaitFor("Used by office");
        await Type('a');
        await window.WaitFor("Add to work");
        await Enter();
        await window.WaitFor("Package name");
        await XamlHost.Ui(() => window.Console.Paste("vscode"));
        await Enter();
        await window.WaitFor("apps.vscode");
        await Escape();
        await window.WaitFor("v Review");
        await Type('v');
        await window.WaitFor("Affected profiles · office");
        fake.WithFile(Path, Yaml + "\n# external");
        await Type('s');
        await window.WaitFor("changed outside");
        fake.Files[Path].Should().EndWith("# external");
        fake.Calls.Should().BeEmpty();
    }
}
