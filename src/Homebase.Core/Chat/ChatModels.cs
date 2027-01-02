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
/// <param name="CanDelete">Whether they may delete it, with everything in it: an administrator, for any channel but #general.</param>
/// <param name="Call">How many are on the call there now, for a conversation they're in; 0 when there isn't one.</param>
/// <param name="Tags">
/// The tags that group a channel with others (docs/chat.md, Tags), in alphabetical order. For a guest looking in, only
/// the ones that let them.
/// </param>
/// <param name="Space">The space a channel is in, by id (docs/chat.md, Spaces).</param>
/// <param name="State">
/// How the person stands with direct messages that have a guest in them: <c>new</c>, <c>waiting</c>, <c>request</c>,
/// <c>open</c>, <c>blocked</c> or <c>ended</c> (docs/chat.md, Direct messages with guests). Null for any other conversation.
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
    string? Notify = null,
    bool CanDelete = false,
    int Call = 0,
    IReadOnlyList<string>? Tags = null,
    string? Space = null,
    string? State = null);

/// <summary>
/// What a conversation last said: who, the start of it, with mentions kept as &lt;@id&gt; for the app to name, and how
/// many files came with it.
/// </summary>
public sealed record ChatPreview(string Author, string Text, int Attachments);

/// <summary>
/// Everything the list beside the conversation needs at once: the person's own conversations, the open channels they
/// could join (for a guest, those that share a tag with a channel they're in), and the people they can see, with a <paramref name="Cursor"/> to ask what changed after.
/// </summary>
/// <param name="Threads">How many threads they follow have replies they haven't seen (docs/chat.md, Following a thread).</param>
/// <param name="Spaces">The spaces they're in; for an administrator, every one (docs/chat.md, Spaces).</param>
/// <param name="Admin">Whether they may make spaces, change them, and let people in.</param>
/// <param name="Gifs">What to search GIPHY with, while GIFs are on here; null while they're off (docs/chat.md, GIFs).</param>
/// <param name="CanMessage">Who they can start direct messages with, by id.</param>
/// <param name="Blocked">Who they've blocked, by id.</param>
/// <param name="DirectThreads">Of <paramref name="Threads"/>, how many are in direct messages.</param>
public sealed record ChatOverview(
    long Cursor,
    ChatPerson Me,
    IReadOnlyList<ChatConversation> Conversations,
    IReadOnlyList<ChatConversation> Channels,
    IReadOnlyList<ChatPerson> People,
    int Threads = 0,
    ChatGifSettings? Gifs = null,
    bool Calls = false,
    IReadOnlyList<ChatSpace>? Spaces = null,
    bool Admin = false,
    IReadOnlyList<string>? CanMessage = null,
    IReadOnlyList<string>? Blocked = null,
    int DirectThreads = 0);

/// <summary>
/// Channels that stand on their own (docs/chat.md, Spaces), as somebody in one of them, or an administrator, sees them.
/// </summary>
/// <param name="Slug">What its address ends in, after <c>/c/</c>.</param>
/// <param name="Joining"><c>ask</c>, <c>open</c> or <c>invited</c>.</param>
/// <param name="Question">What somebody asking to join is asked. Only administrators are given it here.</param>
/// <param name="Start">The channel somebody joining starts in, or null while there's none they could.</param>
/// <param name="Requests">How many have asked to join and haven't been answered, for an administrator; 0 for anybody else.</param>
/// <param name="Threads">Of the threads the person follows with replies they haven't seen, how many are in it.</param>
/// <param name="Messages">Whether being in it together is enough to write to each other (docs/chat.md, Direct messages with guests).</param>
public sealed record ChatSpace(
    string Id, string Name, string Slug, string? About, string Joining, string? Question, string? Start, int Requests, int Threads,
    bool Messages = true);

/// <summary>What a space's page shows somebody who opens its address, before they're in it.</summary>
public sealed record ChatSpaceDoor(
    string Id, string Name, string Slug, string? About, string Joining, string? Question, int People, IReadOnlyList<string> Channels,
    string? Standing, string? Start);

/// <summary>Somebody who has asked to join a space.</summary>
public sealed record ChatRequest(string Id, string Name, string? Answer, DateTimeOffset AskedAt);

/// <summary>A space as an administrator makes or changes it. What's null isn't changed.</summary>
/// <param name="Add">Channels to put in it, by id.</param>
/// <param name="Remove">Channels to take out of it, by id.</param>
public sealed record ChatSpaceInput(
    string? Name = null, string? Slug = null, string? About = null, string? Joining = null, string? Question = null,
    string? Start = null, string[]? Add = null, string[]? Remove = null, bool? Messages = null);

/// <summary>A file sent with a message. <paramref name="Kind"/> says how it's shown, or is null when it's only downloaded.</summary>
public sealed record ChatAttachment(string Id, string Name, long Size, string? Kind);

