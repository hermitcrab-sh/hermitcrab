using System.Security.Cryptography;
using HermitCrab.Engine.Library.Updates;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Tests.Search;
using static HermitCrab.Engine.Tests.Library.Updates.SignedLibraryTests;

namespace HermitCrab.Engine.Tests.Library.Updates;

/// <summary>Library updates on a machine: the daily download, the last good copy in a real temp folder, and the off
/// switch. The downloader is a fake; nothing touches the network.</summary>
[TestClass]
public sealed class LibraryUpdatesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    private ECDsa _key = null!;
    private string _folder = null!;
    private FixedClock _clock = null!;
    private Server _server = null!;

    [TestInitialize]
    public void Before()
    {
        _key = NewKey();
        _folder = Directory.CreateTempSubdirectory("hermitcrab-library-").FullName;
        _clock = new FixedClock(Start);
        _server = new Server();
    }

    [TestCleanup]
    public void After()
    {
        _key.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>A published file and how it's served: the address it came from (after redirects), and its ETag.</summary>
    private sealed class Server : IIndexDownloader
    {
        public byte[]? File { get; set; }

        public string ETag { get; set; } = "\"one\"";

        public Uri From { get; set; } = LibraryUpdates.Address;

        public bool Offline { get; set; }

        public List<string?> SentETags { get; } = [];

        /// <summary>How far the last body was read.</summary>
        public long Read { get; private set; }

        public async Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default)
        {
            url.Should().Be(LibraryUpdates.Address);
            SentETags.Add(etag);
            if (Offline || File is null)
            {
                return new IndexFetch(IndexFetchStatus.Failed, Problem: Offline ? "couldn't find github.com: offline" : "github.com answered 404 Not Found.");
            }

            if (etag == ETag)
            {
                return new IndexFetch(IndexFetchStatus.NotModified, etag);
            }

            var body = new MemoryStream(File);
            await read(body, ct);
            Read = body.Position;
            return new IndexFetch(IndexFetchStatus.Downloaded, ETag) { From = From };
        }
    }

    private LibraryUpdates Updates(IReadOnlyList<string>? keys = null) =>
        new(_folder, _server, _clock, keys ?? [SignedLibrary.PublicKey(_key)], BuiltIn);

    private byte[] Signed(long serial, ECDsa? key = null) => SignedLibrary.Sign(key ?? _key, LibraryJson(serial));

    private string CopyPath => Path.Combine(_folder, LibraryUpdates.CopyName);

    private async Task<byte[]> SavedCopy(long serial)
    {
        _server.File = Signed(serial);
        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        return File.ReadAllBytes(CopyPath);
    }

    [TestMethod]
    public async Task A_newer_signed_library_is_saved_and_used_from_the_next_load()
    {
        _server.File = Signed(11);
        var updates = Updates();
        updates.Load(enabled: true).Newer.Should().BeNull("nothing has been downloaded yet");

        var check = await updates.CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        check.Note.Should().StartWith("Downloaded library 11, signed by key ").And.EndWith("; HermitCrab uses it from the next time it starts.");
        File.ReadAllBytes(CopyPath).Should().Equal(_server.File);
        var load = updates.Load(enabled: true);
        load.Newer!.Serial.Should().Be(11);
        load.Newer.Library.Should().Equal(LibraryJson(11));
        load.Note.Should().BeNull();
        Directory.GetFiles(_folder).Select(Path.GetFileName).Should().BeEquivalentTo([LibraryUpdates.CopyName, LibraryUpdates.StateName], "no temp file is left");
    }

    [TestMethod]
    public async Task With_no_trusted_keys_nothing_is_downloaded_and_no_copy_is_used()
    {
        await SavedCopy(11);
        _server.SentETags.Clear();
        _clock.Now += TimeSpan.FromDays(2);

        var updates = Updates(keys: []);

        (await updates.CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Off);
        _server.SentETags.Should().BeEmpty();
        updates.Load(enabled: true).Should().Be(new LibraryLoad(null));
    }

    [TestMethod]
    public async Task Turned_off_nothing_is_fetched_and_the_copy_already_here_is_not_used()
    {
        await SavedCopy(11);
        _server.SentETags.Clear();
        _clock.Now += TimeSpan.FromDays(2);
        _server.File = Signed(12);

        (await Updates().CheckAsync(enabled: false)).Outcome.Should().Be(LibraryUpdateOutcome.Off);

        _server.SentETags.Should().BeEmpty();
        Updates().Load(enabled: false).Should().Be(new LibraryLoad(null));
        Updates().Load(enabled: true).Newer!.Serial.Should().Be(11, "turned back on, the copy is still there, and still checked");
    }

    [TestMethod]
    public async Task It_checks_at_most_once_a_day_and_then_asks_with_the_ETag()
    {
        await SavedCopy(11);
        var updates = Updates();

        _clock.Now += TimeSpan.FromHours(23);
        (await updates.CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.NotDue);
        _server.SentETags.Should().HaveCount(1);

        _clock.Now += TimeSpan.FromHours(1);
        (await updates.CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Unchanged);
        _server.SentETags.Should().Equal(null, "\"one\"");
    }

    [TestMethod]
    public async Task A_check_time_in_the_future_does_not_stop_checks()
    {
        await SavedCopy(11);
        _clock.Now = Start - TimeSpan.FromDays(30);   // the clock was wrong at the last check, or put back since

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Unchanged);
        _server.SentETags.Should().HaveCount(2);
    }

    [TestMethod]
    public async Task No_ETag_is_sent_without_a_whole_copy_to_stand_for()
    {
        await SavedCopy(11);
        File.Delete(CopyPath);
        _clock.Now += TimeSpan.FromDays(1);

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        _server.SentETags.Should().Equal(null, null);
    }

    [TestMethod]
    public async Task Offline_nothing_changes_and_the_copy_here_is_still_used()
    {
        var copy = await SavedCopy(11);
        _clock.Now += TimeSpan.FromDays(1);
        _server.Offline = true;

        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Failed);
        check.Note.Should().Be("Couldn't check for a library update: couldn't find github.com: offline");
        File.ReadAllBytes(CopyPath).Should().Equal(copy);
        Updates().Load(enabled: true).Newer!.Serial.Should().Be(11);
    }

    [TestMethod]
    public async Task Offline_with_no_copy_the_built_in_library_is_used()
    {
        _server.Offline = true;

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Failed);

        File.Exists(CopyPath).Should().BeFalse();
        Updates().Load(enabled: true).Should().Be(new LibraryLoad(null));
    }

    [TestMethod]
    public async Task A_file_signed_with_another_key_is_refused_and_the_copy_stays()
    {
        var copy = await SavedCopy(11);
        _clock.Now += TimeSpan.FromDays(1);
        using var other = NewKey();
        _server.File = Signed(12, other);
        _server.ETag = "\"two\"";

        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Refused);
        check.Note.Should().Be("A library update was refused, and nothing changed: its signature doesn't match any key this HermitCrab trusts.");
        File.ReadAllBytes(CopyPath).Should().Equal(copy);
        Updates().Load(enabled: true).Newer!.Serial.Should().Be(11);
    }

    [TestMethod]
    public async Task A_flipped_byte_in_the_download_is_refused()
    {
        var file = Signed(11);
        file[^3] ^= 0x01;
        _server.File = file;

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Refused);

        File.Exists(CopyPath).Should().BeFalse();
    }

    [TestMethod]
    public async Task A_truncated_download_is_refused()
    {
        _server.File = Signed(11)[..^1];

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Refused);

        File.Exists(CopyPath).Should().BeFalse();
    }

    /// <summary>An endless body: the download stops reading one byte past the cap.</summary>
    [TestMethod]
    public async Task An_oversized_download_is_refused_without_reading_it_all()
    {
        var body = new byte[SignedLibrary.MaxSize * 2];
        _server.File = body;

        var check = await Updates().CheckAsync(enabled: true);

        check.Note.Should().Be("A library update was refused, and nothing changed: it's larger than 4 MB.");
        _server.Read.Should().Be(SignedLibrary.MaxSize + 1);
        File.Exists(CopyPath).Should().BeFalse();
    }

    [TestMethod]
    public async Task A_file_older_than_the_copy_here_is_refused_so_an_old_signed_file_cannot_be_replayed()
    {
        var copy = await SavedCopy(12);
        _clock.Now += TimeSpan.FromDays(1);
        _server.File = Signed(11);
        _server.ETag = "\"older\"";

        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Refused);
        check.Note.Should().Be("A library update was refused, and nothing changed: its serial, 11, isn't higher than 12, the newest this HermitCrab already has.");
        File.ReadAllBytes(CopyPath).Should().Equal(copy);
    }

    [TestMethod]
    public async Task A_different_file_with_the_same_serial_as_the_copy_is_refused()
    {
        var copy = await SavedCopy(12);
        _clock.Now += TimeSpan.FromDays(1);
        _server.File = SignedLibrary.Sign(_key, LibraryJson(12, rest: "\"entries\":[1]"));
        _server.ETag = "\"same-serial\"";

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Refused);
        File.ReadAllBytes(CopyPath).Should().Equal(copy);
    }

    /// <summary>A release whose built-in library has caught up: the published file is no newer, which is how it should
    /// end, so it's said nowhere.</summary>
    [TestMethod]
    public async Task A_file_no_newer_than_the_built_in_library_is_passed_over_quietly()
    {
        _server.File = Signed(BuiltIn.Serial);

        var check = await Updates().CheckAsync(enabled: true);

        check.Should().Be(new LibraryUpdate(LibraryUpdateOutcome.Unchanged));
        File.Exists(CopyPath).Should().BeFalse();
    }

    [TestMethod]
    public async Task An_unknown_format_is_refused()
    {
        _server.File = SignedLibrary.Sign(_key, LibraryJson(11, format: 2));

        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Refused);
        check.Note.Should().Contain("format 2");
        File.Exists(CopyPath).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("http://objects.githubusercontent.com/library.signed")]
    [DataRow(null)]
    public async Task A_download_that_was_not_served_over_HTTPS_is_refused(string? from)
    {
        _server.File = Signed(11);
        _server.From = from is null ? null! : new Uri(from);

        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Refused);
        check.Note.Should().Contain("not over HTTPS");
        File.Exists(CopyPath).Should().BeFalse();
    }

    [TestMethod]
    public void Only_an_HTTPS_address_can_be_used()
    {
        var plain = () => new LibraryUpdates(_folder, _server, _clock, [SignedLibrary.PublicKey(_key)], BuiltIn, new Uri("http://github.com/library.signed"));

        plain.Should().Throw<ArgumentException>();
    }

    [TestMethod]
    public async Task A_tampered_copy_is_set_aside_at_load_and_replaced_at_the_next_check_whatever_the_day()
    {
        await SavedCopy(11);
        var tampered = File.ReadAllBytes(CopyPath);
        tampered[^3] ^= 0x01;
        File.WriteAllBytes(CopyPath, tampered);

        var load = Updates().Load(enabled: true);

        load.Newer.Should().BeNull();
        load.Note.Should().Be("The library update downloaded earlier was set aside, and HermitCrab uses the library it was built with: its signature doesn't match any key this HermitCrab trusts.");

        _clock.Now += TimeSpan.FromMinutes(5);
        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        _server.SentETags.Should().Equal(null, null);
        Updates().Load(enabled: true).Newer!.Serial.Should().Be(11);
    }

    /// <summary>A key taken out of the list (after a leak, say): the copy it signed no longer verifies, and neither does
    /// the published file, still signed with it. The copy goes, so the next start keeps to the day's limit rather than
    /// downloading and refusing again.</summary>
    [TestMethod]
    public async Task A_copy_that_no_longer_verifies_is_removed_so_a_refused_download_waits_a_day()
    {
        await SavedCopy(11);
        using var replacement = NewKey();
        var updates = Updates(keys: [SignedLibrary.PublicKey(replacement)]);
        _clock.Now += TimeSpan.FromMinutes(5);

        var check = await updates.CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Refused);
        File.Exists(CopyPath).Should().BeFalse("it verifies with no trusted key, so it's never used");
        _clock.Now += TimeSpan.FromMinutes(5);
        (await updates.CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.NotDue);
        _server.SentETags.Should().HaveCount(2, "the first download, and the one that found the copy damaged");
        updates.Load(enabled: true).Should().Be(new LibraryLoad(null));
    }

    [TestMethod]
    public void A_copy_replaced_by_an_unsigned_library_is_set_aside()
    {
        File.WriteAllBytes(CopyPath, LibraryJson(99));

        var load = Updates().Load(enabled: true);

        load.Newer.Should().BeNull();
        load.Note.Should().EndWith("it isn't a signed library file.");
    }

    [TestMethod]
    public void A_copy_grown_past_the_cap_is_set_aside()
    {
        File.WriteAllBytes(CopyPath, [.. Signed(11), .. new byte[SignedLibrary.MaxSize]]);

        Updates().Load(enabled: true).Note.Should().EndWith("it's larger than 4 MB.");
    }

    /// <summary>A release has caught up with the copy here: the built-in library wins, and nothing is said.</summary>
    [TestMethod]
    public async Task A_copy_no_newer_than_the_built_in_library_is_left_unused_quietly()
    {
        await SavedCopy(11);

        var load = new LibraryUpdates(_folder, _server, _clock, [SignedLibrary.PublicKey(_key)], BuiltIn with { Serial = 11 }).Load(enabled: true);

        load.Should().Be(new LibraryLoad(null));
    }

    [TestMethod]
    public async Task A_damaged_state_file_only_means_checking_again()
    {
        File.WriteAllText(Path.Combine(_folder, LibraryUpdates.StateName), "{not json");
        _server.File = Signed(11);

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
    }

    [TestMethod]
    public async Task A_cache_that_cannot_be_written_fails_the_check_without_throwing()
    {
        var blocked = Path.Combine(_folder, "a-file");
        File.WriteAllText(blocked, "");
        _server.File = Signed(11);

        var check = await new LibraryUpdates(blocked, _server, _clock, [SignedLibrary.PublicKey(_key)], BuiltIn).CheckInBackground(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Failed);
        check.Note.Should().StartWith("Couldn't check for a library update: ");
    }
}
