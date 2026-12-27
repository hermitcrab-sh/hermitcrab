using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>A package and its other OS's pair (<see cref="PackagePairing"/>) added together: one
/// <see cref="RepoActions.AddPackagesAsync"/> call, each in its own package manager's file, whichever OS adds them.</summary>
[TestClass]
public sealed class RepoActionsPairTests
{
    private const string GitOnly = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";

    private static RepoActions Build(FakeTransport transport, TargetOs os = TargetOs.MacOS, string? profile = null, IReadOnlyList<string>? profiles = null)
    {
        transport.Target = transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t")) { Profile = profile };
        return new RepoActions(new Workspace(context, [], []) { RepoProfiles = profiles ?? [] });
    }

    // The repo's files as one OS writes them: on Windows a path joins "/repo" with a backslash.
    private static string Path(TargetOs os, string file) => os == TargetOs.Windows ? $"/repo\\{file.Replace('/', '\\')}" : $"/repo/{file}";

    private static FakeTransport Repo(TargetOs os, params (string File, string Text)[] files)
    {
        var transport = new FakeTransport().WithFile(Path(os, "hermitcrab.yaml"), "items: []\n");
        foreach (var (file, text) in files)
        {
            transport.WithFile(Path(os, file), text);
        }

        return transport;
    }

    private static PackageHit Hit(PackageSourceKind kind, string id) => new(new PackageRef(kind, id), id);

    // The pair as PackagePairing gives it: a WinGet id with no source, which the configuration writes as winget's.
    private static PackageHit Pair(PackageSourceKind kind, string id, string name) => new PackagePair(new PackageRef(kind, id), name).ToHit();

    // Each file by its name in the repo, whichever OS's separator wrote it.
    private static Dictionary<string, string> ByName(FakeTransport transport) =>
        transport.Files.ToDictionary(f => f.Key.Replace('\\', '/'), f => f.Value);

    [TestMethod]
    public async Task A_package_and_its_pair_are_written_in_one_call_and_the_confirmation_names_both()
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var actions = Build(transport);
        var pair = Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox");
        var (where, problem) = await actions.PairDestinationAsync(pair.Ref, new PackageDestination("Brewfile", null));

