using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class AddItemPackageTests
{
    /// <summary>A source whose answer the test hands over when it likes.</summary>
    private sealed class Scripted(string name) : IPackageSource
    {
        public TaskCompletionSource<SourceResult> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Queries { get; } = [];

        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
        {
            Queries.Add(query);
            return Answer.Task.WaitAsync(ct);
        }

        public Scripted Answers(params PackageHit[] hits)
        {
            Answer.TrySetResult(new SourceResult(name, SearchOutcome.Answered, hits));
            return this;
        }
    }

    private static readonly PackageHit Ripgrep = new(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep")
    {
        Description = "Search tool like grep and The Silver Searcher",
        Version = "15.2.0",
    };

    private static readonly PackageHit MiseRipgrep = new(new PackageRef(PackageSourceKind.Mise, "ripgrep"), "ripgrep");

    private sealed class Rig
    {
        public Rig(string? profile = null, IReadOnlyList<CatalogItem>? items = null, IReadOnlyList<string>? repoProfiles = null)
        {
            Status = StatusRig.Build(profile: profile, items: items, repoProfiles: repoProfiles);
            Status.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n")
                .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml\n"))
                .WithFile("/repo/dot_config/mise/config.toml", "[tools]\n");
            Form = new AddItemViewModel(new RepoActions(Status.Workspace), Finished.Add,
                () => new PackageSearch([Brew, Mise], Status.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
            Form.Kind = Form.Kinds.Single(k => k.Kind == ItemKind.Package);
        }

        public StatusRig.Rig Status { get; }

        public Scripted Brew { get; } = new("Homebrew");

        public Scripted Mise { get; } = new("mise");

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public string File(string name) => Status.Transport.Files[$"/repo/{name}"];

        /// <summary>Search, with both sources answering, and pick the first result.</summary>
        public async Task PickAsync(params PackageHit[] hits)
        {
            Form.SearchPackages();
            Brew.Answers([.. hits.Where(h => h.Ref.Backend == PackageBackend.Brew)]);
            Mise.Answers([.. hits.Where(h => h.Ref.Backend == PackageBackend.Mise)]);
            await Form.SearchAsync("ripgrep");
            await Form.UseResultAsync();
        }
    }

    private static async Task Until(Func<bool> done)
    {
        for (var waited = 0; !done() && waited < 2000; waited += 10)
        {
            await Task.Delay(10);
        }

        done().Should().BeTrue();
    }

    [TestMethod]
    public async Task A_stage_is_offered_for_a_brew_package_and_written_without_a_note()
    {
        var rig = new Rig();
        rig.Form.ShowsStage.Should().BeFalse("nothing is picked yet");
        await rig.PickAsync(Ripgrep);

        rig.Form.ShowsStage.Should().BeTrue();
        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.Stage, "it follows the note");
        rig.Form.IsTyping.Should().BeTrue();
        rig.Form.Stage = "20";
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile, and its stage to hermitcrab.yaml.");
        rig.Form.Note = "Search";
        rig.Form.PackageWrites.Should().Contain("and its note and stage to hermitcrab.yaml");
        rig.Form.Note = "";
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        SpecLoader.Parse(rig.File("hermitcrab.yaml")).Spec!.Items.Single().Stage.Should().Be(20);
        rig.File("Brewfile").Should().EndWith("brew \"ripgrep\"\n");
    }

    [TestMethod]
    public async Task A_mise_tool_has_no_stage_even_when_one_was_typed_for_another_package()
    {
        var rig = new Rig();
        rig.Form.Stage = "20";
        await rig.PickAsync(MiseRipgrep);

        rig.Form.ShowsStage.Should().BeFalse();
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.File("hermitcrab.yaml").Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task Adding_with_nothing_picked_opens_the_search_and_writes_nothing()
    {
        var rig = new Rig();

        rig.Form.Hint.Should().StartWith("↵ or / search packages");
        await rig.Form.AddAsync();

        rig.Form.IsSearchingPackages.Should().BeTrue();
        rig.Form.Title.Should().Be("Find a package");
        rig.Form.ShowsForm.Should().BeFalse();
        rig.Finished.Should().BeEmpty();
        rig.File("Brewfile").Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    public async Task Each_sources_results_go_up_as_it_answers_in_the_sources_order()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();

        var searching = rig.Form.SearchAsync("ripgrep");
        rig.Form.SearchStatus.Should().Be("Homebrew… · mise…");
        rig.Mise.Answers(MiseRipgrep);
        // The form shows an answer's results before its status line, and the answer lands on another thread: wait
        // for the status, which comes last, or the results can be up while the status still says "mise…".
        await Until(() => rig.Form.SearchStatus != "Homebrew… · mise…");

        rig.Form.PackageResults.Should().Equal(MiseRipgrep);
        rig.Form.SearchStatus.Should().Be("Homebrew… · mise 1");
        rig.Brew.Answers(Ripgrep);
        await searching;

        rig.Form.PackageResults.Should().Equal(Ripgrep, MiseRipgrep);
        rig.Form.SelectedResult.Should().Be(MiseRipgrep, "the highlight stays where it was");
        rig.Form.SearchStatus.Should().Be("Homebrew 1 · mise 1");
    }

    [TestMethod]
    public async Task A_missing_source_says_why_beside_the_others_results()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();
        rig.Brew.Answers(Ripgrep);
        rig.Mise.Answer.SetResult(SourceResult.Unavailable("mise", "mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row."));

        await rig.Form.SearchAsync("ripgrep");

        rig.Form.PackageResults.Should().Equal(Ripgrep);
        rig.Form.SearchStatus.Should().Be("Homebrew 1 · mise: not here");
        rig.Form.SearchNote.Should().Be("mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row.");
    }

    [TestMethod]
    public async Task A_query_too_short_searches_nothing()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();

        await rig.Form.SearchAsync("r");

        rig.Brew.Queries.Should().BeEmpty();
        rig.Form.SearchStatus.Should().Be("Type at least 2 letters.");
    }

    [TestMethod]
    public async Task Picking_a_result_says_what_it_writes_where_and_adding_writes_it_and_finishes()
    {
        var rig = new Rig();
        await rig.PickAsync(Ripgrep);

        rig.Form.IsSearchingPackages.Should().BeFalse();
        rig.Form.PackageSummary.Should().Be("ripgrep · Homebrew formula · 15.2.0");
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile.");
        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.Note = "grep, faster";
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile, and its note to hermitcrab.yaml.");
        rig.File("Brewfile").Should().Be("brew \"git\"\n", "nothing is written until the form's own ↵");

        await rig.Form.AddAsync();

        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"ripgrep\"\n");
        rig.File("hermitcrab.yaml").Should().Contain("id: \"ripgrep\"").And.Contain("backend: brew").And.Contain("note: \"grep, faster\"");
        rig.Finished.Should().ContainSingle().Which.Should().StartWith("Added brew \"ripgrep\" to Brewfile, with its note in hermitcrab.yaml.");
    }

    [TestMethod]
    public async Task A_homebrew_result_says_how_often_it_is_installed_and_one_without_a_count_says_nothing()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();
        rig.Brew.Answers(Ripgrep with { Installs = 81_564 });
        rig.Mise.Answers(MiseRipgrep);

        await rig.Form.SearchAsync("ripgrep");

        rig.Form.SelectedTitle.Should().Be("ripgrep · Homebrew formula · 15.2.0 · 82k installs/30d");
        rig.Form.MoveResult(1);
        rig.Form.SelectedTitle.Should().Be("ripgrep · mise");
        rig.Form.MoveResult(-1);
        await rig.Form.UseResultAsync();
        rig.Form.PackageSummary.Should().Be("ripgrep · Homebrew formula · 15.2.0 · 82k installs/30d");
    }

    [TestMethod]
    [DataRow(null, null)]
    [DataRow(0L, null)]
    [DataRow(1L, "1 install/30d")]
    [DataRow(777L, "777 installs/30d")]
    [DataRow(1_526L, "1.5k installs/30d")]
    [DataRow(2_000L, "2k installs/30d")]
    [DataRow(9_990L, "10k installs/30d")]
    [DataRow(65_007L, "65k installs/30d")]
    [DataRow(999_700L, "1M installs/30d")]
    [DataRow(1_234_567L, "1.2M installs/30d")]
    [DataRow(24_776_966L, "25M installs/30d")]
    public void Installs_are_shown_compactly(long? installs, string? expected) =>
        AddItemViewModel.Popularity(installs).Should().Be(expected);

    [TestMethod]
    public async Task With_a_profile_its_file_is_the_one_chosen_and_the_for_row_can_pick_the_shared_one()
    {
        var rig = new Rig("work");
        await rig.PickAsync(Ripgrep);

        rig.Form.ShowsDestinations.Should().BeTrue();
        rig.Form.Destinations.Select(d => d.Label).Should().Equal("every machine (Brewfile)", "work machines, like this one (Brewfile.work)");
        rig.Form.Destination.Should().BeSameAs(rig.Form.Destinations[1]);
        rig.Form.Hint.Should().StartWith("↵ add to Brewfile.work");
        rig.Form.Move(-1);
        rig.Form.Focus.Should().Be(AddItemField.Destination);
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.MoveChoice(-1);

        await rig.Form.AddAsync();

        rig.File("Brewfile").Should().EndWith("brew \"ripgrep\"\n");
        rig.Status.Transport.Files.Should().NotContainKey("/repo/Brewfile.work");
    }

    [TestMethod]
    public async Task The_for_row_offers_every_machine_then_this_machines_profile_then_the_repos_others()
    {
        var rig = new Rig("standard", repoProfiles: ["minimal-dev", "standard", "travel"]);
        await rig.PickAsync(Ripgrep);

        rig.Form.Destinations.Select(d => d.Label).Should().Equal(
            "every machine (Brewfile)",
            "standard machines, like this one (Brewfile.standard)",
            "minimal-dev machines (Brewfile.minimal-dev)",
            "travel machines (Brewfile.travel)");
        rig.Form.Destination!.Label.Should().Be("standard machines, like this one (Brewfile.standard)");
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile.standard.");
    }

    [TestMethod]
    public async Task A_package_for_another_profile_goes_in_its_new_file_and_says_its_cant_check_here()
    {
        var rig = new Rig("standard", repoProfiles: ["standard", "minimal-dev"]);
        await rig.PickAsync(Ripgrep);
        rig.Form.Focus = AddItemField.Destination;

        rig.Form.MoveChoice(1);

        rig.Form.Destination!.Label.Should().Be("minimal-dev machines (Brewfile.minimal-dev)");
        rig.Form.Focus = AddItemField.Note;
        rig.Form.Hint.Should().StartWith("↵ add to Brewfile.minimal-dev");
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile.minimal-dev. Nothing is installed here: it's for minimal-dev machines.");

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Finished.Single().Should().StartWith("Added brew \"ripgrep\" to Brewfile.minimal-dev.")
            .And.EndWith("Nothing is installed here: it's for minimal-dev machines, so here it shows as \"can't check here\".");
        rig.File("Brewfile.minimal-dev").Should().Be("brew \"ripgrep\"\n");
        rig.File("Brewfile").Should().Be("brew \"git\"\n");
        rig.Status.Transport.Files.Should().NotContainKey("/repo/Brewfile.standard");
    }

    [TestMethod]
    public async Task A_repo_with_no_profiles_has_no_for_row_and_adds_to_the_shared_file()
    {
        var rig = new Rig();
        await rig.PickAsync(Ripgrep);

        rig.Form.ShowsDestinations.Should().BeFalse();
        rig.Form.Destinations.Select(d => d.Label).Should().Equal("Brewfile");

        await rig.Form.AddAsync();

        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"ripgrep\"\n");
        rig.Finished.Single().Should().EndWith("It shows as missing until f installs it.");
    }

    [TestMethod]
    public async Task A_mise_tool_brings_a_version_box_starting_at_latest()
    {
        var rig = new Rig();
        await rig.PickAsync(MiseRipgrep);
        var visited = new List<AddItemField>();
        for (var i = 0; i < 4; i++)
        {
            rig.Form.Move(1);
            visited.Add(rig.Form.Focus);
        }

        rig.Form.ShowsVersion.Should().BeTrue();
        rig.Form.Version.Should().Be("latest");
        rig.Form.ShowsDestinations.Should().BeFalse();
        visited.Should().Equal(AddItemField.Kind, AddItemField.Package, AddItemField.Version, AddItemField.Note);
        rig.Form.Version = "15";
        rig.Form.PackageWrites.Should().Be("Writes ripgrep = \"15\" to mise's config.");

        await rig.Form.AddAsync();

        rig.File("dot_config/mise/config.toml").Should().Be("[tools]\nripgrep = \"15\"\n");
    }

    [TestMethod]
    public async Task Mise_from_winget_says_why_it_isnt_put_in_the_configuration_before_anything_is_written()
    {
        var rig = new Rig();
        var mise = new PackageHit(new PackageRef(PackageSourceKind.Winget, "jdx.mise") { Channel = "winget" }, "mise");
        rig.Form.SearchPackages();
        rig.Brew.Answers(mise);
        rig.Mise.Answers();
        await rig.Form.SearchAsync("mise");

        rig.Form.SelectedNote.Should().Contain("isn't put in the WinGet configuration");
        await rig.Form.UseResultAsync();

        rig.Form.Problem.Should().StartWith("jdx.mise isn't put in the WinGet configuration");
        await rig.Form.AddAsync();
        rig.Finished.Should().BeEmpty();
        rig.Status.Transport.Files.Should().NotContainKey("/repo/configuration.dsc.yaml");
    }

    [TestMethod]
    public async Task A_result_the_repo_lists_already_says_where_and_isnt_added()
    {
        var listed = new CatalogItem(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("ripgrep") { Subtype = "brew" });
        var rig = new Rig(items: [listed]);
        await rig.PickAsync(Ripgrep);

        rig.Form.Problem.Should().Be("ripgrep is already in Brewfile.");
        rig.Form.PackageSummary.Should().EndWith("in repo");
        await rig.Form.AddAsync();

        rig.Finished.Should().BeEmpty();
        rig.Form.Problem.Should().Be("ripgrep is already in Brewfile.");
    }

    [TestMethod]
    public async Task A_result_in_this_profiles_file_is_refused_there_but_can_go_in_another_profiles()
    {
        var listed = new CatalogItem(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["standard"] },
            new NativeEntry("ripgrep") { Subtype = "brew", File = "Brewfile.standard", Profile = "standard" });
        var rig = new Rig("standard", [listed], ["standard", "minimal-dev"]);
        await rig.PickAsync(Ripgrep);

        rig.Form.Problem.Should().Be("ripgrep is already in Brewfile.standard.");
        rig.Form.Focus = AddItemField.Destination;
        rig.Form.MoveChoice(1);
        rig.Form.Problem.Should().BeNull();

        await rig.Form.AddAsync();

        rig.Finished.Single().Should().StartWith("Added brew \"ripgrep\" to Brewfile.minimal-dev.");
        rig.File("Brewfile.minimal-dev").Should().Be("brew \"ripgrep\"\n");
    }

    [TestMethod]
    public async Task Esc_on_the_search_goes_back_to_the_form_as_it_was()
    {
        var rig = new Rig();
        await rig.PickAsync(Ripgrep);
        rig.Form.Note = "mine";

        rig.Form.SearchPackages();
        rig.Form.CloseSearch();

        rig.Form.ShowsForm.Should().BeTrue();
        (rig.Form.Package, rig.Form.Note).Should().Be((Ripgrep, "mine"));
    }

    [TestMethod]
    public void Other_kinds_keep_their_fields_and_package_is_the_first_kind()
    {
        var rig = new Rig();

        rig.Form.Kinds.Select(k => k.Kind).Should().StartWith(ItemKind.Package);
        rig.Form.ShowsId.Should().BeFalse();
        rig.Form.MoveKind(1);

        rig.Form.IsToolchain.Should().BeTrue();
        rig.Form.ShowsId.Should().BeTrue();
        rig.Form.ShowsVersion.Should().BeTrue();
        rig.Form.Version.Should().Be("24");
    }
}
