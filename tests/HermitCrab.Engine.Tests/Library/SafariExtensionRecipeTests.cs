using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Library;

/// <summary>The recipes for Safari extensions from the Mac App Store: installed, and turned on in Safari.</summary>
[TestClass]
public sealed class SafariExtensionRecipeTests
{
    private const string OnePassword = "com.1password.safari.extension (2BUA8C4S2C)";
    private const string Kagi = "com.kagimacOS.Kagi-Search.Extension (TFVG979488)";
    private const string Raindrop = "io.raindrop.safari.extension (7459JWM5TY)";
    private const string Simplify = "fyi.simpl.SimplifyGmail.Extension (JBF8Z9CE2Q)";

    // Reads the one key the checks ask plutil for, on a machine that has no plutil. A Mac uses its own.
    private const string StandInPlutil = """
        #!/bin/sh
        [ "$1 $3" = "-extract raw" ] || exit 2
        id=$(printf %s "${2%.Enabled}" | tr -d '\\')
        case "$(grep -F "<key>$id</key>" "$4")" in *"<true/>"*) echo true ;; *"<false/>"*) echo false ;; *) exit 1 ;; esac

        """;

    private static IReadOnlyList<CatalogItem> Example() =>
        ItemCatalog.Build(SpecLoader.Parse(Fixtures.Fixture.Read("safari-extensions.yaml")).Spec!, [], null, TargetOs.MacOS, null).Items;

    [TestMethod]
    [DataRow("1Password for Safari", 1569813296L, "1password-safari")]
    [DataRow("Kagi for Safari", 1622835804L, "kagi-safari")]
    [DataRow("Save to Raindrop.io", 1549370672L, "raindrop-safari")]
    [DataRow("Simplify for Gmail", 1544668450L, "simplify-gmail-safari")]
    public void Adding_the_app_offers_its_recipe_and_the_example_names_it(string app, long number, string recipe)
    {
        var package = new PackageRef(PackageSourceKind.MasApp, app) { AppStoreId = number };

        package.IsWritable.Should().BeTrue();
        RecipeMatch.For(package)!.Ref.Should().Be(new LibraryRef(recipe, 1));
        var item = Example().Single(i => i.Id == app);
        (item.Item.Recipe, item.RecipeProblem, item.SetupLaunch).Should().Be((new LibraryRef(recipe, 1), null, $"open -a \"{app}\""));
    }

    [TestMethod]
    [DataRow("1Password for Safari", OnePassword, "1Password")]
    [DataRow("Kagi for Safari", Kagi, "Kagi for Safari")]
    [DataRow("Save to Raindrop.io", Raindrop, "Raindrop.io")]
    [DataRow("Simplify for Gmail", Simplify, "Simplify for Gmail")]
    public async Task It_is_set_up_once_the_extension_is_on_in_safari_and_otherwise_says_where_to_turn_it_on(string app, string extension, string name)
    {
        var other = extension == Kagi ? OnePassword : Kagi;
        var todo = (ItemState.Manual, $"Installed. Turn on {name} in Safari › Settings › Extensions.");

        (await CheckAsync(app, List((extension, true), (other, false)))).State.Should().Be(ItemState.Ok);
        Verdict(await CheckAsync(app, List((extension, false), (other, true)))).Should().Be(todo, "it's off");
        Verdict(await CheckAsync(app, List((other, true)))).Should().Be(todo, "Safari hasn't seen it yet");
        Verdict(await CheckAsync(app, null)).Should().Be(todo, "Safari has never been opened");
    }

    [TestMethod]
    public async Task When_macos_keeps_the_terminal_out_of_safaris_folder_it_says_so_and_never_says_its_set_up()
    {
        var result = await CheckAsync("1Password for Safari", List((OnePassword, true)), readable: false);

        Verdict(result).Should().Be((ItemState.Manual,
            "Installed. macOS won't let this terminal see Safari's extensions. Allow it in System Settings › Privacy & Security › Full Disk Access."));
    }

    private static (ItemState, string) Verdict(ItemResult result) => (result.State, result.Summary);

    private static string List(params (string Id, bool On)[] extensions) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<plist version=\"1.0\">\n<dict>\n"
        + string.Concat(extensions.Select(e => $"<key>{e.Id}</key><dict><key>Enabled</key><{(e.On ? "true" : "false")}/></dict>\n"))
        + "</dict>\n</plist>\n";

    // Runs the recipe's own check in /bin/sh, with a home folder of its own holding Safari's list of extensions.
    private static async Task<ItemResult> CheckAsync(string app, string? list, bool readable = true)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("The check runs in /bin/sh.");
        }

        var item = Example().Single(i => i.Id == app);
        var local = new LocalTransport();
        return await local.WithTempDirectoryAsync(async home =>
        {
            var folder = Path.Combine(home, "Library/Containers/com.apple.Safari/Data/Library/Safari/WebExtensions");
            var file = Path.Combine(folder, "Extensions.plist");
            Directory.CreateDirectory(folder);
            if (list is not null)
            {
                await File.WriteAllTextAsync(file, list);
            }

            var path = Environment.GetEnvironmentVariable("PATH");
            if (!OperatingSystem.IsMacOS())
            {
                var plutil = Path.Combine(home, "plutil");
                await File.WriteAllTextAsync(plutil, StandInPlutil);
                Mode(plutil, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                path = $"{home}:{path}";
            }

            if (!readable)
            {
                Mode(file, UnixFileMode.None);
            }

            var transport = new FakeTransport().Expect(c => c.Executable == "/bin/sh", c => local.RunAsync(c with
            {
                WorkingDirectory = null,
                Environment = new Dictionary<string, string> { ["HOME"] = home, ["PATH"] = path! },
            }).GetAwaiter().GetResult());
            transport.Target = transport.Target with { Os = TargetOs.MacOS };
            return await Checker.CheckSetupAsync(new ItemResult(item, ItemState.Ok, "Installed."), Context(transport), default);
        });
    }

    private static void Mode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }
}
