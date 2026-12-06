namespace Homebase.Core.Chat;

/// <summary>
/// Who's asking, as the session says: an account with Chat. Never taken from anything in a request. Guests, when they
/// come (docs/chat.md, Guests), are callers too, with <paramref name="Guest"/> set.
/// </summary>
public sealed record ChatCaller(string Id, string Name, bool IsAdmin, bool Guest = false);

/// <summary>
/// Somebody as the chat shows them: the name their account shows, never their username. <paramref name="Active"/> is
/// false for somebody who can't be written to or added any more: their account turned off or deleted, or Chat off for
/// them. Their old messages still show their name.
/// </summary>
public sealed record ChatPerson(string Id, string Name, bool Guest, bool Active);

/// <summary>A channel or direct messages, as one person sees it.</summary>
/// <param name="Kind"><c>channel</c> or <c>direct</c>.</param>
/// <param name="Joined">Whether they're in it, rather than looking in at an open channel.</param>
/// <param name="People">Everybody in it, by id. For direct messages, that's who it's between.</param>
/// <param name="Unread">Messages from others they haven't seen.</param>
/// <param name="Mentions">Of those, the ones that mention them.</param>
/// <param name="LastMessage">The newest message's id, which orders conversations by how recently they were used.</param>
/// <param name="LastMessageAt">When the message <paramref name="Last"/> shows was sent: not one deleted since.</param>
/// <param name="Closed">Direct messages they've taken out of their list, until somebody writes in them again.</param>
/// <param name="CanArchive">Whether they may archive it, or bring it back: whoever made it, or an administrator.</param>
/// <param name="Notify">
/// What the person's phone is told of here, for a conversation they're in: <c>all</c>, <c>mentions</c> or <c>none</c>
/// (docs/chat.md, Notifications).
/// </param>
/// <param name="Last">
/// The newest message that's still there, for a list that shows what each conversation last said, as the iPhone app's
/// does (docs/chat.md, The iPhone app). Null when nothing has been said, or everything said has been deleted.
/// </param>
public sealed record ChatConversation(
    string Id,
    string Kind,
    string? Name,
    string? Topic,
    bool Private,
    bool Everyone,
    bool Archived,
    bool Joined,
    IReadOnlyList<string> People,
    long ReadTo,
    int Unread,
    int Mentions,
    long LastMessage,
    DateTimeOffset? LastMessageAt,
    bool Closed,
    bool CanArchive,
    ChatPreview? Last = null,
    string? Notify = null);

/// <summary>
/// What a conversation last said: who, the start of it, with mentions kept as &lt;@id&gt; for the app to name, and how
/// many files came with it.
/// </summary>
public sealed record ChatPreview(string Author, string Text, int Attachments);

/// <summary>
/// Everything the list beside the conversation needs at once: the person's own conversations, the open channels they
/// could join, and the people they can see, with a <paramref name="Cursor"/> to ask what changed after.
/// </summary>
public sealed record ChatOverview(
    long Cursor,
    ChatPerson Me,
    IReadOnlyList<ChatConversation> Conversations,
    IReadOnlyList<ChatConversation> Channels,
    IReadOnlyList<ChatPerson> People);

/// <summary>A file sent with a message. <paramref name="Kind"/> says how it's shown, or is null when it's only downloaded.</summary>
public sealed record ChatAttachment(string Id, string Name, long Size, string? Kind);

/// <summary>
/// A message as it was sent, or as it was last edited. Mentions are in <paramref name="Body"/> as <c>&lt;@id&gt;</c>,
/// to be drawn with the person's name as it is now. A deleted message keeps its place, with no text and nothing attached.
/// </summary>
public sealed record ChatMessage(
    long Id,
    string Conversation,
    string Author,
    string Body,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    bool Deleted,
    IReadOnlyList<ChatAttachment> Attachments);

/// <summary>
/// A page of a conversation's messages, oldest first, with everybody they were written by or mention. <paramref name="More"/>
/// says there are older messages than these (or, when reading on from a message, newer ones).
/// </summary>
public sealed record ChatMessages(
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyDictionary<string, ChatPerson> People,
    bool More,
    long ReadTo);

/// <summary>
/// What changed since a cursor: the conversations whose messages changed, to read again, and whether the list itself
/// needs reading again (<paramref name="List"/>: something was made, renamed, archived or deleted, somebody joined or
/// left, or where they'd read to moved). <paramref name="Many"/> and <paramref name="Reset"/> mean read everything
/// shown again, as Mail's changes do.
/// </summary>
public sealed record ChatChanges(long Cursor, IReadOnlyList<string> Conversations, bool List, bool Many, bool Reset);

/// <summary>A file on its way to being attached, by the id to send it with.</summary>
public sealed record ChatUpload(string Id, string Name, long Size, string? Kind);

/// <summary>A channel as an administrator sees it in Settings: never its messages.</summary>
public sealed record ChatChannelSummary(
    string Id, string Name, bool Private, bool Everyone, bool Archived, int People, int Messages, long AttachmentBytes,
    DateTimeOffset CreatedAt, DateTimeOffset? LastMessageAt);

/// <summary>Everything the chat holds, for Settings.</summary>
public sealed record ChatHostSummary(IReadOnlyList<ChatChannelSummary> Channels, long AttachmentBytes, int DirectConversations);
