using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The Add item screen's package search and the form after a pick, rendered by Consolonia at a terminal a
/// little bigger than the box (84×23), so the box's own size decides what fits.</summary>
[TestClass]
public sealed class AddItemPackageViewTests
{
    private sealed class Answering(string name, params PackageHit[] hits) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(hits.Length == 0
                ? SourceResult.Unavailable(name, "mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row.")
                : new SourceResult(name, SearchOutcome.Answered, hits));
    }

    private static readonly PackageHit Ripgrep = new(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep")
    {
        Description = "Search tool like grep and The Silver Searcher",
        Version = "15.2.0",
        Homepage = "https://github.com/BurntSushi/ripgrep",
        Installed = true,
    };

    private static readonly PackageHit Firefox = new(new PackageRef(PackageSourceKind.BrewCask, "firefox"), "Mozilla Firefox")
    {
        Description = "Web browser",
        Version = "160.0",
    };

    private static AddItemViewModel Form()
    {
        var rig = StatusRig.Build(profile: "work");
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        return new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new Answering("Homebrew", Ripgrep, Firefox), new Answering("mise")], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
    }

    private static Task<XamlHost.OpenWindow> Show(AddItemViewModel form, ushort height = 26) => XamlHost.OpenContent(() =>
    {
        var view = new AddItemView();
        view.Show(form);
        return view;
    }, form, 90, height);

    [TestMethod]
    public async Task The_search_lists_each_result_with_its_kind_version_and_state_and_says_why_a_source_found_none()
    {
        var form = Form();
        await using var window = await Show(form);

        // Typed, as the query box's binding sets it: the search starts from the property.
        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "rip";
        });
        var screen = await window.WaitFor("Homebrew 2 · mise: not here");

        screen.Find("Find a package").Should().NotBeNull();
        screen.Find("firefox ").Should().NotBeNull();
        screen.Find("ripgrep · Homebrew formula").Should().NotBeNull("the highlighted one is shown in full");
        screen.Find("mise isn't installed here, so its registry wasn't searched.").Should().NotBeNull();
        screen.Find("i on mise's row.").Should().NotBeNull("the note says where to install it, on its next line where it wraps");
        var row = screen.Row(screen.Find("ripgrep ")!.Value.Y);
        row.Should().Contain("formula").And.Contain("15.2.0").And.Contain("installed");
        screen.Find("↑↓ move · ^o page · ⇥ results · ↵ use this · esc back").Should().NotBeNull("the hint is on the box's last line, not cut off");
    }

    [TestMethod]
    public async Task After_a_pick_the_form_shows_the_package_its_file_choice_what_it_writes_and_the_note()
    {
        var form = Form();
        await using var window = await Show(form);

        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "rip";
        });
        await window.WaitFor("Homebrew 2 · mise: not here");
        await (await XamlHost.Ui(form.UseResultAsync));
        var screen = await window.WaitFor("Writes brew \"ripgrep\" to Brewfile.work.");

        screen.Find("Add a package").Should().NotBeNull();
        screen.Find("ripgrep · Homebrew formula · 15.2.0 · installed").Should().NotBeNull();
        var shared = screen.Find("every machine (Brewfile)");
        var work = screen.Find("work machines, like this one (Brewfile.work)");
        shared.Should().NotBeNull();
        work.Should().NotBeNull();
        work!.Value.Y.Should().Be(shared!.Value.Y + 1, "the For row lists one file a line, the shared one first, as a repo can have several profiles");
        screen.Find("Note: optional").Should().NotBeNull("the note fits in the box below the package's rows");
        screen.Find("Id: a short name").Should().BeNull("a package's id is its name");
        screen.Find("Setup stage: optional")!.Value.Y.Should().Be(screen.Find("Note: optional")!.Value.Y, "the stage is beside the note");
    }

    [TestMethod]
    public async Task A_settings_stage_fits_beside_its_note_and_swaps_set_for_what_setup_opens()
    {
        var form = Form();
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        await using var window = await Show(form, 30);
        var screen = await window.WaitFor("Set: optional");
        screen.Find("Setup stage: optional")!.Value.Y.Should().Be(screen.Find("Note: optional")!.Value.Y);
        screen.Find("defaults write com.apple.dock autohide -bool true").Should().NotBeNull("the last box still fits");

        await XamlHost.Ui(() => form.Stage = "60");
        screen = await window.WaitFor("Open: optional, the sh command setup offers to run");

        screen.Find("Set: optional").Should().BeNull();
        screen.Find("exits 0 when it's done, 1 until then").Should().NotBeNull();
        screen.Find("open -a \"System Settings\"").Should().NotBeNull("the last box still fits");
    }
}
