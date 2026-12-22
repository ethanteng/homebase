using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using MailKit;
using MailStore = Homebase.Core.Mail.MailStore;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests.Mail;

/// <summary>
/// Keeping a copy current once it's made: arrivals pushed by IDLE or found by asking, flags read again with CONDSTORE
/// or without it, deletions learned by comparing UIDs (an expunge and an arrival together included), a folder numbered
/// afresh read again, and deleted mail following the provider into Uncloud's own Trash for 30 days.
/// </summary>
public sealed class MailCurrentTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();
    private readonly TestClock _clock = new();

    public MailCurrentTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Asking only every half a minute, so anything seen sooner was pushed, unless a test says otherwise.</summary>
    private TestHost CreateApp(TimeSpan? askEvery = null, TimeSpan? compareEvery = null, int detailsChunk = 500) => new(Path.Combine(_temporary, "Config"),
        mail: new MailOptions
        {
            PinnedCertificates = [_server.Fingerprint],
            AskEvery = askEvery ?? TimeSpan.FromSeconds(30),
            CompareEvery = compareEvery ?? TimeSpan.FromMinutes(30),
            RetryAfter = TimeSpan.FromMilliseconds(200),
            Timeout = TimeSpan.FromSeconds(10),
            DetailsChunk = detailsChunk,
            Clock = _clock,
        });

    private async Task<(string Id, string Root)> ConnectAsync(TestHost app)
    {
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
        var response = await client.PostAsJsonAsync("/api/mail/accounts", new
        {
            address = _server.Address,
            password = _server.Password,
            provider = "custom",
            imap = new { host = "127.0.0.1", port = _server.ImapPort, security = "starttls" },
            smtp = new { host = "127.0.0.1", port = _server.SmtpPort, security = "starttls" },
        });
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await MailCopyTests.PassesAsync(app, id, 1);
        return (id, root);
    }

    /// <summary>Makes sure a whole pass has started and finished since now, whatever was already under way.</summary>
    private static async Task LookAsync(TestHost app, string id)
    {
        var engine = app.Services.GetRequiredService<MailEngine>();
        var passes = engine.Status(id)!.Passes;
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 1);
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 2);
    }

    private static (long Id, string File, bool Downloaded, MessageFlags Flags, DateTimeOffset? DeletedAt)? Find(string root, string id,
        string messageId)
    {
        using var index = new MailStore(root).OpenIndex();
        return index.Find(id, messageId);
    }

    private static Task Until(Func<bool> condition, string otherwise) => MailCopyTests.Until(condition, () => otherwise);

    [Fact]
    public async Task New_mail_is_copied_as_soon_as_the_server_says_it_has_come()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Before", Monday));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);

        _server.Deliver("INBOX", TestMailServer.Message("After", Monday.AddHours(1), messageId: "after@elsewhere.test"));

        await Until(() => Find(root, id, "after@elsewhere.test") is { Downloaded: true }, "The pushed arrival wasn't copied.");
        Assert.Contains("IDLE", _server.Commands);
    }

    [Fact]
    public async Task An_expunge_and_an_arrival_told_together_are_both_seen()
    {
        for (var hour = 0; hour < 3; hour++)
            _server.Deliver("INBOX", TestMailServer.Message($"Letter {hour}", Monday.AddHours(hour), messageId: $"letter-{hour}@elsewhere.test"));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);

        // The count stays at three: only following UIDs shows that one went and another came.
        _server.ExpungeAndDeliver("INBOX", 2, TestMailServer.Message("Newcomer", Monday.AddHours(5), messageId: "newcomer@elsewhere.test"));

        await Until(() => Find(root, id, "newcomer@elsewhere.test") is { Downloaded: true }
                          && Find(root, id, "letter-1@elsewhere.test") is { DeletedAt: not null },
            "The arrival and the removal weren't both seen.");
        Assert.Contains(_server.Commands, command => command.StartsWith("UID FETCH 4:* ", StringComparison.Ordinal));
        using var index = new MailStore(root).OpenIndex();
        Assert.Equal((3, 1), (index.Counts(id).Messages, index.Counts(id).Deleted));
        Assert.Equal(_clock.Now, Find(root, id, "letter-1@elsewhere.test")!.Value.DeletedAt);
    }

    [Fact]
    public async Task A_server_without_IDLE_is_asked_every_so_often()
    {
        _server.Idle = false;
        await using var app = CreateApp(askEvery: TimeSpan.FromMilliseconds(200));
        var (id, root) = await ConnectAsync(app);

        _server.Deliver("INBOX", TestMailServer.Message("Asked for", Monday, messageId: "asked@elsewhere.test"));

        await Until(() => Find(root, id, "asked@elsewhere.test") is { Downloaded: true }, "The arrival wasn't found by asking.");
        Assert.DoesNotContain("IDLE", _server.Commands);
    }

    [Fact]
    public async Task Flags_that_change_are_read_again_with_CONDSTORE()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Flag me", Monday, messageId: "flag@elsewhere.test"));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);
        Assert.Equal(MessageFlags.None, Find(root, id, "flag@elsewhere.test")!.Value.Flags);

        _server.SetFlags("INBOX", 1, "\\Seen", "\\Flagged");

        await Until(() => Find(root, id, "flag@elsewhere.test")?.Flags == (MessageFlags.Seen | MessageFlags.Flagged),
            "The changed flags weren't read.");
        Assert.Contains(_server.Commands, command => command.Contains("CHANGEDSINCE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_CONDSTORE_flags_are_read_again_as_often_as_UIDs_are_compared()
    {
        _server.CondStore = false;
        _server.Deliver("INBOX", TestMailServer.Message("Flag me", Monday, messageId: "flag@elsewhere.test"));
        await using var app = CreateApp(compareEvery: TimeSpan.Zero);
        var (id, root) = await ConnectAsync(app);

        _server.SetFlags("INBOX", 1, "\\Seen");
        await LookAsync(app, id);

        Assert.Equal(MessageFlags.Seen, Find(root, id, "flag@elsewhere.test")!.Value.Flags);
        Assert.DoesNotContain(_server.Commands, command => command.Contains("CHANGEDSINCE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_flag_change_during_a_UID_comparison_is_still_read_afterwards()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Flag me", Monday, messageId: "later@elsewhere.test"));
        await using var app = CreateApp(askEvery: TimeSpan.FromMilliseconds(200), compareEvery: TimeSpan.Zero);
        var (id, root) = await ConnectAsync(app);

        // The comparison's own reply carries a newer mod-sequence than the flags it was asked for.
        _server.ChangeDuringSearch = ("INBOX", 1, ["\\Flagged"]);

        await Until(() => Find(root, id, "later@elsewhere.test")?.Flags == MessageFlags.Flagged,
            "The flag change that arrived during the UID comparison was never read.");
    }

    [Fact]
    public async Task Without_CONDSTORE_flags_are_read_again_even_while_changing_counts_bring_comparisons_on()
    {
        _server.CondStore = false;
        for (var hour = 0; hour < 4; hour++)
            _server.Deliver("INBOX", TestMailServer.Message($"Letter {hour}", Monday.AddHours(hour), messageId: $"letter-{hour}@elsewhere.test"));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);

        // Somebody reads one message, and messages keep going more often than UIDs would be compared by the clock.
        _server.SetFlags("INBOX", 4, "\\Seen");
        for (var expunged = 1u; expunged <= 3; expunged++)
        {
            _clock.Now += TimeSpan.FromMinutes(20);
            _server.Expunge("INBOX", expunged);
            await LookAsync(app, id);
        }

        Assert.Equal(MessageFlags.Seen, Find(root, id, "letter-3@elsewhere.test")!.Value.Flags);
    }

    [Fact]
    public async Task Gmail_labels_that_change_are_read_again()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("A receipt", Monday, messageId: "receipt@elsewhere.test"),
            gmailId: 500, labels: ["\\Inbox"]);
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);

        _server.SetLabels("[Gmail]/All Mail", 1, "Receipts");

        await Until(() =>
        {
            using var index = new MailStore(root).OpenIndex();
            return index.Labels(Find(root, id, "receipt@elsewhere.test")!.Value.Id).SequenceEqual(["Receipts"]);
        }, "The new label wasn't read.");
    }

    [Fact]
    public async Task A_folder_numbered_afresh_is_read_again_without_losing_or_downloading_anything()
    {
        _server.Deliver("INBOX", TestMailServer.Message("One", Monday, messageId: "one@elsewhere.test"));
        _server.Deliver("INBOX", TestMailServer.Message("Two", Monday.AddHours(1), messageId: "two@elsewhere.test"));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);
        var served = _server.BodyBytesServed;
        var before = Find(root, id, "one@elsewhere.test")!.Value;

        _server.Renumber("INBOX");
        await LookAsync(app, id);

        using var index = new MailStore(root).OpenIndex();
        Assert.Equal((2, 2, 0), (index.Counts(id).Messages, index.Counts(id).Downloaded, index.Counts(id).Deleted));
        Assert.Equal(before.File, Find(root, id, "one@elsewhere.test")!.Value.File);
        Assert.Equal(served, _server.BodyBytesServed);
        var folder = _server.AddFolder("Unused");
        Assert.Equal(folder.UidValidity - 1, index.Folder(id, "INBOX")!.UidValidity);
    }

    [Fact]
    public async Task Mail_moved_to_the_providers_Trash_goes_into_Uncloud_Trash_and_comes_back_when_put_back()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Regrettable", Monday, messageId: "regret@elsewhere.test"));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);
        var file = new MailStore(root).FileOf(id, Find(root, id, "regret@elsewhere.test")!.Value.File);
        var served = _server.BodyBytesServed;

        var trashed = _server.Move("INBOX", 1, "Trash");
        await Until(() => Find(root, id, "regret@elsewhere.test") is { DeletedAt: not null }, "It didn't go into Uncloud's Trash.");
        Assert.True(File.Exists(file));

        _server.Move("Trash", trashed, "INBOX");
        await Until(() => Find(root, id, "regret@elsewhere.test") is { DeletedAt: null }, "It didn't come back out of Trash.");
        Assert.True(File.Exists(file));
        Assert.Equal(served, _server.BodyBytesServed);
    }

    [Fact]
    public async Task Mail_put_back_out_of_Trash_is_noticed_at_the_next_look()
    {
        // As on Proton, whose All Mail holds Trash too: a message in Trash is still in All Mail, and putting it back
        // only takes it out of Trash. Trash also holds a message the copy never followed, so its count isn't the copy's.
        _server.AddFolder("All Mail", "\\All");
        _server.AddFolder("Trash", "\\Trash");
        var regret = TestMailServer.Message("Regrettable", Monday, messageId: "regret@elsewhere.test");
        _server.Deliver("All Mail", regret);
        _server.Deliver("Trash", TestMailServer.Message("Long gone", Monday.AddDays(-9)));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);

        var trashed = _server.Deliver("Trash", regret);
        await LookAsync(app, id);
        Assert.NotNull(Find(root, id, "regret@elsewhere.test")!.Value.DeletedAt);

        _server.Expunge("Trash", trashed);
        await LookAsync(app, id);
        Assert.Null(Find(root, id, "regret@elsewhere.test")!.Value.DeletedAt);
    }

    [Theory]
    [InlineData(3, false, false)] // More arrivals than a details request can hold.
    [InlineData(1, true, false)]  // Restart before the next look.
    [InlineData(1, false, true)]  // The next look fails while fetching the deferred UID.
    public async Task Trash_that_arrives_after_All_Mail_is_read_is_rechecked_even_across_retries(int count, bool restart, bool fail)
    {
        _server.Idle = false;
        _server.AddFolder("All Mail", "\\All");
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver(TestMailServer.Message("Already deleted", Monday), "Trash", "All Mail");
        await using var app = CreateApp(detailsChunk: 2);
        var (id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        var passes = engine.Status(id)!.Passes;
        var came = 0;
        _server.Opening = name =>
        {
            if (name != "Trash" || Interlocked.Exchange(ref came, 1) != 0) return;
            for (var n = 0; n < count; n++)
                _server.Deliver(TestMailServer.Message($"Deleted {n}", Monday, messageId: $"deleted-{n}@elsewhere.test"), "Trash", "All Mail");
        };
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 1);
        Assert.Equal(1, came);
        Assert.Null(Find(root, id, "deleted-0@elsewhere.test"));
        _server.Opening = null;

        // A genuinely live message seen in the next look must still be downloaded.
        _server.Deliver("All Mail", TestMailServer.Message("Live", Monday, messageId: "live@elsewhere.test"));
        var refused = 0;
        if (fail)
            _server.RefuseDetails = (folder, set) => folder == "Trash" && !set.Contains('*') && Interlocked.Exchange(ref refused, 1) == 0;
        if (restart)
        {
            await engine.RestartAllAsync();
            await MailCopyTests.PassesAsync(app, id, 1);
        }
        else
        {
            passes = engine.Status(id)!.Passes;
            engine.Poke(id);
            await MailCopyTests.PassesAsync(app, id, passes + 1);
        }

        if (fail)
        {
            Assert.Equal(1, refused);
            Assert.Equal(1, engine.Status(id)!.Failures);
        }
        for (var n = 0; n < count; n++)
            Assert.True(Find(root, id, $"deleted-{n}@elsewhere.test") is { DeletedAt: not null, Downloaded: false },
                $"Trash message {n} was treated as live mail.");
        Assert.True(Find(root, id, "live@elsewhere.test") is { DeletedAt: null, Downloaded: true });
    }

    [Fact]
    public async Task Gmail_mail_deleted_leaves_All_Mail_and_comes_back_when_restored()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Regrettable", Monday, messageId: "regret@elsewhere.test"), gmailId: 700);
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);
        var served = _server.BodyBytesServed;

        var trashed = _server.Move("[Gmail]/All Mail", 1, "[Gmail]/Trash");
        await Until(() => Find(root, id, "regret@elsewhere.test") is { DeletedAt: not null }, "It didn't go into Uncloud's Trash.");

        _server.Move("[Gmail]/Trash", trashed, "[Gmail]/All Mail");
        await Until(() => Find(root, id, "regret@elsewhere.test") is { DeletedAt: null }, "It didn't come back out of Trash.");
        Assert.Equal(served, _server.BodyBytesServed);
        Assert.DoesNotContain(_server.Commands, command => command.Contains("EXAMINE \"[Gmail]/Trash\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task After_30_days_in_Trash_a_message_and_its_file_are_gone_for_good()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Old news", Monday, messageId: "old@elsewhere.test", body: "stale bread"));
        _server.Deliver("INBOX", TestMailServer.Message("Keeper", Monday, messageId: "keeper@elsewhere.test"));
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);
        var file = new MailStore(root).FileOf(id, Find(root, id, "old@elsewhere.test")!.Value.File);

        _server.Expunge("INBOX", 1);
        await Until(() => Find(root, id, "old@elsewhere.test") is { DeletedAt: not null }, "It didn't go into Uncloud's Trash.");

        _clock.Now += TimeSpan.FromDays(29);
        await LookAsync(app, id);
        Assert.True(File.Exists(file));

        _clock.Now += TimeSpan.FromDays(2);
        await LookAsync(app, id);
        Assert.False(File.Exists(file));
        Assert.Null(Find(root, id, "old@elsewhere.test"));
        using var index = new MailStore(root).OpenIndex();
        Assert.Empty(index.Search("stale"));
        Assert.Equal((1, 0), (index.Counts(id).Messages, index.Counts(id).Deleted));
    }

    [Fact]
    public async Task Gmail_spam_somebody_deleted_into_Trash_keeps_its_30_days()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/Spam", TestMailServer.Message("Win a prize", Monday, messageId: "prize@elsewhere.test"), gmailId: 901);
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);
        var file = new MailStore(root).FileOf(id, Find(root, id, "prize@elsewhere.test")!.Value.File);

        _server.Move("[Gmail]/Spam", 1, "[Gmail]/Trash");
        await Until(() => Find(root, id, "prize@elsewhere.test") is { DeletedAt: not null }, "The deleted spam wasn't noticed.");
        var deletedAt = Find(root, id, "prize@elsewhere.test")!.Value.DeletedAt;

        // Gmail's Trash isn't read, but asked: it's there, so it was deleted, not cleared, and keeps its 30 days.
        await LookAsync(app, id);
        await LookAsync(app, id);
        Assert.Equal(deletedAt, Find(root, id, "prize@elsewhere.test")?.DeletedAt);
        Assert.True(File.Exists(file));
        Assert.Contains(_server.Commands, command => command.Contains("X-GM-MSGID 901", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Spam_the_provider_clears_by_itself_goes_at_once()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.Deliver("[Gmail]/Spam", TestMailServer.Message("Win a prize", Monday, messageId: "prize@elsewhere.test"), gmailId: 900);
        await using var app = CreateApp();
        var (id, root) = await ConnectAsync(app);
        var file = new MailStore(root).FileOf(id, Find(root, id, "prize@elsewhere.test")!.Value.File);
        Assert.True(File.Exists(file));

        _server.Expunge("[Gmail]/Spam", 1);
        // Seen as gone, or already gone for good if two looks came quickly.
        await Until(() => Find(root, id, "prize@elsewhere.test") is null or { DeletedAt: not null }, "Cleared spam wasn't noticed.");

        // At the next look, not at this one: it might only have been moved out of Junk while folders were being read.
        await LookAsync(app, id);
        Assert.Null(Find(root, id, "prize@elsewhere.test"));
        Assert.False(File.Exists(file));
    }
}
