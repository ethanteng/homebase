using Homebase.Core;
using Homebase.Core.Mail;
using MailKit;

namespace Homebase.Tests.Mail;

/// <summary>The index's own rules for deleted mail and for messages seen again, without a server.</summary>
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
}
