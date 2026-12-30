using Avalonia.Input;
using HermitCrab.Engine.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class SpecViewTests
{
    [TestMethod]
    [DataRow((ushort)156)]
    [DataRow((ushort)80)]
    [DataRow((ushort)50)]
    public async Task Files_show_the_profile_snapshot_beside_below_or_in_place_of_the_tree(ushort columns)
    {
        const string yaml = """
            groups:
              base:
                cli: [git]
            profiles:
              work:
                includes: [base]
            """;
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", yaml);
        await using var window = await XamlHost.Open(() => XamlHost.Preview(fake), columns, 36);
        await window.WaitFor("Preview · work");
        await XamlHost.Ui(() => window.Console.Type('f'));
        var screen = await window.WaitFor("[1] Files");
        var tree = XamlHost.At(screen, "[1] Files");
        if (columns < 60)
        {
            screen.Find("[2] hermitcrab.yaml").Should().BeNull();
            await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
            screen = await window.WaitFor("[2] hermitcrab.yaml");
            screen.Find("[1] Files").Should().BeNull();
        }
        else
        {
            screen = await window.WaitFor("[2] hermitcrab.yaml");
            var file = XamlHost.At(screen, "[2] hermitcrab.yaml");
            if (columns >= 120)
            {
                file.Y.Should().Be(tree.Y);
                file.X.Should().BeGreaterThan(tree.X);
            }
            else
            {
                file.Y.Should().BeGreaterThan(tree.Y);
            }
        }

        screen.Find("1   groups:").Should().NotBeNull(screen.Dump());
        fake.Calls.Should().BeEmpty();
    }
}