        var result = await actions.AddPackagesAsync(
            [new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination("Brewfile", null)), new PackageAddition(pair, where!)]);

        problem.Should().BeNull();
        where.Should().Be(new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false));
        result.Problem.Should().BeNull();
        result.Summary.Should().Be("Added 2 packages: cask \"firefox\" to Brewfile; Mozilla.Firefox (from winget) to configuration.dsc.yaml. "
            + "firefox shows as missing until f installs it. Mozilla.Firefox is for Windows, so nothing installs it here.");
        transport.Files["/repo/Brewfile"].Should().Be("brew \"git\"\ncask \"firefox\"\n");
        WingetConfigurationParser.Parse(transport.Files["/repo/configuration.dsc.yaml"]).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Mozilla.Firefox");
        transport.Files["/repo/configuration.dsc.yaml"].Should().EndWith("        id: Mozilla.Firefox\n        source: winget\n");
    }

    /// <summary>Windows adds the WinGet package and offers the cask: the same two entries, the other way round.</summary>
    [TestMethod]
    public async Task On_windows_the_pair_is_the_cask_and_it_is_for_macs()
    {
        var transport = Repo(TargetOs.Windows, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var actions = Build(transport, TargetOs.Windows);
        var pair = Pair(PackageSourceKind.BrewCask, "firefox", "Firefox");
        var (where, _) = await actions.PairDestinationAsync(pair.Ref, new PackageDestination("configuration.dsc.yaml", null));

        var result = await actions.AddPackagesAsync(
            [new PackageAddition(Hit(PackageSourceKind.Winget, "Mozilla.Firefox"), new PackageDestination("configuration.dsc.yaml", null)), new PackageAddition(pair, where!)]);

        result.Summary.Should().Be("Added 2 packages: Mozilla.Firefox (from winget) to configuration.dsc.yaml; cask \"firefox\" to Brewfile. "
            + "Mozilla.Firefox shows as missing until f installs it. firefox is for macOS, so nothing installs it here.");
        transport.Files["/repo\\Brewfile"].Should().Be("brew \"git\"\ncask \"firefox\"\n");
    }

    /// <summary>The package itself refused (Brewfile lists it already), or its pair (a WinGet package the configuration
    /// can't take, or one its file lists already): either way nothing at all is written.</summary>
    [TestMethod]
    [DataRow("firefox", "Mozilla.Firefox", "firefox is already in Brewfile.")]
    [DataRow("mise", "jdx.mise", "jdx.mise isn't put in the WinGet configuration")]
    [DataRow("git", "Git.Git", "Git.Git is already in configuration.dsc.yaml.")]
    public async Task A_refusal_on_either_side_writes_nothing(string cask, string winget, string says)
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"wget\"\ncask \"firefox\"\n"), ("configuration.dsc.yaml", GitOnly));
        var before = ByName(transport);

        var result = await Build(transport).AddPackagesAsync(
        [
            new PackageAddition(Hit(PackageSourceKind.BrewCask, cask), new PackageDestination("Brewfile", null)) { Note = "Browser", Stage = 20 },
            new PackageAddition(Pair(PackageSourceKind.Winget, winget, winget), new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false)) { Note = "Browser", Stage = 20 },
        ]);

        result.Problem.Should().Contain(says);
        ByName(transport).Should().BeEquivalentTo(before, "neither file, nor the spec, was written");
    }

    /// <summary>A Mac adding the first WinGet package (and Windows the first Homebrew one) writes exactly what adding it
    /// on its own OS does: the file, its before_ install script and its .chezmoiignore line.</summary>
    [TestMethod]
    [DataRow(TargetOs.MacOS, TargetOs.Windows, PackageSourceKind.Winget, "Mozilla.Firefox", "configuration.dsc.yaml")]
    [DataRow(TargetOs.Windows, TargetOs.MacOS, PackageSourceKind.BrewCask, "firefox", "Brewfile")]
    [DataRow(TargetOs.Windows, TargetOs.MacOS, PackageSourceKind.BrewFormula, "jq", "Brewfile")]
    public async Task The_first_package_for_the_other_os_creates_its_file_and_script_as_that_os_would(TargetOs from, TargetOs on, PackageSourceKind kind, string id, string file)
    {
        var elsewhere = Repo(from);
        var there = Repo(on);
        var pair = Pair(kind, id, id);
        var away = Build(elsewhere, from);
        var (where, _) = await away.PairDestinationAsync(pair.Ref, new PackageDestination("x", null));

        var fromElsewhere = await away.AddPackagesAsync([new PackageAddition(pair, where!)]);
        var fromThere = await Build(there, on).AddPackageAsync(Hit(kind, id), new PackageDestination(file, null));

        (fromElsewhere.Problem, fromThere.Problem).Should().Be((null, null));
        ByName(elsewhere).Should().BeEquivalentTo(ByName(there));
        var script = kind == PackageSourceKind.Winget ? "run_onchange_before_install-packages.ps1.tmpl" : "run_onchange_before_install-packages.sh.tmpl";
        ByName(elsewhere).Keys.Should().Contain(["/repo/" + file, "/repo/.chezmoiscripts/" + script, "/repo/.chezmoiignore"]);
        ByName(elsewhere)["/repo/.chezmoiignore"].Should().Contain(file);
        fromElsewhere.Summary.Should().EndWith($"{id} is for {(kind == PackageSourceKind.Winget ? "Windows" : kind == PackageSourceKind.BrewCask ? "macOS" : "macOS and Linux")}, so nothing installs it here.");
    }

    /// <summary>For: the shared file's pair goes in the other shared file, and a profile's in that profile's file,
    /// never installed here; a profile file with no shared file beside it (which the install script reads first) is
    /// a reason, not somewhere else to write it.</summary>
    [TestMethod]
    public async Task For_maps_to_the_same_machines_file_on_the_other_os()
    {
        var both = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var brewOnly = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"));
        var winget = new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox");
        var actions = Build(both, profile: "work", profiles: ["travel"]);

        (await actions.PairDestinationAsync(winget, new PackageDestination("Brewfile", null))).Should().Be(
            (new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false), (string?)null));
        (await actions.PairDestinationAsync(winget, new PackageDestination("Brewfile.work", "work"))).Should().Be(
            (new PackageDestination("configuration.work.dsc.yaml", "work", ThisMachine: false), (string?)null));
        (await actions.PairDestinationAsync(winget, new PackageDestination("Brewfile.travel", "travel", ThisMachine: false))).Should().Be(
            (new PackageDestination("configuration.travel.dsc.yaml", "travel", ThisMachine: false), (string?)null));
        (await Build(brewOnly, profile: "work").PairDestinationAsync(winget, new PackageDestination("Brewfile.work", "work"))).Should().Be(((PackageDestination?)null,
            "Mozilla.Firefox can't go in configuration.work.dsc.yaml yet: the repo has no configuration.dsc.yaml, which the install script reads first. Choose every machine to add both."));
    }

    [TestMethod]
    public async Task A_pair_for_a_profile_says_whose_machines_it_is_for()
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));
        var actions = Build(transport, profile: "work");
        var pair = Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox");
        var (where, _) = await actions.PairDestinationAsync(pair.Ref, new PackageDestination("Brewfile.work", "work"));

        var result = await actions.AddPackagesAsync([new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination("Brewfile.work", "work")), new PackageAddition(pair, where!)]);

        result.Summary.Should().EndWith("Mozilla.Firefox is for work machines on Windows, so nothing installs it here.");
        WingetConfigurationParser.Parse(transport.Files["/repo/configuration.work.dsc.yaml"]).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
    }

    /// <summary>Stage numbers order every OS's setup (SetupRun groups each OS's items by them), so the pair gets the
    /// package's stage, and its note: it is the same app.</summary>
    [TestMethod]
    public async Task The_note_and_stage_go_with_the_pair_and_only_the_cask_is_kept_to_macs()
    {
        var transport = Repo(TargetOs.MacOS, ("Brewfile", "brew \"git\"\n"), ("configuration.dsc.yaml", GitOnly));

        var result = await Build(transport).AddPackagesAsync(
        [
            new PackageAddition(Hit(PackageSourceKind.BrewCask, "firefox"), new PackageDestination("Brewfile", null)) { Note = "Browser", Stage = 20 },
            new PackageAddition(Pair(PackageSourceKind.Winget, "Mozilla.Firefox", "Mozilla Firefox"), new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false)) { Note = "Browser", Stage = 20 },
        ]);

        result.Problem.Should().BeNull();
        var items = SpecLoader.Parse(transport.Files["/repo/hermitcrab.yaml"]).Spec!.Items;
        items.Select(i => (i.Id, i.Backend, i.Stage, i.Note)).Should().Equal(
            ("firefox", (PackageBackend?)PackageBackend.Brew, (int?)20, "Browser"), ("Mozilla.Firefox", PackageBackend.Winget, 20, "Browser"));
        items[0].Os.Should().Equal(TargetOs.MacOS);
        items[1].Os.Should().BeEmpty();
        result.Summary.Should().Contain(", with 2 notes and 2 stages in hermitcrab.yaml.");
    }

    [TestMethod]
    [DataRow(PackageSourceKind.Winget, TargetOs.MacOS, "Windows")]
    [DataRow(PackageSourceKind.Winget, TargetOs.Linux, "Windows")]
    [DataRow(PackageSourceKind.Winget, TargetOs.Windows, null)]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.Windows, "macOS")]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.Linux, "macOS")]
    [DataRow(PackageSourceKind.BrewCask, TargetOs.MacOS, null)]
    [DataRow(PackageSourceKind.BrewFormula, TargetOs.Windows, "macOS and Linux")]
    [DataRow(PackageSourceKind.BrewFormula, TargetOs.Linux, null)]
    [DataRow(PackageSourceKind.Mise, TargetOs.Windows, null)]
    public void Other_os_names_where_a_package_installs_when_it_isnt_here(PackageSourceKind kind, TargetOs os, string? other) =>
        Build(new FakeTransport(), os).OtherOs(new PackageRef(kind, "x")).Should().Be(other);
}
