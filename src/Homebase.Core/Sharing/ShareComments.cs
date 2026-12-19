using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Homebase.Core.Pages;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Sharing;

/// <summary>
/// A comment on one of somebody's files: left through a link that lets people comment, under the
/// name they gave, or by the file's owner. A comment on a page can be about a passage of it, kept as
/// the words it was about with a little of what came either side, so it can be found again after the
/// page changes; a reply answers a comment, and resolving a comment closes it with its replies.
/// </summary>
/// <param name="Path">The file, inside its owner's folder. Never shown to anybody who came by a link.</param>
/// <param name="AuthorKey">
/// For a comment left through a link, the SHA-256 of a key the browser it came from keeps, which lets
/// that browser delete it again. Nobody else's browser has the key, and nothing else is known of who wrote it. For one by
/// somebody here that the file is shared with, who they are.
/// </param>
public sealed record ShareComment(
    string Id,
    string UserId,
    string Path,
    string? ReplyTo,
    string? LinkId,
    string Author,
    bool ByOwner,
    string? AuthorKey,
    string Body,
    string? Quote,
    string? Prefix,
    string? Suffix,
    DateTimeOffset? ResolvedAt,
    string? ResolvedBy,
    DateTimeOffset CreatedAt)
{
    /// <summary>Whether it's by somebody with an account here that the file is shared with.</summary>
    public bool ByPerson => AuthorKey?.StartsWith(CommentWriter.PersonKey, StringComparison.Ordinal) == true;

    public bool IsBy(string personId) => AuthorKey == CommentWriter.PersonKey + personId;
}

/// <summary>What somebody wrote: the comment, and, for a passage of a page, the words it's about; or the comment it answers.</summary>
public sealed record CommentDraft(string? Body, string? Quote, string? Prefix, string? Suffix, string? ReplyTo);

/// <summary>
/// Who is writing: the owner, under their own name, or somebody with a link, under the name they
/// gave and with their browser's key, through that link.
/// </summary>
public sealed record CommentWriter(string Name, bool IsOwner, string? Key, string? LinkId)
{
    /// <summary>What says who wrote a comment when it's somebody here. No browser's fingerprint is like it.</summary>
    internal const string PersonKey = "person:";

    /// <summary>Who it is, for somebody here that the file is shared with.</summary>
    internal string? PersonId { get; private init; }

    public static CommentWriter Owner(string name) => new(name, true, null, null);

    public static CommentWriter Person(string name, string id) => new(name, false, null, null) { PersonId = id };
}

/// <summary>
/// The comments on everybody's files (docs/technical.md, Comments). Each belongs to the file's owner
/// and to the file, wherever in their folder it is now: it goes with the file when it's moved or
/// renamed here, and with it when it's deleted. Which link it came through is kept, but doesn't
/// decide who reads it: everybody who can comment on the file, through any link, reads them all, and
/// so does its owner. Nothing here decides who may: the routes check the link, or the session.
/// </summary>
public sealed partial class ShareComments(ControlDatabase database)
{
    /// <summary>The longest comment, in characters.</summary>
    public const int MaxBody = 5000;
    /// <summary>The longest name somebody can sign with.</summary>
    public const int MaxName = 60;
    /// <summary>The longest passage a comment can be about.</summary>
    public const int MaxQuote = 1000;
    /// <summary>How much on either side of a passage is kept, to tell it from the same words elsewhere.</summary>
    public const int MaxContext = 64;
    /// <summary>How many comments one file can have, replies included, so a link can't fill the host's database.</summary>
    public const int MaxPerFile = 500;
    /// <summary>The most comments Shared links lists at once, however many are new.</summary>
    public const int MaxRecent = 200;

    /// <summary>The setting saying when somebody last looked at the comments on their files.</summary>
    private const string SeenKey = "comments_seen";

    // 32 random bytes, as base64url: what a browser keeps to delete its own comments.
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex KeyPattern { get; }

