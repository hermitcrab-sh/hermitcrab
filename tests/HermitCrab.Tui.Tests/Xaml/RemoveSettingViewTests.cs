using Avalonia.Input;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Removing a setting from a real <see cref="ShellWindow"/>, loaded off a <see cref="FakeTransport"/>: the window hands
/// the removal what its question said about the setting's script, so a script that changed while the question was open
/// stays, even when it's still in HermitCrab's wrapper, while the entry goes.
/// </summary>
[TestClass]
public sealed class RemoveSettingViewTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Script = "/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl";

    private const string Yaml = "items:\n  - id: dock\n    kind: setting\n    os: macos\n    check: \"true\"\n"
        + "    apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"\n";

    // HermitCrab's wrapper around a command, as Add writes it on a Mac.
    private static string Wrapped(string command) => $"{{{{ if eq .chezmoi.os \"darwin\" -}}}}\n#!/bin/sh\nset -e\n{command}\n{{{{ end -}}}}\n";

    [TestMethod]
    public async Task A_script_changed_while_the_question_is_open_stays_and_the_entry_goes()
    {
        var fake = new FakeTransport().WithFile(Spec, Yaml).WithFile(Script, Wrapped("defaults write x y"));
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", StartupViewTests.Prefs()));
        await window.WaitFor("[3] Items · 1");
        var shell = ((ShellWindow)window.Window).Shell!;
        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find("dock")!));

        await XamlHost.Ui(() => window.Console.Press(Key.Delete));
        await window.WaitFor(_ => shell.Question is not null, "the remove question");
        shell.Question!.Footer.Should().Be("Its script is deleted from the repo too, uncommitted until you save it.", "the question saw HermitCrab's script");

        // Edited while the question is open: still HermitCrab's wrapper, so only what the question saw can keep it.
        var edited = Wrapped("defaults write x other");
        fake.WithFile(Script, edited);
        await XamlHost.Ui(() => window.Console.Press(Key.Y, 'y'));
        await window.WaitFor(_ => !fake.Files[Spec].Contains("id: dock", StringComparison.Ordinal), "the entry taken out of the spec");

        fake.Files.Should().ContainKey(Script);
        fake.Files[Script].Should().Be(edited);
    }
}
