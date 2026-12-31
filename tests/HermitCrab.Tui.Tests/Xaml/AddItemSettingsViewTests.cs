using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class AddItemSettingsViewTests
{
    private const string Spec = "/repo/hermitcrab.yaml";
    private const string Source = "apps: [vscode] # keep\n";

    private static async Task<(AddItemViewModel Form, XamlHost.OpenWindow Window)> OpenSetting(
        FakeTransport fake, Action<string?> finished, int columns = 80, int rows = 24, string? group = null)
    {
        var source = group is null ? Source : $"groups:\n  {group}: {{apps: []}}\nprofiles:\n  work: {{includes: [{group}]}}\n";
        fake.WithFile(Spec, source);
        var workspace = (await HermitCrab.Engine.Workspace.LoadForEditingAsync(fake, "/repo", source, group is null ? null : "work")).Workspace!;
        var form = new AddItemViewModel(new RepoActions(workspace) { EditGroup = group }, finished);
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        var window = await XamlHost.Open(new ShellViewModel(StatusRig.Build(items: []).Status, () => { }), (ushort)columns, (ushort)rows);
        await XamlHost.Ui(() => ((ShellWindow)window.Window).ShowAddItem(form));
        return (form, window);
    }

    private static async Task Search(XamlHost.OpenWindow window, string query, string title)
    {
        await XamlHost.Ui(() => window.Console.Type('/'));
        await window.WaitFor("Settings library");
        (await XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement())).Should().BeOfType<TextBox>();
        await XamlHost.Ui(() => window.Console.Paste(query));
        await window.WaitFor(title);
    }

    private static ProfileEntry SavedSetting(FakeTransport fake)
    {
        fake.Calls.Should().BeEmpty();
        fake.Files.Should().ContainSingle();
        var yaml = fake.Files[Spec];
        yaml.Should().Contain("vscode").And.Contain("# keep").And.NotContain("defaults ").And.NotContain("killall");
        return ProfileComposer.Preview(yaml, null, fake.Target.Os).Items.Single(i => i.Kind == ItemKind.Setting);
    }

    [TestMethod]
    [DataRow("save")]
    [DataRow("cancel")]
    [DataRow("switch")]
    [DataRow("browse only")]
    [DataRow("blank")]
    public async Task Node_after_a_keyboard_setting_uses_its_own_id_and_note(string action)
    {
        const string keyboard = "keyboard-repeat-delay-standard";
        const string delay = "Delay until repeat · 1 step from Short (417 ms)";
        var fake = new FakeTransport().WithFile(Spec, StartupViewTests.GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", StartupViewTests.Prefs()), 120, 36);
        var shell = (ShellWindow)window.Window;
        Task KeyPress(Key key) => XamlHost.Ui(() => window.Console.Press(key));
        async Task OpenNode()
        {
            await XamlHost.Ui(() => window.Console.Type('a'));
            await window.WaitFor("(•) Package");
            await KeyPress(Key.Right);
            await window.WaitFor("(•) Node.js");
        }

        await window.WaitFor("Press R to check");
        await OpenNode();
        await KeyPress(Key.Right);
        await window.WaitFor("/ settings library");
        if (action != "blank")
        {
            await Search(window, "repeat 417 ms", delay);
            if (action == "browse only")
            {
                await KeyPress(Key.Escape);
                await window.WaitFor("/ settings library");
            }
            else
            {
                await KeyPress(Key.Enter);
                await window.WaitFor(keyboard);
                fake.Files[Spec].Should().Be(StartupViewTests.GoodSpec);
            }
        }

        if (action is "save" or "cancel")
        {
            await KeyPress(action == "save" ? Key.Enter : Key.Escape);
            await window.WaitFor(action == "save" ? $"Added {keyboard}" : "Press R to check");
            await OpenNode();
        }
        else
        {
            if (action == "switch")
            {
                await KeyPress(Key.Up); // Id to Browse
                await KeyPress(Key.Up); // Browse to Kind
            }

            await KeyPress(Key.Left);
            await window.WaitFor("(•) Node.js");
        }

        var screen = await window.WaitFor("(•) fnm (recommended)");
        screen.Find("node-24").Should().NotBeNull(screen.Dump());
        screen.Find(delay).Should().BeNull();
        var before = fake.Files[Spec];
        if (action != "save")
        {
            before.Should().Be(StartupViewTests.GoodSpec);
        }

        await KeyPress(Key.Enter);
        await window.WaitFor("Added node-24 to hermitcrab.yaml: Node.js 24 through fnm.");
        var yaml = fake.Files[Spec];
        var items = SpecLoader.Parse(yaml).Spec!.Items;
        var node = items.Single(i => i.Kind == ItemKind.Toolchain);
        (node.Id, node.Note, node.Runtime, node.Via, node.Version).Should().Be(("node-24", null, "node", ToolchainInstaller.Fnm, "24"), yaml);
        var status = await XamlHost.Ui(() => shell.Shell!.Status);
        status.Find("node-24")!.Kind.Should().Be(ItemKind.Toolchain);
        status.Find("node-24")!.Note.Should().BeNull();
        status.Find("git").Should().NotBeNull();
        if (action == "save")
        {
            yaml.Should().StartWith(before.TrimEnd());
            var setting = items.Single(i => i.Kind == ItemKind.Setting);
            (setting.Id, setting.Tweak, setting.Note).Should().Be((keyboard, keyboard, delay));
            status.Find(keyboard)!.Note.Should().Be(delay);
        }
        else
        {
            status.Find(keyboard).Should().BeNull();
            items.Should().HaveCount(2);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task External_disks_explains_the_only_choice_and_cancel_or_save_uses_the_confirmed_entry(bool save)
    {
        var fake = new FakeTransport();
        var finished = new List<string?>();
        var (form, window) = await OpenSetting(fake, finished.Add);
        await using var host = window;
        await Search(window, "external disks", "External disks: false");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var screen = await window.WaitFor("Only one library value");
        screen.Find("Hide external disks").Should().NotBeNull();
        screen.Find("External disks: false").Should().NotBeNull();
        screen.Find("defaults read com.apple.finder").Should().NotBeNull();
        screen.Find("defaults write com.apple.finder").Should().NotBeNull();
        var command = TweakCatalog.For(TargetOs.MacOS).Single(t => t.Id == "desktop-showexternalharddrivesondesktop").Set;
        string.Join(" ", screen.Rows.Select(row => row.Trim(' ', '│'))).Should().Contain(command, screen.Dump());
        screen.Find("w write your own").Should().NotBeNull();
        form.SettingOptions.Should().ContainSingle();
        form.Focus.Should().Be(AddItemField.SettingChoice);
        (await XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement())).Should().BeOfType<AddItemView>();
        await XamlHost.Ui(() => window.Console.Press(Key.Right));
        await Search(window, "repeat delay", "Delay until repeat");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("Hide external disks");
        form.Focus.Should().Be(AddItemField.SettingChoice);
        fake.Files[Spec].Should().Be(Source);
        finished.Should().BeEmpty();
        await XamlHost.Ui(() => window.Console.Press(save ? Key.Enter : Key.Escape));
        await window.Settled();
        finished.Should().ContainSingle();
        if (save)
        {
            finished[0].Should().NotBeNull();
            ProfileSettings.FindTweak(SavedSetting(fake), fake.Target.Os)!.Id.Should().Be("desktop-showexternalharddrivesondesktop");
        }
        else
        {
            finished[0].Should().BeNull();
            fake.Files.Should().ContainSingle();
            fake.Files[Spec].Should().Be(Source);
            fake.Calls.Should().BeEmpty();
        }
    }

    [TestMethod]
    [DataRow(80, 24)]
    [DataRow(140, 40)]
    public async Task Delay_arrows_offer_every_stop_even_after_a_narrow_search_and_save_the_new_selection(int columns, int rows)
    {
        var fake = new FakeTransport();
        var (form, window) = await OpenSetting(fake, _ => { }, columns, rows);
        await using var host = window;
        await Search(window, "external disks", "External disks: false");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Only one library value");

        var choices = TweakCatalog.For(TargetOs.MacOS).Where(t => t.Slot == "NSGlobalDomain.InitialKeyRepeat").ToList();
        choices.Should().HaveCount(6);
        await Search(window, "repeat 2000 ms", choices[0].Title);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var screen = await window.WaitFor("←→ choose");
        screen.Find("How long a key is held").Should().NotBeNull();
        screen.Find("defaults read NSGlobalDomain").Should().NotBeNull();
        screen.Find("defaults write NSGlobalDomain").Should().NotBeNull();
        foreach (var choice in choices)
        {
            screen.Find(choice.Choice!).Should().NotBeNull($"the full list fits at {columns}×{rows}");
        }

        await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        await window.WaitFor("|| true; }");
        await XamlHost.Ui(() => window.Console.Press(Key.PageUp));
        await window.WaitFor(choices[0].Ref.ToString());
        await XamlHost.Ui(() => window.Console.Press(Key.Up));
        await window.WaitFor("↵ or / library");
        foreach (var (key, character) in new[] { (Key.Left, '\0'), (Key.Right, '\0'), (Key.H, 'h'), (Key.L, 'l') })
        {
            await XamlHost.Ui(() => window.Console.Press(key, character));
            screen = await window.Settled();
            form.Focus.Should().Be(AddItemField.Library, $"after {key}");
            form.Kind.Kind.Should().Be(ItemKind.Setting, $"after {key}");
            screen.Find(choices[0].Ref.ToString()).Should().NotBeNull($"after {key}");
            screen.Find($"(•) {choices[0].Choice}").Should().NotBeNull($"after {key}");
        }

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        foreach (var choice in choices)
        {
            if (choice != choices[0])
            {
                await XamlHost.Ui(() => window.Console.Press(Key.Right));
            }

            screen = await window.WaitFor(choice.Ref.ToString());
            screen.Find(choice.Title).Should().NotBeNull();
            screen.Find($"(•) {choice.Choice}").Should().NotBeNull();
            form.Focus.Should().Be(AddItemField.SettingChoice);
        }

        await XamlHost.Ui(() => window.Console.Press(Key.Left));
        await window.WaitFor(choices[^2].Ref.ToString());
        fake.Files[Spec].Should().Be(Source);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.Settled();
        ProfileSettings.FindTweak(SavedSetting(fake), fake.Target.Os)!.Ref.Should().Be(choices[^2].Ref);
    }

    [TestMethod]
    public async Task Custom_setting_id_shows_all_keys_and_the_group_at_80_columns()
    {
        var fake = new FakeTransport();
        var (form, window) = await OpenSetting(fake, _ => { }, group: "developer");
        await using var host = window;
        await window.WaitFor("Write your own");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        var screen = await window.WaitFor("↑ library · tab move · ↵ save · esc cancel");
        form.Focus.Should().Be(AddItemField.Id);
        screen.Find("hermitcrab.yaml · group developer").Should().NotBeNull();
        screen.Find(".hermitcrab/settings/apply.sh").Should().NotBeNull();
        fake.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Write_your_own_returns_focus_and_the_entire_custom_draft_without_copying_library_commands()
    {
        var fake = new FakeTransport();
        var (form, window) = await OpenSetting(fake, _ => { });
        await using var host = window;
        const string check = ".hermitcrab/settings/my-check.sh";
        const string apply = ".hermitcrab/settings/my-apply.sh";
        await window.WaitFor("Write your own");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        foreach (var text in new[] { "custom", "my note", check, apply })
        {
            await XamlHost.Ui(() => window.Console.Press(Key.Tab));
            await window.Settled();
            await XamlHost.Ui(() => window.Console.Paste(text));
        }

        await window.WaitFor(apply);
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await Search(window, "external disks", "External disks: false");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Hide external disks");
        await XamlHost.Ui(() => window.Console.Type('w'));
        var screen = await window.WaitFor(apply);
        screen.Find(check).Should().NotBeNull();
        screen.Find("my note").Should().NotBeNull();
        form.Focus.Should().Be(AddItemField.Id);
        (await XamlHost.Ui(() => window.Window.FocusManager?.GetFocusedElement())).Should().BeOfType<TextBox>();
        await XamlHost.Ui(() => window.Console.Type('w'));
        await window.WaitFor("customw");
        await XamlHost.Ui(() => window.Console.Press(Key.Up));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Settings library");
        form.SelectedTweak!.Id.Should().Be("desktop-showexternalharddrivesondesktop");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Hide external disks");
        await XamlHost.Ui(() => window.Console.Type('w'));
        await window.WaitFor("customw");
        fake.Files[Spec].Should().Be(Source);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.Settled();
        var saved = SavedSetting(fake);
        saved.Key.Should().Be("settings.macos.customw");
        saved.Choice.Should().Be(new ProfileComposer.CustomSetting(check, apply, "my note"));
    }

    [TestMethod]
    public async Task Windows_shows_current_default_and_advice_above_the_commands_at_80_columns()
    {
        var rig = StatusRig.Build();
        var target = rig.Transport;
        target.Target = target.Target with { Os = TargetOs.Windows };
        target.Expect("pwsh", [], Results.Ok("windows-task-view-off\r\nwindows-clipboard-sync\r\n"));
        var workspace = new HermitCrab.Engine.Workspace(rig.Workspace.Context with { Target = target.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 80, 24);

        await XamlHost.Ui(() =>
        {
            form.Browse();
            form.Query = "task view shown";
        });

        var screen = await window.WaitFor("Current Hidden");
        screen.Find("Task View button · Shown").Should().NotBeNull();
        screen.Find("Windows 11 default Shown").Should().NotBeNull();
        screen.Find("Win+Tab").Should().NotBeNull();
        screen.Find("Test-Path").Should().NotBeNull();
        screen.Find("Get-ItemProperty").Should().NotBeNull();

        await XamlHost.Ui(() => { form.Query = "clipboard sync blocked"; });
        screen = await window.WaitFor("Current Not configured");
        screen.Find("Cross-device clipboard sync · Blocked").Should().NotBeNull();
        screen.Find("Windows 11 default Allowed").Should().NotBeNull();
        screen.Find("on this PC.").Should().NotBeNull();
        screen.Find("Administrator approval").Should().NotBeNull();
    }

    /// <summary>Widgets' description says Group Policy can set it when Windows won't let apps, and still fits its two lines.</summary>
    [TestMethod]
    public async Task Widgets_advice_names_group_policy_within_its_two_lines_at_80_columns()
    {
        var rig = StatusRig.Build();
        var target = rig.Transport;
        target.Target = target.Target with { Os = TargetOs.Windows };
        target.Expect("pwsh", [], Results.Ok("windows-widgets\r\n"));
        var workspace = new HermitCrab.Engine.Workspace(rig.Workspace.Context with { Target = target.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 80, 24);

        await XamlHost.Ui(() =>
        {
            form.Browse();
            form.Query = "widgets blocked";
        });

        var screen = await window.WaitFor("Widgets · Blocked");
        await window.WaitFor("Group Policy can.");
        screen.Find("Windows 11 Pro or higher.").Should().NotBeNull();
    }

    /// <summary>Key repeat rate and Delay until repeat list System Settings' stops left to right, each title whole, at 80
    /// and 140 columns; the line under the list names the macOS default.</summary>
    [TestMethod]
    [DataRow(80, 24)]
    [DataRow(140, 40)]
    public async Task Mac_key_repeat_choices_list_the_sliders_stops_whole(int columns, int rows)
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect("/bin/sh", ["-c"], Results.Ok("keyboard-key-repeat-rate-fast\nkeyboard-repeat-delay-standard\n"));
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { });
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, (ushort)columns, (ushort)rows);
        await XamlHost.Ui(() => form.Browse());

        foreach (var (query, slot) in new[] { ("repeat rate", "NSGlobalDomain.KeyRepeat"), ("repeat delay", "NSGlobalDomain.InitialKeyRepeat") })
        {
            var titles = TweakCatalog.For(TargetOs.MacOS).Where(t => t.Undo?.Slot == slot).Select(t => t.Title).ToList();
            titles.Should().HaveCount(slot.EndsWith(".KeyRepeat", StringComparison.Ordinal) ? 7 : 6);
            await XamlHost.Ui(() => { form.Query = query; });
            await window.WaitFor(titles[^1]);
            var screen = await window.WaitFor("macOS default");
            Console.WriteLine($"{columns}x{rows} {query}:\n{screen.Dump()}");
            var rowsAt = titles.Select(t => screen.Find(t)?.Y).ToList();
            rowsAt.Should().OnlyContain(y => y != null, "every title is drawn whole");
            rowsAt.Should().BeInAscendingOrder("the slider's order, left to right");
        }
    }

    [TestMethod]
    public async Task Category_sidebar_and_compact_navigation_keep_the_same_selection_and_checklist()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, items: []);
        rig.Transport.Expect("pwsh", [], Results.Ok("windows-file-extensions-hidden\n"));
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { });
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 132, 36);
        await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        });
        var screen = await window.WaitFor("Browse ");
        var library = screen.Find("Browse ")!.Value;
        await XamlHost.Ui(() => window.Console.Click(library.X, library.Y));
        screen = await window.WaitFor("Input & accessibility");
        screen.Find("Needs attention").Should().NotBeNull();
        screen.Find("Win11Debloat Recommended").Should().NotBeNull();
        var explorer = screen.Find("File Explorer")!.Value;
        await XamlHost.Ui(() => window.Console.Click(explorer.X, explorer.Y));
        await window.WaitFor("Known file extensions");
        form.WindowsPicker!.Section.Should().Be("File Explorer");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await XamlHost.Ui(() => window.Console.Type('/'));
        await window.WaitFor("Tab results");
        await XamlHost.Ui(() => window.Console.Paste("file extensions shown"));
        screen = await window.WaitFor("Known file extensions · Shown");
        var check = screen.Find("[ ]")!.Value;
        await XamlHost.Ui(() => window.Console.Click(check.X + 1, check.Y));
        await window.WaitFor("Review (1)");
        await window.Resize(80, 24);
        screen = await window.WaitFor("Current Hidden");
        screen.Find("Input & accessibility").Should().BeNull();
        screen.Find("File Explorer").Should().NotBeNull();
        screen.Find("[x]").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("Review (0)");
        await XamlHost.Ui(() => window.Console.Press(Key.Left));
        await window.WaitFor("Known file extensions · Hidden");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor("↑↓ category");
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await window.WaitFor("Privacy & tracking");
        await window.Resize(56, 20);
        screen = await window.WaitFor("No matching settings");
        screen.Find("Privacy & tracking").Should().NotBeNull();
        rig.Transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Preview_customize_and_confirm_by_keyboard_only_writes_reviewed_choices()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, items: []);
        rig.Transport.Expect("pwsh", [], Results.Ok("windows-widgets\n"));
        string? finished = null;
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), message => finished = message)
        {
            Preset = new WindowsPreset(["windows-widgets-blocked", "windows-task-view-off"], WindowsRecommendations.Notes, WindowsRecommendations.Revision),
        };
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 110, 36);
        await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            form.Browse();
        });
        await window.WaitFor("Win11Debloat Recommended");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor("Space select");
        await XamlHost.Ui(() => window.Console.Type('p'));
        var screen = await window.WaitFor("Raphire/Win11Debloat");
        screen.Find("snapshot capture unchanged").Should().NotBeNull();
        screen.Find("one-time restore point").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Review (2)");
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("Review (1)");
        await XamlHost.Ui(() => window.Console.Type('r'));
        screen = await window.WaitFor("Y Save to profile");
        screen.Find("Widgets · Blocked").Should().NotBeNull();
        screen.Find("Administrator approval").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.Settled();
        rig.Transport.Files.Should().BeEmpty();
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.Settled();
        finished.Should().Contain("Nothing applied");
        var item = SpecLoader.Parse(rig.Transport.Files.Values.Single()).Spec!.Items.Single();
        item.Tweak.Should().Be("windows-widgets-blocked");
        item.Apply.Should().BeNull();
    }
}