    /// <summary>The fingerprint a browser's key is kept as, or null when what it sent is no key.</summary>
    public static string? Fingerprint(string? key) =>
        key is not null && KeyPattern.IsMatch(key)
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
            : null;

    /// <summary>The comments on this file of this account's, oldest first.</summary>
    public IReadOnlyList<ShareComment> List(string userId, string path)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"{Columns} WHERE user_id = $user AND path = $path ORDER BY created_at, id";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$path", path);
        return ReadAll(command);
    }

    /// <summary>Whether there's a comment on this file of this account's, or on anything in this folder.</summary>
    public bool Any(string userId, string path)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM share_comments WHERE user_id = $user AND (path = $path OR substr(path, 1, length($path) + 1) = $path || '/')";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$path", path);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    /// <summary>A comment on the file at <paramref name="path"/>, which the caller has made sure is a file of this account's.</summary>
    public ShareComment Add(string userId, string path, CommentDraft draft, CommentWriter writer)
    {
        var name = Clean(writer.Name, MaxName, "Say your name, so people know who the comment is from.",
            $"A name can be up to {MaxName} characters.");
        var body = Clean(draft.Body, MaxBody, "Write a comment first.", $"A comment can be up to {MaxBody:N0} characters.",
            keepLines: true);
        var quote = string.IsNullOrWhiteSpace(draft.Quote) ? null : draft.Quote;
        if (quote is not null)
        {
            if (draft.ReplyTo is not null)
                throw new LibraryException("A reply is about the comment it answers, not a passage.");
            if (!PageSource.IsPage(path))
                throw new LibraryException("Only pages have passages to comment on. Comment on the whole file instead.");
            if (quote.Length > MaxQuote)
                throw new LibraryException($"Choose a shorter passage to comment on, up to {MaxQuote:N0} characters.");
        }
        // A comment through a link is the browser's to delete, by the key it keeps: one without a key
        // could only ever be deleted by the owner, so it isn't taken. The app always sends one.
        var key = writer.IsOwner ? null : writer.PersonId is { } person ? CommentWriter.PersonKey + person : Fingerprint(writer.Key);
        if (!writer.IsOwner && key is null)
            throw new LibraryException("Open the link again in your browser, then comment.");
        var prefix = quote is null ? null : Context(draft.Prefix, nearestLast: true);
        var suffix = quote is null ? null : Context(draft.Suffix, nearestLast: false);

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using (var count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = "SELECT COUNT(*) FROM share_comments WHERE user_id = $user AND path = $path";
            count.Parameters.AddWithValue("$user", userId);
            count.Parameters.AddWithValue("$path", path);
            if (Convert.ToInt64(count.ExecuteScalar()) >= MaxPerFile)
                throw new LibraryException("This file has as many comments as it can hold. Its owner can delete some.", "conflict");
        }
        if (draft.ReplyTo is { } answering)
        {
            var parent = Find(connection, transaction, userId, path, answering) ?? throw NoSuchComment();
            if (parent.ReplyTo is not null) throw new LibraryException("Reply to the comment that started the conversation.");
        }

        var comment = new ShareComment(
            Guid.NewGuid().ToString("N"), userId, path, draft.ReplyTo, writer.LinkId, name, writer.IsOwner,
            key, body, quote, prefix, suffix, null, null, DateTimeOffset.UtcNow);
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO share_comments(id, user_id, path, reply_to, link_id, author, by_owner, author_key, body, quote, prefix, suffix, created_at)
            VALUES ($id, $user, $path, $reply, $link, $author, $owner, $key, $body, $quote, $prefix, $suffix, $created)
            """;
        insert.Parameters.AddWithValue("$id", comment.Id);
        insert.Parameters.AddWithValue("$user", userId);
        insert.Parameters.AddWithValue("$path", path);
        insert.Parameters.AddWithValue("$reply", (object?)comment.ReplyTo ?? DBNull.Value);
        insert.Parameters.AddWithValue("$link", (object?)comment.LinkId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$author", name);
        insert.Parameters.AddWithValue("$owner", writer.IsOwner ? 1 : 0);
        insert.Parameters.AddWithValue("$key", (object?)comment.AuthorKey ?? DBNull.Value);
        insert.Parameters.AddWithValue("$body", body);
        insert.Parameters.AddWithValue("$quote", (object?)quote ?? DBNull.Value);
        insert.Parameters.AddWithValue("$prefix", (object?)prefix ?? DBNull.Value);
        insert.Parameters.AddWithValue("$suffix", (object?)suffix ?? DBNull.Value);
        insert.Parameters.AddWithValue("$created", comment.CreatedAt.ToString("O"));
        insert.ExecuteNonQuery();
        transaction.Commit();
        return comment;
    }

    /// <summary>Closes a comment and its replies, or opens it again. Replies go with the comment they answer.</summary>
    public ShareComment Resolve(string userId, string path, string id, bool resolved, string by)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var comment = Find(connection, transaction, userId, path, id) ?? throw NoSuchComment();
        if (comment.ReplyTo is not null) throw new LibraryException("Resolve the comment that started the conversation.");
        var at = resolved ? DateTimeOffset.UtcNow : (DateTimeOffset?)null;
        var who = resolved ? Clean(by, MaxName, "Say your name, so people know who resolved it.", $"A name can be up to {MaxName} characters.") : null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE share_comments SET resolved_at = $at, resolved_by = $by WHERE id = $id";
        command.Parameters.AddWithValue("$at", (object?)at?.ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$by", (object?)who ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        transaction.Commit();
        return comment with { ResolvedAt = at, ResolvedBy = who };
    }

    /// <summary>
    /// Deletes a comment, and its replies with it, when <paramref name="allowed"/> says this person
    /// may: its owner may delete any, somebody with a link only their own.
    /// </summary>
    public void Remove(string userId, string path, string id, Func<ShareComment, bool> allowed)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var comment = Find(connection, transaction, userId, path, id) ?? throw NoSuchComment();
        if (!allowed(comment))
            throw new LibraryException("Only whoever wrote a comment, or the person who shared the file, can delete it.", "forbidden");
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM share_comments WHERE id = $id OR reply_to = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// The latest comments on this account's files by anybody but them, newest first: at least
    /// <paramref name="atLeast"/>, and every one that's new to them, up to <see cref="MaxRecent"/>.
    /// With how many are new, and when they last looked, if they have.
    /// </summary>
    public (IReadOnlyList<ShareComment> Comments, int Unseen, DateTimeOffset? SeenAt) Recent(string userId, int atLeast)
    {
        using var connection = database.Open();
        var seen = Seen(connection, userId);
        using var unseen = connection.CreateCommand();
        unseen.CommandText = "SELECT COUNT(*) FROM share_comments WHERE user_id = $user AND by_owner = 0 AND created_at > $seen";
        unseen.Parameters.AddWithValue("$user", userId);
        unseen.Parameters.AddWithValue("$seen", seen);
        var count = Convert.ToInt32(unseen.ExecuteScalar());
        using var command = connection.CreateCommand();
        command.CommandText = $"{Columns} WHERE user_id = $user AND by_owner = 0 ORDER BY created_at DESC, id LIMIT $count";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$count", Math.Max(atLeast, Math.Min(count, MaxRecent)));
        return (ReadAll(command), count, seen.Length == 0 ? null : DateTimeOffset.Parse(seen));
    }

    /// <summary>How many comments on this account's files are new since they last looked.</summary>
    public int Unseen(string userId) => Recent(userId, 0).Unseen;

    /// <summary>
    /// The comments on this account's files up to this one, which they've been shown, are seen: one
    /// that arrived since, or wasn't on the list, is still new. Never goes back to an older one, and a
    /// comment that isn't theirs, or isn't there any more, changes nothing.
    /// </summary>
    public void MarkSeen(string userId, string through)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO user_settings(user_id, key, value)
            SELECT $user, $key, created_at FROM share_comments WHERE id = $id AND user_id = $user
            ON CONFLICT(user_id, key) DO UPDATE SET value = excluded.value WHERE excluded.value > user_settings.value
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", SeenKey);
        command.Parameters.AddWithValue("$id", through);
        command.ExecuteNonQuery();
    }

    /// <summary>Things moved or renamed in this account's folder: their comments go with them.</summary>
    public void Follow(string userId, IEnumerable<EditedEntry> moved)
    {
        var moves = moved.Where(move => move.From != move.To).ToArray();
        if (moves.Length == 0) return;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var move in moves)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            // substr is 1-based: what follows the old path, kept under the new one.
            command.CommandText = """
                UPDATE share_comments SET path = CASE WHEN path = $from THEN $to ELSE $to || substr(path, length($from) + 1) END
                WHERE user_id = $user AND (path = $from OR substr(path, 1, length($from) + 1) = $from || '/')
                """;
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$from", move.From);
            command.Parameters.AddWithValue("$to", move.To);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>Things deleted from this account's folder: their comments go too, and don't come back with them from the Trash.</summary>
    public void Forget(string userId, IEnumerable<string> deleted)
    {
        var gone = deleted.Select(path => path.Trim('/')).Where(path => path.Length > 0).ToArray();
        if (gone.Length == 0) return;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var path in gone)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM share_comments
                WHERE user_id = $user AND (path = $path OR substr(path, 1, length($path) + 1) = $path || '/')
                """;
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$path", path);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private const string Columns = """
        SELECT id, user_id, path, reply_to, link_id, author, by_owner, author_key, body, quote, prefix, suffix,
               resolved_at, resolved_by, created_at
        FROM share_comments
        """;

    private static ShareComment? Find(SqliteConnection connection, SqliteTransaction transaction, string userId, string path, string id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"{Columns} WHERE id = $id AND user_id = $user AND path = $path";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$path", path);
        return ReadAll(command).SingleOrDefault();
    }

    private static string Seen(SqliteConnection connection, string userId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", SeenKey);
        // Never looked: everything is new.
        return command.ExecuteScalar() as string ?? "";
    }

    private static List<ShareComment> ReadAll(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var comments = new List<ShareComment>();
        while (reader.Read())
            comments.Add(new ShareComment(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.GetInt64(6) != 0,
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : DateTimeOffset.Parse(reader.GetString(12)),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                DateTimeOffset.Parse(reader.GetString(14))));
        return comments;
    }

    /// <summary>
    /// What somebody typed, trimmed, with nothing in it that isn't text: control characters, and the
    /// marks that turn text around or hide it, which could make a comment pass for somebody else's.
    /// </summary>
    private static string Clean(string? text, int longest, string empty, string tooLong, bool keepLines = false)
    {
        var builder = new StringBuilder();
        foreach (var character in (text ?? "").Normalize(NormalizationForm.FormC))
        {
            // A comment keeps its lines; a name is one line.
            if (character is '\n' or '\t') builder.Append(keepLines ? character : ' ');
            else if (character == '\r') continue;
            else if (char.IsControl(character) || character is >= '‪' and <= '‮' or >= '⁦' and <= '⁩'
                     or '​' or '‎' or '‏' or '؜' or '﻿') continue;
            else builder.Append(character);
        }
        var cleaned = keepLines ? builder.ToString().Trim() : Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
        if (cleaned.Length == 0) throw new LibraryException(empty);
        if (cleaned.Length > longest) throw new LibraryException(tooLong);
        return cleaned;
    }

    /// <summary>
    /// What came either side of a passage: only as much as is needed, nearest the passage, and never
    /// refused for being too much. Before it, the nearest is the end; after it, the start.
    /// </summary>
    private static string? Context(string? text, bool nearestLast) =>
        string.IsNullOrEmpty(text) ? null
        : text.Length <= MaxContext ? text
        : nearestLast ? text[^MaxContext..] : text[..MaxContext];

    private static LibraryException NoSuchComment() =>
        new("That comment isn’t here any more. It may have been deleted.", "not_found");
}