/// <summary>
/// A message as it was sent, or as it was last edited. Mentions are in <paramref name="Body"/> as <c>&lt;@id&gt;</c>,
/// to be drawn with the person's name as it is now. A deleted message keeps its place, with no text, nothing attached,
/// no reactions and no GIF, and the replies it had.
/// </summary>
/// <param name="Thread">For a reply, the message it replies to.</param>
/// <param name="Shown">For a reply, whether it was sent to the conversation too.</param>
/// <param name="Replies">For a message with replies, what its thread is like now, as the person asking sees it.</param>
/// <param name="Reactions">Each emoji somebody reacted with, in the order they were first chosen.</param>
/// <param name="Gif">For a message that's a GIF, what GIPHY gave for it.</param>
/// <param name="Answers">For a reply shown in the conversation too, the start of what it replies to.</param>
/// <param name="Call">Whether it says that its author started a call, which <paramref name="Body"/> also does in words.</param>
public sealed record ChatMessage(
    long Id,
    string Conversation,
    string Author,
    string Body,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    bool Deleted,
    IReadOnlyList<ChatAttachment> Attachments,
    long? Thread = null,
    bool Shown = false,
    ChatReplies? Replies = null,
    IReadOnlyList<ChatReaction>? Reactions = null,
    ChatGif? Gif = null,
    ChatPreview? Answers = null,
    bool Call = false);

/// <summary>
/// A message's thread: how many replies are still there, when the last came, who last replied (the most recent first,
/// up to three), and, for the person asking, whether they follow it and how many replies from others they haven't seen,
/// of those kept to the thread: one sent to the conversation too is new there instead.
/// </summary>
public sealed record ChatReplies(int Count, DateTimeOffset? LastAt, IReadOnlyList<string> People, bool Following, int Unread);

/// <summary>One emoji on a message, and who reacted with it, the first first.</summary>
public sealed record ChatReaction(string Emoji, IReadOnlyList<string> People);

/// <summary>
/// A GIF, as GIPHY gave it: its id there, its size, to keep its place while it loads, its title, for when GIPHY no longer
/// has it, and who put it on GIPHY, when GIPHY says. Not the address of its picture, which GIPHY's rules don't allow
/// keeping: the apps ask GIPHY for it by the id when they show the GIF (docs/chat.md, GIFs).
/// </summary>
public sealed record ChatGif(string Id, int Width, int Height, string? Title, string? User);

/// <summary>A GIF as an app sends it, chosen from what GIPHY gave it, and checked before it's kept.</summary>
public sealed record ChatGifInput(string? Id = null, int? Width = null, int? Height = null, string? Title = null,
    string? User = null);

/// <summary>
/// A thread: the message it's on and a page of the replies, oldest first, with everybody they were written by, mention
/// or were reacted to by. <paramref name="More"/> says there are older replies than these (or, when reading on from a
/// reply, newer ones), as for a conversation's messages. <paramref name="ReadTo"/> and <paramref name="Following"/> are
/// the person asking's.
/// </summary>
public sealed record ChatThread(
    ChatMessage Message,
    IReadOnlyList<ChatMessage> Replies,
    IReadOnlyDictionary<string, ChatPerson> People,
    bool More,
    long ReadTo,
    bool Following);

/// <summary>A thread somebody follows, for their list of threads: the message, and its newest reply.</summary>
public sealed record ChatFollowed(ChatMessage Message, ChatMessage Latest);

/// <summary>
/// The threads somebody follows, the one with the newest reply first. <paramref name="More"/> says there are more
/// after these.
/// </summary>
public sealed record ChatThreads(IReadOnlyList<ChatFollowed> Threads, IReadOnlyDictionary<string, ChatPerson> People, bool More);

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
/// What changed since a cursor: the conversations whose messages changed, to read again, threads open in them included,
/// and whether the list itself needs reading again (<paramref name="List"/>: something was made, renamed, archived or
/// deleted, somebody joined or left, or where they'd read to moved). <paramref name="Threads"/> says a thread they follow
/// changed, or how far they've read in one, so their list of threads, and how many have something new, are to be read
/// again. <paramref name="Many"/> and <paramref name="Reset"/> mean read everything shown again, as Mail's changes do.
/// </summary>
public sealed record ChatChanges(long Cursor, IReadOnlyList<string> Conversations, bool List, bool Many, bool Reset,
    bool Threads = false);

/// <summary>A file on its way to being attached, by the id to send it with.</summary>
public sealed record ChatUpload(string Id, string Name, long Size, string? Kind);

/// <summary>A channel as an administrator sees it in Settings: never its messages.</summary>
public sealed record ChatChannelSummary(
    string Id, string Name, bool Private, bool Everyone, bool Archived, int People, int Messages, long AttachmentBytes,
    DateTimeOffset CreatedAt, DateTimeOffset? LastMessageAt);

/// <summary>Everything the chat holds, for Settings.</summary>
public sealed record ChatHostSummary(IReadOnlyList<ChatChannelSummary> Channels, long AttachmentBytes, int DirectConversations);
