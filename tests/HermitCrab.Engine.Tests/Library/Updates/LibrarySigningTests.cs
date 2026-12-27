using System.Text;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Library.Updates;
using static HermitCrab.Engine.Tests.Library.Updates.SignedLibraryTests;

namespace HermitCrab.Engine.Tests.Library.Updates;

/// <summary>What tools/library-signing.cs decides: where a key may go, what signing over the published file means,
/// and replacing a key. Keys are made here and thrown away; folders are in a temp folder.</summary>
[TestClass]
public sealed class LibrarySigningTests
{
    private string _folder = null!;

    private static readonly LibraryFile NoBuiltIn = LibraryFileTests.Parse(LibraryFileTests.File(1));

    // A library as HermitCrab reads it, with these recipes.
    private static byte[] Lib(long serial, string recipes = "") => Encoding.UTF8.GetBytes(LibraryFileTests.File(serial, recipes: recipes));

    private const string AppV1 = LibraryFileTests.Recipe;

    private static readonly string AppV1Changed = AppV1.Replace("\"Signed in.\"", "\"Signed in, and more.\"", StringComparison.Ordinal);

    private static readonly string AppV2 = AppV1.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);

    [TestInitialize]
    public void Before() => _folder = Directory.CreateTempSubdirectory("hermitcrab-signing-").FullName;

    [TestCleanup]
    public void After() => Directory.Delete(_folder, recursive: true);

    private string Repo()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_folder, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(Path.Combine(repo, "docs"));
        return repo;
    }

    // --- Where a key may be written ---

    [TestMethod]
    public void A_new_path_outside_any_repository_is_fine()
    {
        LibrarySigning.KeyPathProblem(Path.Combine(_folder, "key.pem"), onWindows: false).Should().BeNull();
    }

    [TestMethod]
    public void A_path_inside_a_repository_is_refused()
    {
        var repo = Repo();

        LibrarySigning.KeyPathProblem(Path.Combine(repo, "docs", "key.pem"), onWindows: false)
            .Should().Contain($"inside the git repository at {repo}");
    }

    /// <summary>A folder outside the repo that's a link into it: following the link, the key would be in the repo.</summary>
    [TestMethod]
    public void A_link_into_a_repository_is_followed_and_refused()
    {
        var repo = Repo();
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(outside, "keys"), Path.Combine(repo, "docs"));

        var problem = LibrarySigning.KeyPathProblem(Path.Combine(outside, "keys", "key.pem"), onWindows: false);

        problem.Should().Contain("inside the git repository").And.Contain("once links are followed");
    }

    [TestMethod]
    public void A_relative_link_into_a_repository_is_followed_too()
    {
        Repo();
        Directory.CreateSymbolicLink(Path.Combine(_folder, "keys"), Path.Combine("repo", "docs"));

        LibrarySigning.KeyPathProblem(Path.Combine(_folder, "keys", "key.pem"), onWindows: false).Should().Contain("inside the git repository");
    }

    [TestMethod]
    public void An_existing_file_or_a_dangling_link_is_never_written_over()
    {
        File.WriteAllText(Path.Combine(_folder, "there.pem"), "");
        File.CreateSymbolicLink(Path.Combine(_folder, "dangling.pem"), Path.Combine(_folder, "nowhere"));

        LibrarySigning.KeyPathProblem(Path.Combine(_folder, "there.pem"), onWindows: false).Should().Contain("already exists");
        LibrarySigning.KeyPathProblem(Path.Combine(_folder, "dangling.pem"), onWindows: false).Should().Contain("already exists");
    }

    [TestMethod]
    public void A_missing_folder_is_refused()
    {
        LibrarySigning.KeyPathProblem(Path.Combine(_folder, "none", "key.pem"), onWindows: false).Should().Contain("doesn't exist");
    }

    [TestMethod]
    public void On_Windows_it_says_to_make_the_key_on_the_Mac()
    {
        LibrarySigning.KeyPathProblem(Path.Combine(_folder, "key.pem"), onWindows: true).Should().StartWith("Make the key on the Mac");
    }

    // --- Signing over the published file ---

    [TestMethod]
    public void With_nothing_published_all_of_the_library_is_shown()
    {
        var plan = LibrarySigning.Plan(Lib(11), published: null, [], replaceUntrusted: false, NoBuiltIn);

        plan.Refusal.Should().BeNull();
        plan.Previous.Should().BeEmpty();
        plan.Serial.Should().Be(11);
    }

    [TestMethod]
    public void Signing_over_a_trusted_file_needs_a_higher_serial_and_shows_what_changed_since_it()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var published = SignedLibrary.Sign(key, Lib(11));

        var plan = LibrarySigning.Plan(Lib(12), published, keys, replaceUntrusted: false, NoBuiltIn);
        var same = LibrarySigning.Plan(Lib(11), published, keys, replaceUntrusted: false, NoBuiltIn);

        plan.Refusal.Should().BeNull();
        plan.Heading.Should().Be("What changed since the published library (serial 11 → 12, format 1):");
        plan.Previous.Should().Equal(Lib(11));
        same.Refusal.Should().StartWith("The library has serial 11, and the published library has 11. Raise the serial");
    }

    [TestMethod]
    public void A_library_without_a_readable_serial_is_refused()
    {
        LibrarySigning.Plan("{\"format\":1}"u8.ToArray(), null, [], replaceUntrusted: false, NoBuiltIn).Refusal.Should().StartWith("The library isn't a JSON object");
    }

    /// <summary>The whole path of replacing a key: sign with key 1, take key 1 out of the list, sign with key 2.</summary>
    [TestMethod]
    public void Replacing_a_key_goes_over_the_old_file_only_with_the_flag_and_shows_it_as_unverified()
    {
        using var first = NewKey();
        using var second = NewKey();
        string[] before = [SignedLibrary.PublicKey(first)];
        string[] after = [SignedLibrary.PublicKey(second)];

        // Key 1, trusted: the first library.
        LibrarySigning.Plan(Lib(11), null, before, replaceUntrusted: false, NoBuiltIn).Refusal.Should().BeNull();
        LibrarySigning.KeyProblem(first, before).Should().BeNull();
        var (published, signed) = LibrarySigning.Sign(first, Lib(11), before);
        signed.Library!.Serial.Should().Be(11);

        // Key 1 taken out, key 2 in: without the flag, the old file stops it, and the refusal names the flag.
        var blocked = LibrarySigning.Plan(Lib(12), published, after, replaceUntrusted: false, NoBuiltIn);
        blocked.Refusal.Should().Contain("doesn't verify").And.Contain(LibrarySigning.ReplaceUntrusted);

        // With it: the old file is shown as unverified, with the serial it claims, and still diffed.
        var plan = LibrarySigning.Plan(Lib(12), published, after, replaceUntrusted: true, NoBuiltIn);
        plan.Refusal.Should().BeNull();
        plan.Heading.Should().Contain("isn't signed by a key this checkout trusts").And.Contain("It claims serial 11, UNVERIFIED");
        plan.Previous.Should().Equal(Lib(11), "the diff is against the library inside the old file");

        LibrarySigning.KeyProblem(first, after).Should().Contain("isn't in src/HermitCrab.Engine/Library/Updates/LibraryKeys.cs");
        LibrarySigning.KeyProblem(second, after).Should().BeNull();
        var (replacement, check) = LibrarySigning.Sign(second, Lib(12), after);
        check.Library!.KeyId.Should().Be(SignedLibrary.KeyId(SignedLibrary.PublicKey(second)));

        // The workflow's check: refused against the old file unless told to go over it.
        LibrarySigning.Verify(replacement!, published, after, replaceUntrusted: false).Problem.Should().Contain("the published library doesn't verify")
            .And.Contain(LibrarySigning.ReplaceUntrusted);
        var over = LibrarySigning.Verify(replacement!, published, after, replaceUntrusted: true);
        over.Library!.Serial.Should().Be(12);
        over.Note.Should().Contain("replaced without comparing serials");
        SignedLibrary.Open(published!, after).Library.Should().BeNull("installed copies with key 2 only refuse the old file");
    }

    /// <summary>The flag lets go of the serial comparison only, never of the file's own signature.</summary>
    [TestMethod]
    public void Verify_refuses_a_file_that_does_not_verify_even_with_the_flag()
    {
        using var key = NewKey();
        using var other = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];

        LibrarySigning.Verify(SignedLibrary.Sign(other, Lib(12)), null, keys, replaceUntrusted: true).Problem
            .Should().Be("it doesn't verify: its signature doesn't match any key this HermitCrab trusts");
    }

    [TestMethod]
    public void Verify_newer_than_needs_a_higher_serial_than_the_published_file()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var published = SignedLibrary.Sign(key, Lib(12));

        LibrarySigning.Verify(SignedLibrary.Sign(key, Lib(12)), published, keys, replaceUntrusted: true).Problem
            .Should().Be("its serial, 12, is no higher than the published library's 12; HermitCrab would refuse it");
        LibrarySigning.Verify(SignedLibrary.Sign(key, Lib(13)), published, keys, replaceUntrusted: false).Library!.Serial.Should().Be(13);
    }

    [TestMethod]
    public void An_unsigned_published_file_is_shown_whole_with_the_flag()
    {
        var plan = LibrarySigning.Plan(Lib(12), Encoding.UTF8.GetBytes("not a signed file"), [], replaceUntrusted: true, NoBuiltIn);

        plan.Previous.Should().Equal(Encoding.UTF8.GetBytes("not a signed file"));
        plan.Heading.Should().Contain("It claims no serial that can be read, UNVERIFIED");
    }

    // --- What the library itself must be ---

    [TestMethod]
    [DataRow("""{"format": 2, "serial": 11, "recipes": []}""", "It's library format 2")]
    [DataRow("""{"format": 1, "serial": 11, "recipes": {}}""", "Its recipes aren't a list.")]
    public void A_library_HermitCrab_would_refuse_is_never_signed(string json, string why)
    {
        LibrarySigning.Plan(Encoding.UTF8.GetBytes(json), null, [], replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().StartWith("HermitCrab would refuse this library.").And.Contain(why).And.EndWith("Nothing was signed.");
    }

    [TestMethod]
    [DataRow(""", "extra": []""", "", "extra: a kind of entry this HermitCrab doesn't know.")]
    [DataRow("", """{"id": "Not An Id", "version": 1, "title": "T", "description": "d", "packages": [{"os": "macos", "backend": "brew", "id": "a", "check": ["exit 0"]}]}""", "its id isn't one.")]
    [DataRow("", """{"id": "app", "version": 1, "surprise": true, "title": "T", "description": "d", "packages": [{"os": "macos", "backend": "brew", "id": "a", "check": ["exit 0"]}]}""", "recipes[0]")]
    public void A_library_HermitCrab_would_read_only_part_of_is_never_signed(string extra, string recipes, string why)
    {
        var library = Encoding.UTF8.GetBytes(LibraryFileTests.File(11, recipes: recipes, extra: extra));

        LibrarySigning.Plan(library, null, [], replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().StartWith("HermitCrab would leave part of this library out:").And.Contain(why);
    }

    [TestMethod]
    public void A_published_version_can_be_kept_and_added_to_but_never_changed_or_left_out()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var published = SignedLibrary.Sign(key, Lib(11, AppV1));

        LibrarySigning.Plan(Lib(12, $"{AppV1}, {AppV2}"), published, keys, replaceUntrusted: false, NoBuiltIn).Refusal.Should().BeNull();
        LibrarySigning.Plan(Lib(12, AppV1Changed), published, keys, replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().Be("The library changes recipe app@1 that the published library has. A version never changes or goes once it's out: give the change a new version. Nothing was signed.");
        LibrarySigning.Plan(Lib(12, AppV2), published, keys, replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().StartWith("The library leaves out recipe app@1 that the published library has.");
    }

    [TestMethod]
    public void A_built_in_version_can_never_be_changed_or_left_out_even_with_nothing_published()
    {
        var builtIn = LibraryFileTests.Parse(LibraryFileTests.File(1, settings: LibraryFileTests.Setting, recipes: AppV1));
        var setting = LibraryFileTests.Setting;
        var settingChanged = setting.Replace("\"title\": \"X\"", "\"title\": \"Y\"", StringComparison.Ordinal);

        Plan(setting, AppV1).Refusal.Should().BeNull();
        Plan(setting, AppV1Changed).Refusal.Should().StartWith("The library changes recipe app@1 that the library built into HermitCrab has.");
        Plan(settingChanged, AppV1).Refusal.Should().StartWith("The library changes setting dock-x@1 that the library built into HermitCrab has.");
        Plan("", AppV1).Refusal.Should().StartWith("The library leaves out setting dock-x@1 that the library built into HermitCrab has.");

        SigningPlan Plan(string settings, string recipes) => LibrarySigning.Plan(
            Encoding.UTF8.GetBytes(LibraryFileTests.File(11, settings, recipes)), null, [], replaceUntrusted: false, builtIn);
    }

    /// <summary>After a key is lost or leaked, its file isn't trusted: what it says it published can't hold the
    /// replacement to anything, and a leaked key's own versions may have to go.</summary>
    [TestMethod]
    public void An_untrusted_published_file_holds_the_replacement_to_none_of_its_versions()
    {
        using var first = NewKey();
        using var second = NewKey();
        var published = SignedLibrary.Sign(first, Lib(11, AppV1));

        LibrarySigning.Plan(Lib(12, AppV1Changed), published, [SignedLibrary.PublicKey(second)], replaceUntrusted: true, NoBuiltIn).Refusal
            .Should().BeNull();
    }
}
