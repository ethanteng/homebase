using Homebase.Core;
using Homebase.Core.Mail;
using MailKit;

namespace Homebase.Tests.Mail;

/// <summary>The index's own rules for messages seen again, without a server.</summary>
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
