using System.Security.Cryptography;
using HermitCrab.Engine.Library;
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
    internal sealed class Server : IIndexDownloader
    {
        public byte[]? File { get; set; }

        public string ETag { get; set; } = "\"one\"";

        public Uri From { get; set; } = LibraryUpdates.Address;

        public bool Offline { get; set; }

        public List<string?> SentETags { get; } = [];

        /// <summary>How far the last body was read.</summary>
        public long Read { get; private set; }

        /// <summary>Answer 304 whatever was sent.</summary>
        public bool AlwaysNotModified { get; set; }

        /// <summary>Serve this stream as the body instead of <see cref="File"/>: one that stalls, say.</summary>
        public Func<Stream>? Body { get; set; }

        /// <summary>Throw this from reading the body, as a damaged gzip stream does.</summary>
        public Exception? ReadThrows { get; set; }

        public async Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default)
        {
            url.Should().Be(LibraryUpdates.Address);
            SentETags.Add(etag);
            if (Offline || File is null)
            {
                return new IndexFetch(IndexFetchStatus.Failed, Problem: Offline ? "couldn't find github.com: offline" : "github.com answered 404 Not Found.");
            }

            if (etag == ETag || AlwaysNotModified)
            {
                return new IndexFetch(IndexFetchStatus.NotModified, etag);
            }

            if (ReadThrows is { } thrown)
            {
                throw thrown;
            }

            if (Body is { } stalled)
            {
                await read(stalled(), ct);
            }

            var body = new MemoryStream(File);
            await read(body, ct);
            Read = body.Position;
            return new IndexFetch(IndexFetchStatus.Downloaded, ETag) { From = From };
        }
    }

    private LibraryUpdates Updates(IReadOnlyList<string>? keys = null, TimeSpan? deadline = null) =>
        new(_folder, _server, _clock, keys ?? [SignedLibrary.PublicKey(_key)], BuiltIn) { Deadline = deadline ?? LibraryUpdates.DefaultDeadline };

    private string StatePath => Path.Combine(_folder, LibraryUpdates.StateName);

    /// <summary>A body that sends a few bytes, then nothing, ever.</summary>
    private sealed class StalledBody : Stream
    {
        private bool _sent;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span[0] = (byte)'h';
                return 1;
            }

            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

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
        Directory.GetFiles(_folder).Select(Path.GetFileName).Should().BeEquivalentTo([LibraryUpdates.CopyName, LibraryUpdates.StateName, LibraryUpdates.LockName], "no temp file is left");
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
        _server.Read.Should().BeGreaterThan(SignedLibrary.MaxSize).And.BeLessThan(body.Length, "it stops soon after the cap");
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

    // --- The highest serial accepted, remembered apart from the copy ---

    /// <summary>The copy lost (deleted, or damaged and removed): an older signed file served again is still refused,
    /// because the state remembers the highest serial accepted.</summary>
    [TestMethod]
    public async Task With_the_copy_gone_an_older_signed_file_is_still_refused()
    {
        await SavedCopy(12);
        File.Delete(CopyPath);
        _clock.Now += TimeSpan.FromDays(1);
        _server.File = Signed(11);
        _server.ETag = "\"older\"";

        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Refused);
        check.Note.Should().Contain("its serial, 11, isn't higher than 12");
        File.Exists(CopyPath).Should().BeFalse();
    }

    /// <summary>The copy lost, the very file accepted before can come back, but not another with its serial.</summary>
    [TestMethod]
    public async Task With_the_copy_gone_only_the_same_file_may_come_back_at_the_same_serial()
    {
        var accepted = await SavedCopy(12);
        File.Delete(CopyPath);
        _clock.Now += TimeSpan.FromDays(1);
        _server.File = SignedLibrary.Sign(_key, LibraryJson(12, rest: "\"entries\":[\"other\"]"));
        _server.ETag = "\"other\"";

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Refused);

        _clock.Now += TimeSpan.FromDays(1);
        _server.File = accepted;
        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        File.ReadAllBytes(CopyPath).Should().Equal(accepted);
    }

    /// <summary>A key taken out of the list takes the serial it signed with it: an enormous serial signed with a
    /// leaked key doesn't hold good libraries off once a release has dropped that key.</summary>
    [TestMethod]
    public async Task A_serial_signed_by_a_key_no_longer_trusted_is_forgotten()
    {
        await SavedCopy(1_000_000);
        using var replacement = NewKey();
        _clock.Now += TimeSpan.FromDays(1);
        _server.File = Signed(11, replacement);
        _server.ETag = "\"replacement\"";

        (await Updates(keys: [SignedLibrary.PublicKey(_key), SignedLibrary.PublicKey(replacement)]).CheckAsync(enabled: true))
            .Outcome.Should().Be(LibraryUpdateOutcome.Refused, "while the old key is trusted, its serial stands");
        _clock.Now += TimeSpan.FromDays(1);
        var updates = Updates(keys: [SignedLibrary.PublicKey(replacement)]);

        (await updates.CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        updates.Load(enabled: true).Newer!.Serial.Should().Be(11);
    }

    /// <summary>Another program puts back an older signed copy: it's no longer than the highest accepted, so loading
    /// sets it aside.</summary>
    [TestMethod]
    public async Task A_copy_older_than_the_highest_accepted_is_set_aside_at_load()
    {
        var older = Signed(11);
        await SavedCopy(12);
        File.WriteAllBytes(CopyPath, older);

        var load = Updates().Load(enabled: true);

        load.Newer.Should().BeNull();
        load.Note.Should().EndWith("it's library 11, older than library 12, which HermitCrab accepted before.");
    }

    // --- One check at a time ---

    [TestMethod]
    public async Task While_another_HermitCrab_holds_the_lock_the_check_is_not_due()
    {
        _server.File = Signed(11);
        using (new FileStream(Path.Combine(_folder, LibraryUpdates.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.NotDue);
            _server.SentETags.Should().BeEmpty();
        }

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Saved, "the lock is free again");
    }

    /// <summary>Two checks at once, as two HermitCrabs starting together: the second finds the first holding the lock.</summary>
    [TestMethod]
    public async Task Two_checks_at_once_download_once()
    {
        _server.File = Signed(11);
        var release = new TaskCompletionSource();
        var gate = new GatedServer(_server, release.Task);
        var first = new LibraryUpdates(_folder, gate, _clock, [SignedLibrary.PublicKey(_key)], BuiltIn).CheckAsync(enabled: true);
        await gate.Started;

        // Bounded: a second check that took the lock too would wait on the gate for ever.
        var second = await new LibraryUpdates(_folder, gate, _clock, [SignedLibrary.PublicKey(_key)], BuiltIn).CheckAsync(enabled: true)
            .WaitAsync(TimeSpan.FromSeconds(10));
        release.SetResult();

        second.Outcome.Should().Be(LibraryUpdateOutcome.NotDue);
        (await first).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        _server.SentETags.Should().HaveCount(1);
    }

    internal sealed class GatedServer(IIndexDownloader inner, Task release) : IIndexDownloader
    {
        private readonly TaskCompletionSource _started = new();

        public Task Started => _started.Task;

        public async Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default)
        {
            _started.TrySetResult();
            await release.WaitAsync(ct);
            return await inner.GetAsync(url, etag, read, ct);
        }
    }

    // --- Checking at once for a missing recipe ---

    /// <summary>The ask is written before the download, so a check that hangs till its deadline doesn't hold every run
    /// up for it again within the hour.</summary>
    [TestMethod]
    public async Task A_missing_recipe_asked_about_in_a_check_that_hung_is_not_asked_again_within_the_hour()
    {
        _server.File = Signed(11);
        _server.Body = () => new StalledBody();
        LibraryRef[] missing = [new("app", 1)];

        var hung = await Updates().CheckForAsync(enabled: true, missing, TimeSpan.FromMilliseconds(200)).WaitAsync(TimeSpan.FromSeconds(10));
        hung.Outcome.Should().Be(LibraryUpdateOutcome.Failed);

        _server.Body = null;
        _clock.Now += TimeSpan.FromMinutes(59);
        (await Updates().CheckForAsync(enabled: true, missing, TimeSpan.FromSeconds(10))).Outcome.Should().Be(LibraryUpdateOutcome.NotDue);
        _clock.Now += TimeSpan.FromMinutes(2);
        (await Updates().CheckForAsync(enabled: true, missing, TimeSpan.FromSeconds(10))).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
    }

    [TestMethod]
    public async Task The_state_remembers_only_the_latest_asks()
    {
        _server.File = Signed(11);
        LibraryRef[] many = [.. Enumerable.Range(1, LibraryUpdates.MaxAsked + 8).Select(v => new LibraryRef("app", v))];

        await Updates().CheckForAsync(enabled: true, many, TimeSpan.FromSeconds(10));

        using var state = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(StatePath));
        state.RootElement.GetProperty("asked").EnumerateObject().Should().HaveCount(LibraryUpdates.MaxAsked);
        new FileInfo(StatePath).Length.Should().BeLessThan(LibraryUpdates.MaxStateSize);
    }

    // --- The deadline, and what can't escape ---

    [TestMethod]
    public async Task A_body_that_stalls_fails_at_the_deadline_and_changes_nothing()
    {
        var copy = await SavedCopy(11);
        _clock.Now += TimeSpan.FromDays(1);
        _server.ETag = "\"stalls\"";
        _server.Body = () => new StalledBody();

        var check = await Updates(deadline: TimeSpan.FromMilliseconds(200)).CheckAsync(enabled: true).WaitAsync(TimeSpan.FromSeconds(10));

        check.Should().Be(new LibraryUpdate(LibraryUpdateOutcome.Failed, "Couldn't check for a library update: it didn't finish within 0.2 seconds"));
        File.ReadAllBytes(CopyPath).Should().Equal(copy);
    }

    [TestMethod]
    public async Task The_callers_own_cancellation_comes_through()
    {
        _server.Body = () => new StalledBody();
        _server.File = Signed(11);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var check = () => Updates().CheckAsync(enabled: true, cancel.Token);

        await check.Should().ThrowAsync<OperationCanceledException>();
    }

    [TestMethod]
    public async Task A_damaged_gzip_body_is_a_failed_check()
    {
        _server.File = Signed(11);
        _server.ReadThrows = new InvalidDataException("The archive entry was compressed using an unsupported compression method.");

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Failed);
        (await Updates().CheckInBackground(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Failed);
    }

    [TestMethod]
    public async Task The_background_check_never_faults_whatever_is_thrown()
    {
        _server.File = Signed(11);
        _server.ReadThrows = new InvalidOperationException("something nobody foresaw");

        var check = await Updates().CheckInBackground(enabled: true);

        check.Should().Be(new LibraryUpdate(LibraryUpdateOutcome.Failed, "Couldn't check for a library update: InvalidOperationException: something nobody foresaw"));
    }

    // --- The ETag, the state file, and an unreadable copy ---

    /// <summary>Another program swaps the copy for another signed file: the ETag saved with the old copy isn't sent.</summary>
    [TestMethod]
    public async Task The_ETag_is_sent_only_beside_the_copy_it_was_saved_with()
    {
        await SavedCopy(11);
        File.WriteAllBytes(CopyPath, SignedLibrary.Sign(_key, LibraryJson(11, rest: "\"entries\":[2]")));
        _clock.Now += TimeSpan.FromDays(1);

        await Updates().CheckAsync(enabled: true);

        _server.SentETags.Should().Equal(null, null);
    }

    [TestMethod]
    public async Task A_304_to_a_request_without_an_ETag_is_a_failed_check()
    {
        _server.File = Signed(11);
        _server.AlwaysNotModified = true;

        var check = await Updates().CheckAsync(enabled: true);

        check.Outcome.Should().Be(LibraryUpdateOutcome.Failed);
        check.Note.Should().Be("Couldn't check for a library update: github.com said nothing had changed, though HermitCrab didn't say what it had");
    }

    [TestMethod]
    public async Task A_state_file_over_the_cap_counts_as_no_state()
    {
        await SavedCopy(11);
        var state = File.ReadAllText(StatePath);
        state.Should().StartWith("{");
        File.WriteAllText(StatePath, $"{{\"pad\":\"{new string('x', 9000)}\",{state[1..]}");
        _clock.Now += TimeSpan.FromMinutes(5);

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().NotBe(LibraryUpdateOutcome.NotDue, "with no state, a check is due");
        _server.SentETags.Should().Equal(null, null);
    }

    [TestMethod]
    public async Task An_unreadable_copy_counts_as_damaged()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Made unreadable with Unix permissions.");
            return;
        }

        await SavedCopy(11);
        File.SetUnixFileMode(CopyPath, UnixFileMode.None);
        Updates().Load(enabled: true).Note.Should().StartWith("The library update downloaded earlier was set aside").And.Contain("it couldn't be read");
        _clock.Now += TimeSpan.FromMinutes(5);

        (await Updates().CheckAsync(enabled: true)).Outcome.Should().Be(LibraryUpdateOutcome.Saved, "it's due at once, removed and downloaded again");
        Updates().Load(enabled: true).Newer!.Serial.Should().Be(11);
    }
}
