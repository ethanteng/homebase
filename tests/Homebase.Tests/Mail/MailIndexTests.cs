using Homebase.Core;
using Homebase.Core.Mail;
using MailKit;
using Microsoft.Data.Sqlite;

namespace Homebase.Tests.Mail;

/// <summary>The index's own rules for deleted mail, for messages seen again, and for conversations, without a server.</summary>
public sealed class MailIndexTests : IDisposable
{
    private const string Account = "0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Directory.CreateTempSubdirectory("homebase-mail-index-").FullName;
    private readonly MailIndex _index;

    public MailIndexTests()
    {
        _index = new Homebase.Core.Mail.MailStore(_root).OpenIndex();
        _index.SetFolders(Account, [("INBOX", MailRoles.Inbox), ("Junk", MailRoles.Junk), ("Trash", MailRoles.Trash)]);
    }

    public void Dispose()
    {
        _index.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static MessageDetails Details(uint uid, string? messageId, string subject = "Hello") =>
        new(uid, messageId, null, null, null, subject, "friend@elsewhere.test", "someone@example.test", Now, Now, 100,
            MessageFlags.None, null, null);

    private DateTimeOffset? DeletedAt(string messageId) => _index.Find(Account, messageId)?.DeletedAt;

    [Fact]
    public void A_message_sent_as_an_alias_is_judged_from_its_copy_in_Sent()
    {
        _index.SetFolders(Account, [
            ("INBOX", MailRoles.Inbox), ("Junk", MailRoles.Junk), ("Trash", MailRoles.Trash),
            ("Sent", MailRoles.Sent), ("All Mail", MailRoles.All),
        ]);
        _index.SentAs(Account, "out@example.test", "shop@alias.test", Now);

        // Back through a list, from the list, and read before Sent: not the copy the provider sent.
        _index.Record(Account, "INBOX", 1, Details(1, "out@example.test") with { Sender = "list@lists.test" });
        Assert.Empty(_index.SentAsSeen(Account, Now, TimeSpan.FromDays(7)));

        // Sent says who it really went from, which the row already kept as the list's address.
        _index.Record(Account, "Sent", 1, Details(1, "out@example.test") with { Sender = "Shop <shop@alias.test>" });
        Assert.Equal([("shop@alias.test", "Shop <shop@alias.test>")], _index.SentAsSeen(Account, Now, TimeSpan.FromDays(7)));

        // On Gmail that copy is All Mail labelled \Sent. One only in the inbox isn't it.
        _index.SentAs(Account, "gmail@example.test", "shop@alias.test", Now);
        _index.Record(Account, "All Mail", 1, Details(2, "gmail@example.test") with { GmailId = 9, Sender = "list@lists.test", Labels = ["\\Inbox"] });
        Assert.Empty(_index.SentAsSeen(Account, Now, TimeSpan.FromDays(7)));
        _index.Record(Account, "All Mail", 1, Details(3, "gmail@example.test") with { GmailId = 9, Sender = "ada@gmail.com", Labels = ["\\Sent"] });
        Assert.Equal([("shop@alias.test", "ada@gmail.com")], _index.SentAsSeen(Account, Now, TimeSpan.FromDays(7)));

        // Named before it was sent and then not sent after all, there's nothing to judge, whatever turns up.
        _index.SentAs(Account, "unsent@example.test", "shop@alias.test", Now);
        _index.NotSentAs(Account, "unsent@example.test");
        _index.Record(Account, "Sent", 1, Details(4, "unsent@example.test") with { Sender = "someone@example.test" });
        Assert.Empty(_index.SentAsSeen(Account, Now, TimeSpan.FromDays(7)));
    }

    [Fact]
    public void A_message_sent_to_check_an_alias_is_never_kept_and_is_taken_out_if_it_was()
    {
        // Named before it's sent: arriving afterwards, wherever it's read, it isn't recorded.
        _index.Discard(Account, "check@example.test", Now, TimeSpan.FromDays(30));
        Assert.Equal(0, _index.Record(Account, "INBOX", 1, Details(1, "check@example.test")));
        Assert.Null(_index.Find(Account, "check@example.test"));

        // Already in, it goes, its file first.
        _index.Record(Account, "INBOX", 1, Details(2, "early@example.test"));
        var deleted = new List<string>();
        _index.Discard(Account, "early@example.test", Now, TimeSpan.FromDays(30), deleted.Add);
        Assert.Null(_index.Find(Account, "early@example.test"));
        Assert.Single(deleted);

        // Named for as long as it's asked, then forgotten.
        _index.Discard(Account, "later@example.test", Now.AddDays(31), TimeSpan.FromDays(30));
        Assert.NotEqual(0, _index.Record(Account, "INBOX", 1, Details(3, "check@example.test")));
        Assert.Equal(0, _index.Record(Account, "INBOX", 1, Details(4, "later@example.test")));
        // Another account's message with the same Message-ID is its own.
        Assert.NotEqual(0, _index.Record("fedcba9876543210fedcba9876543210", "INBOX", 1, Details(1, "later@example.test")));
    }

    [Fact]
    public void Spam_gone_from_Junk_waits_one_look_before_it_goes_for_good()
    {
        _index.Record(Account, "Junk", 1, Details(1, "spam@elsewhere.test"));
        _index.RemovePlaces(Account, "Junk", MailRoles.Junk, [1u]);

        Assert.Empty(_index.Settle(Account, Now));
        Assert.Equal(Now, DeletedAt("spam@elsewhere.test"));

        Assert.Single(_index.Settle(Account, Now.AddMinutes(2)));
        Assert.Null(_index.Find(Account, "spam@elsewhere.test"));
    }

    [Fact]
    public void A_message_still_in_another_folder_is_not_taken_for_cleared_spam_later()
    {
        _index.Record(Account, "Junk", 1, Details(1, "both@elsewhere.test"));
        _index.Record(Account, "INBOX", 1, Details(2, "both@elsewhere.test"));
        _index.RemovePlaces(Account, "Junk", MailRoles.Junk, [1u]);
        _index.Settle(Account, Now);

        // The inbox is numbered afresh and this row isn't matched again: it left the inbox, not Junk.
        _index.ForgetPlaces(Account, "INBOX");
        Assert.Empty(_index.Settle(Account, Now.AddMinutes(2)));
        Assert.Empty(_index.Settle(Account, Now.AddMinutes(4)));
        Assert.Equal(Now.AddMinutes(2), DeletedAt("both@elsewhere.test"));
    }

    [Fact]
    public void Spam_moved_out_of_Junk_while_folders_were_being_read_isnt_lost()
    {
        // The inbox was read before the move, and Junk after it: for one look, the message is nowhere.
        _index.Record(Account, "Junk", 1, Details(1, "wanted@elsewhere.test"));
        _index.RemovePlaces(Account, "Junk", MailRoles.Junk, [1u]);
        Assert.Empty(_index.Settle(Account, Now));

        // The next look finds it in the inbox.
        _index.Record(Account, "INBOX", 1, Details(7, "wanted@elsewhere.test"));
        Assert.Empty(_index.Settle(Account, Now.AddMinutes(2)));
        Assert.Null(DeletedAt("wanted@elsewhere.test"));

        // Gone from the inbox later, it went from there, not from Junk: into Trash for 30 days.
        _index.RemovePlaces(Account, "INBOX", MailRoles.Inbox, [7u]);
        Assert.Empty(_index.Settle(Account, Now.AddMinutes(4)));
        Assert.Empty(_index.Settle(Account, Now.AddMinutes(6)));
        Assert.Equal(Now.AddMinutes(4), DeletedAt("wanted@elsewhere.test"));
    }

    [Fact]
    public void Spam_the_person_deleted_into_Trash_is_kept_for_30_days()
    {
        _index.Record(Account, "Junk", 1, Details(1, "spam@elsewhere.test"));
        _index.RemovePlaces(Account, "Junk", MailRoles.Junk, [1u]);
        _index.Record(Account, "Trash", 1, Details(3, "spam@elsewhere.test"), linkOnly: true);

        Assert.Empty(_index.Settle(Account, Now));
        Assert.Empty(_index.Settle(Account, Now.AddDays(1)));
        Assert.Equal(Now, DeletedAt("spam@elsewhere.test"));
        // Expired by the engine as everything in Trash since before 30 days ago.
        Assert.Empty(_index.Expire(Account, Now.AddDays(29) - TimeSpan.FromDays(30)));
        Assert.Single(_index.Expire(Account, Now.AddDays(31) - TimeSpan.FromDays(30)));
    }

    [Fact]
    public void Where_All_Mail_holds_Trash_too_a_message_in_Trash_is_deleted()
    {
        // Proton's All Mail holds Trash as well, so a message moved to Trash is still in All Mail.
        _index.SetFolders(Account, [("INBOX", MailRoles.Inbox), ("All Mail", MailRoles.All), ("Trash", MailRoles.Trash)]);
        _index.Record(Account, "All Mail", 1, Details(1, "regret@elsewhere.test"));
        _index.Record(Account, "INBOX", 1, Details(4, "regret@elsewhere.test"));
        _index.Settle(Account, Now);
        Assert.Null(DeletedAt("regret@elsewhere.test"));

        _index.RemovePlaces(Account, "INBOX", MailRoles.Inbox, [4u]);
        _index.Record(Account, "Trash", 1, Details(2, "regret@elsewhere.test"), linkOnly: true);
        _index.Settle(Account, Now.AddMinutes(2));
        Assert.Equal(Now.AddMinutes(2), DeletedAt("regret@elsewhere.test"));

        // Put back from Trash: All Mail alone holds it again, and it's back.
        _index.RemovePlaces(Account, "Trash", MailRoles.Trash, [2u]);
        _index.Settle(Account, Now.AddMinutes(4));
        Assert.Null(DeletedAt("regret@elsewhere.test"));
    }

    [Fact]
    public void A_message_is_forgotten_only_once_its_file_is_gone()
    {
        _index.Record(Account, "INBOX", 1, Details(1, "old@elsewhere.test"));
        _index.RemovePlaces(Account, "INBOX", MailRoles.Inbox, [1u]);
        _index.Settle(Account, Now);

        // Deleting the file fails (or the host stops) before the index lets go: the message is still there to finish.
        Assert.Throws<IOException>(() => _index.Expire(Account, Now.AddDays(1), _ => throw new IOException("Disk went away.")));
        Assert.NotNull(_index.Find(Account, "old@elsewhere.test"));

        var deleted = new List<string>();
        _index.Expire(Account, Now.AddDays(1), deleted.Add);
        Assert.Single(deleted);
        Assert.Null(_index.Find(Account, "old@elsewhere.test"));
    }

    [Fact]
    public void A_folder_that_vanishes_sends_its_messages_to_Trash_not_away()
    {
        _index.Record(Account, "Junk", 1, Details(1, "moved@elsewhere.test"));
        _index.RemovePlaces(Account, "Junk", MailRoles.Junk, [1u]);
        _index.Record(Account, "INBOX", 1, Details(5, "moved@elsewhere.test"));
        _index.Settle(Account, Now);

        // The inbox briefly missing from the folder list: the message last left the inbox, not Junk.
        _index.SetFolders(Account, [("Junk", MailRoles.Junk), ("Trash", MailRoles.Trash)]);
        Assert.Empty(_index.Settle(Account, Now.AddMinutes(2)));
        Assert.Empty(_index.Settle(Account, Now.AddMinutes(4)));
        Assert.Equal(Now.AddMinutes(2), DeletedAt("moved@elsewhere.test"));
    }

    [Fact]
    public void A_message_seen_again_at_the_same_place_keeps_what_it_says_searchable()
    {
        // No Message-ID to match it by: the place it was first seen at is what names it.
        var id = _index.Record(Account, "INBOX", 1, Details(4, null, "Recipe"));
        _index.Downloaded(id, "pineapple upside-down cake", "", 100);

        Assert.Equal(id, _index.Record(Account, "INBOX", 1, Details(4, null, "Recipe")));
        Assert.Equal([id], _index.Search("pineapple"));
        Assert.Equal((1, 1), (_index.Counts(Account).Messages, _index.Counts(Account).Downloaded));
    }

    /// <summary>A Gmail message, in a conversation of Gmail's own (its own id, unless given), answering one by its Message-ID.</summary>
    private static MessageDetails Gmail(uint uid, string messageId, string subject, string? answers = null, ulong? thread = null) =>
        Details(uid, messageId, subject) with { InReplyTo = answers, GmailId = uid, GmailThread = thread ?? uid };

    /// <summary>Takes a message off the server, as Uncloud does once it's copied and backed up.</summary>
    private void TakeOff(long id)
    {
        _index.Downloaded(id, "", "", 100);
        _index.Listed([id], Now);
        var marked = Assert.Single(_index.MarkForRemoval(Account, Now.ToUnixTimeMilliseconds(), Now.AddMinutes(1).ToUnixTimeMilliseconds(), 10));
        Assert.Equal(id, marked.Id);
        _index.TakenOff([.. marked.Places.Select(place => (id, place))]);
    }

    [Fact]
    public void A_Gmail_reply_to_what_Uncloud_took_off_Gmail_joins_its_conversation()
    {
        var plans = _index.Record(Account, "INBOX", 1, Gmail(1, "plans@elsewhere.test", "Plans"));
        TakeOff(plans);

        // Gmail has nothing left to put the reply with, so it comes in a conversation of Gmail's own.
        var reply = _index.Record(Account, "INBOX", 1, Gmail(2, "reply@example.test", "Re: Plans", answers: "<plans@elsewhere.test>"));
        Assert.Equal(_index.ConversationOf(plans), _index.ConversationOf(reply));
        // What answers the reply is in that conversation of Gmail's, and so here in the one they're in.
        var again = _index.Record(Account, "INBOX", 1, Gmail(3, "again@elsewhere.test", "Re: Plans", answers: "reply@example.test", thread: 2));
        Assert.Equal(_index.ConversationOf(plans), _index.ConversationOf(again));
    }

    [Fact]
    public void Where_Gmail_still_has_both_its_own_split_stands()
    {
        var plans = _index.Record(Account, "INBOX", 1, Gmail(1, "plans@elsewhere.test", "Plans"));
        // Gmail put it apart, as it does when a reply's subject changes.
        var aside = _index.Record(Account, "INBOX", 1, Gmail(2, "aside@example.test", "Something else", answers: "plans@elsewhere.test"));
        _index.Downloaded(aside, "", "", 100, ["plans@elsewhere.test"]);

        Assert.NotEqual(_index.ConversationOf(plans), _index.ConversationOf(aside));
    }

    [Fact]
    public void A_Gmail_message_joins_what_Uncloud_took_off_Gmail_that_its_References_name()
    {
        var plans = _index.Record(Account, "INBOX", 1, Gmail(1, "plans@elsewhere.test", "Plans"));
        TakeOff(plans);
        // It answers a message this account never had, between it and the start of the conversation.
        var reply = _index.Record(Account, "INBOX", 1, Gmail(2, "reply@elsewhere.test", "Re: Plans", answers: "between@elsewhere.test"));
        Assert.NotEqual(_index.ConversationOf(plans), _index.ConversationOf(reply));

        _index.Downloaded(reply, "", "", 100, ["plans@elsewhere.test", "between@elsewhere.test"]);
        Assert.Equal(_index.ConversationOf(plans), _index.ConversationOf(reply));
    }

    /// <summary>
    /// Puts a Gmail message back from its file, as a rebuilt index does: without Gmail's conversation, and named in the
    /// account's list as one Uncloud may have taken off, which it might not have.
    /// </summary>
    private long Restore(uint uid, string messageId, string subject, string? answers = null) =>
        _index.Restore(Account, $"g{uid:x}", Gmail(uid, messageId, subject, answers) with { GmailThread = null }, "", "",
            answers is null ? null : [answers], new RemovalEntry($"g{uid:x}", [new KeptPlace("INBOX", MailRoles.Inbox)], [], 0))
            ? _index.Find(Account, messageId)!.Value.Id
            : throw new InvalidOperationException("It wasn't put back.");

    [Fact]
    public void After_a_rebuild_Gmail_split_stands_for_what_it_turns_out_Uncloud_never_took_off()
    {
        var plans = Restore(1, "plans@elsewhere.test", "Plans");
        var aside = Restore(2, "aside@example.test", "Something else", answers: "plans@elsewhere.test");

        // Both still on Gmail, which put them apart: read again there before the look finds out they were never taken off.
        _index.Record(Account, "INBOX", 1, Gmail(2, "aside@example.test", "Something else", answers: "plans@elsewhere.test"));
        _index.Record(Account, "INBOX", 1, Gmail(1, "plans@elsewhere.test", "Plans"));
        _index.Resolve(Account);

        Assert.False(_index.Removed(plans));
        Assert.NotEqual(_index.ConversationOf(plans), _index.ConversationOf(aside));
    }

    [Fact]
    public void After_a_rebuild_a_Gmail_reply_rejoins_what_Uncloud_took_off_once_the_look_finds_it_gone()
    {
        var plans = Restore(1, "plans@elsewhere.test", "Plans");
        var reply = Restore(2, "reply@example.test", "Re: Plans", answers: "plans@elsewhere.test");

        // Only the reply is on Gmail, in a conversation of Gmail's own: until the look is done, plans might be too.
        _index.Record(Account, "INBOX", 1, Gmail(2, "reply@example.test", "Re: Plans", answers: "plans@elsewhere.test"));
        Assert.NotEqual(_index.ConversationOf(plans), _index.ConversationOf(reply));
        _index.Resolve(Account);

        Assert.True(_index.IsKept(plans));
        Assert.Equal(_index.ConversationOf(plans), _index.ConversationOf(reply));
    }

    [Fact]
    public void A_reply_already_apart_from_what_Uncloud_took_off_Gmail_joins_it_when_the_index_is_brought_up_to_date()
    {
        // An index of layout 4, as it was left: what Gmail's messages answer not kept, and the reply on its own.
        var store = new Homebase.Core.Mail.MailStore(Directory.CreateDirectory(Path.Combine(_root, "old")).FullName);
        long plans, reply, other;
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox)]);
            plans = index.Record(Account, "INBOX", 1, Gmail(1, "plans@elsewhere.test", "Plans"));
            index.Downloaded(plans, "", "", 100);
            index.Listed([plans], Now);
            var marked = Assert.Single(index.MarkForRemoval(Account, Now.ToUnixTimeMilliseconds(), Now.AddMinutes(1).ToUnixTimeMilliseconds(), 10));
            index.TakenOff([.. marked.Places.Select(place => (plans, place))]);
            reply = index.Record(Account, "INBOX", 1, Gmail(2, "reply@example.test", "Re: Plans", answers: "plans@elsewhere.test"));
            // Gmail put this one apart while it still had what it answers, which isn't taken off.
            index.Record(Account, "INBOX", 1, Gmail(3, "kept@elsewhere.test", "Kept"));
            other = index.Record(Account, "INBOX", 1, Gmail(4, "other@example.test", "Something else", answers: "kept@elsewhere.test"));
        }
        long cursor;
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(store.Root, Homebase.Core.Mail.MailStore.IndexName)};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                DELETE FROM refs WHERE message IN ({reply}, {other});
                UPDATE messages SET conversation = id;
                PRAGMA user_version = 4;
                SELECT value FROM meta WHERE key = 'changes';
                """;
            cursor = (long)command.ExecuteScalar()!;
        }

        using (var index = store.OpenIndex())
        {
            Assert.Equal(5L, index.Layout());
            Assert.Equal(plans, index.ConversationOf(reply));
            Assert.Equal(other, index.ConversationOf(other));
            // The apps hear the reply's conversation is gone, and what it joined changed.
            Assert.Equal([plans, reply], index.Changed(cursor, 10).Conversations.Order());
        }
    }

    [Fact]
    public async Task A_large_index_is_brought_up_to_date_in_seconds()
    {
        // 20,000 Gmail messages in conversations of five, most of them taken off Gmail, whose replies Gmail put apart.
        // Left to choose how to join messages to their refs, SQLite went through every kept message of the account for
        // each message, and this never finished on a real mailbox, keeping every other reader of the index waiting.
        const int Conversations = 4_000, Length = 5;
        var store = new Homebase.Core.Mail.MailStore(Directory.CreateDirectory(Path.Combine(_root, "large")).FullName);
        store.OpenIndex().Dispose();
        var path = Path.Combine(store.Root, Homebase.Core.Mail.MailStore.IndexName);
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO messages(id, account, file, message_id, in_reply_to, gmail_thread, received_at, conversation, removed)
                VALUES ($id, $account, $file, $mid, $reply, $thread, '2026-12-03T12:00:00Z', $conversation, $removed)
                """;
            var id = insert.Parameters.Add("$id", SqliteType.Integer);
            insert.Parameters.AddWithValue("$account", Account);
            var file = insert.Parameters.Add("$file", SqliteType.Text);
            var messageId = insert.Parameters.Add("$mid", SqliteType.Text);
            var reply = insert.Parameters.Add("$reply", SqliteType.Text);
            var thread = insert.Parameters.Add("$thread", SqliteType.Integer);
            var conversation = insert.Parameters.Add("$conversation", SqliteType.Integer);
            var removed = insert.Parameters.Add("$removed", SqliteType.Integer);
            long next = 1;
            for (var c = 0; c < Conversations; c++)
            {
                var first = next;
                var takenOff = c % 10 < 7;
                for (var m = 0; m < Length; m++, next++)
                {
                    // The last answers a message Uncloud took off, so Gmail started a conversation of its own for it.
                    var apart = takenOff && m == Length - 1;
                    id.Value = next;
                    file.Value = $"g{next:x}";
                    messageId.Value = $"c{c}m{m}@example.test";
                    reply.Value = m == 0 ? DBNull.Value : $"<c{c}m{m - 1}@example.test>";
                    thread.Value = apart ? 2_000_000L + c : 1_000_000L + c;
                    conversation.Value = apart ? next : first;
                    removed.Value = takenOff && !apart ? 1 : 0;
                    insert.ExecuteNonQuery();
                }
            }
            using var layout = connection.CreateCommand();
            layout.Transaction = transaction;
            layout.CommandText = "PRAGMA user_version = 4";
            layout.ExecuteNonQuery();
            transaction.Commit();
        }

        var upgrade = Task.Run(() => store.OpenIndex().Dispose());
        Assert.True(await Task.WhenAny(upgrade, Task.Delay(TimeSpan.FromSeconds(30))) == upgrade,
            "Bringing the index up to date took over 30 seconds.");
        await upgrade;
        using var index = store.OpenIndex();
        Assert.Equal(5L, index.Layout());
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(DISTINCT conversation) FROM messages";
            Assert.Equal((long)Conversations, (long)count.ExecuteScalar()!);
        }
    }
}
