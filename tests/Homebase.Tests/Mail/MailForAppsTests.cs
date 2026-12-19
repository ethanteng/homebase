using Homebase.Core.Mail;
using MailKit;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>What the index tells a connected app: only mail that's out of Trash and Junk, and as if what's held back weren't there.</summary>
public sealed class MailForAppsTests : IDisposable
{
    private const string Account = "0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly MailWithin Within = new([Account]);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private MailIndex Open(params (string, string?)[] folders)
    {
        var index = new MailStore(_temporary).OpenIndex();
        index.SetFolders(Account, folders);
        return index;
    }

    private static long Record(MailIndex index, string folder, uint uid, string name, string subject, string body, int minutes, string? answers = null)
    {
        var at = Monday.AddMinutes(minutes);
        var id = index.Record(Account, folder, 1, new MessageDetails(uid, $"{name}@elsewhere.test", answers is null ? null : $"{answers}@elsewhere.test", null,
            null, subject, "Friend <friend@elsewhere.test>", "someone@example.test", at, at, 100, MessageFlags.None, null, null));
        index.Downloaded(id, body, "", 100, []);
        return id;
    }

    private static bool Held(string? subject, string? words) => words?.Contains("secret", StringComparison.Ordinal) == true;

    private static List<long> Page(MailIndex index, string? match, string place = "all", int limit = 50, (long, long)? before = null) =>
        index.AppPage(place, Within, match, before, limit, Held).Select(entry => entry.Conversation).ToList();

    [Theory]
    // Proton's All Mail has what's in Trash too, all the while; elsewhere it's in the inbox until that's read again.
    [InlineData("All Mail", MailRoles.All)]
    [InlineData("INBOX", MailRoles.Inbox)]
    public void Whats_in_the_providers_Trash_isnt_told_of_before_Uncloud_has_put_it_in_its_own(string folder, string role)
    {
        using var index = Open((folder, role), ("Trash", MailRoles.Trash));
        var kept = Record(index, folder, 1, "kept", "Plans", "Lunch", 1);
        var thrown = Record(index, folder, 2, "thrown", "Other plans", "Lunch too", 2);
        Assert.Equal([thrown, kept], Page(index, null));

        // Found in Trash on the same look through the folders, before that look settles what's where.
        Assert.Equal(thrown, Record(index, "Trash", 9, "thrown", "Other plans", "Lunch too", 2));
        Assert.Null(index.Message(thrown)!.DeletedAt);
        Assert.Equal([kept], Page(index, null));
        Assert.Equal([kept], Page(index, "\"lunch\"*"));
        Assert.Equal([kept], index.Readable([kept, thrown], [Account]).Select(message => message.Id));
        Assert.Equal([kept], index.Searched("all", Within, null, 10).Select(message => message.Id));
    }

    [Fact]
    public void A_message_held_back_doesnt_bring_its_conversation_date_it_or_take_up_room_on_a_page()
    {
        using var index = Open(("INBOX", MailRoles.Inbox));
        var mixed = Record(index, "INBOX", 1, "hello", "Hello", "Welcome", 1);
        Record(index, "INBOX", 2, "code", "Hello", "A secret 4829", 50, answers: "hello");
        var other = Record(index, "INBOX", 3, "other", "Lunch", "On Friday", 20);
        for (var number = 0; number < 5; number++) Record(index, "INBOX", (uint)(10 + number), $"only-{number}", "Hi", "Another secret 4829", 60 + number);

        // Looked for by what only it says, its conversation isn't found, though there's another message in it.
        Assert.Empty(Page(index, "\"4829\"*"));
        Assert.Equal([mixed], Page(index, "\"welcome\"*"));
        // The conversation goes by the message that isn't held back, which is older than the other's.
        Assert.Equal([other, mixed], Page(index, null));
        Assert.Equal([other, mixed], Page(index, null, "inbox"));
        // And the five on their own don't use up a page, or make there seem to be another.
        var first = index.AppPage("all", Within, null, null, 1, Held).Single();
        Assert.Equal(other, first.Conversation);
        Assert.Equal([mixed], Page(index, null, limit: 1, before: (first.Latest, first.Conversation)));
        // The person is still told.
        Assert.Equal(6, index.Searched("all", Within, "\"4829\"*", 10).Count);
    }
}
