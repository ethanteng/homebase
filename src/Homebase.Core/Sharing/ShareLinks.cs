using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Sharing;

/// <summary>What the people with a link can do, each level everything the one before it can and more.</summary>
public enum ShareAccess
{
    /// <summary>Look at what it shares in their browser, with nothing to download.</summary>
    View,
    /// <summary>Look, and read and leave comments on its files.</summary>
    Comment,
    /// <summary>Look and comment, change the pages its owner could change, and download.</summary>
    Edit
}

/// <summary>The words a link's access is sent and stored as.</summary>
public static class ShareAccessNames
{
    public static string Name(ShareAccess access) => access switch
    {
        ShareAccess.Comment => "comment",
        ShareAccess.Edit => "edit",
        _ => "view"
    };

    /// <summary>What was kept of one. A word from a newer version is taken as the least there is.</summary>
    public static ShareAccess Kept(string name) => name switch
    {
        "comment" => ShareAccess.Comment,
        "edit" => ShareAccess.Edit,
        _ => ShareAccess.View
    };

    /// <summary>What a request asked for. Nothing said is only to look: a link never gets more than was chosen.</summary>
    public static ShareAccess Parse(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        null or "" or "view" => ShareAccess.View,
        "comment" => ShareAccess.Comment,
        "edit" => ShareAccess.Edit,
        _ => throw new LibraryException("Choose whether people with the link can view, comment or edit.")
    };
}

/// <summary>
/// A link somebody made to files and folders of theirs, which anyone who has it can open without an
/// account: to look at them, to comment on them as well, or to edit and download them too, as
/// <paramref name="Access"/> says.
/// </summary>
/// <param name="Token">
/// What the link's address ends in, or null when it can't be read back any more (host.key replaced).
/// The link still works then; its owner just can't copy it again.
/// </param>
/// <param name="Paths">What it shares, inside its owner's folder: one thing, or several picked together.</param>
public sealed record ShareLink(
    string Id, string UserId, string? Token, IReadOnlyList<string> Paths, ShareAccess Access, DateTimeOffset CreatedAt)
{
    /// <summary>
    /// What the page it shares links to that its owner chose to share with it. Whoever has the link isn't shown these among
    /// what it shares, and comes to them from the page, with the same to do there.
    /// </summary>
    public IReadOnlyList<string> Linked { get; init; } = [];

    /// <summary>Everything the link leads to.</summary>
    public IEnumerable<string> AllPaths => Paths.Concat(Linked);

    /// <summary>Whether it leads to something, by itself or in a folder it shares.</summary>
    public bool Reaches(string path) => AllPaths.Any(shared => Within(path, shared));

    /// <summary>Whether its files can be downloaded, a folder as a zip: only an editor's can.</summary>
    public bool CanDownload => Access == ShareAccess.Edit;

    /// <summary>Whether people with it see the comments on its files, and leave their own.</summary>
    public bool CanComment => Access >= ShareAccess.Comment;

    /// <summary>Whether people with it can change the pages its owner could.</summary>
    public bool CanEdit => Access == ShareAccess.Edit;

    /// <summary>
    /// What it shares under the names its visitors see, which are the names of the things themselves.
    /// Two from different folders can come to share a name, after one is moved; the later one is
    /// numbered, so each name still leads to one thing.
    /// </summary>
    public IReadOnlyList<SharedItem> Items => Named(Paths);

    /// <summary>Those, and after them what's only come to from the page it shares.</summary>
    private IReadOnlyList<SharedItem> AllItems => Named(AllPaths);

    private static IReadOnlyList<SharedItem> Named(IEnumerable<string> paths)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<SharedItem>();
        foreach (var path in paths)
        {
            var name = path[(path.LastIndexOf('/') + 1)..];
            var candidate = name;
            for (var number = 2; !taken.Add(candidate); number++) candidate = $"{name} ({number})";
            items.Add(new SharedItem(candidate, path));
        }
        return items;
    }

    /// <summary>
    /// Where something a visitor asks for is in the owner's folder, or null for the top of the link,
    /// which is a list of what it shares. A visitor's path starts with the name of one of those and can
    /// only go down from there: whatever else it names is checked again by the library's own path
    /// policy, which refuses <c>..</c>, hidden names and links, so nothing beside or above what was
    /// shared can be reached.
    /// </summary>
    public string? Locate(string? publicPath)
    {
        var path = (publicPath ?? "").Trim('/');
        if (path.Length == 0) return null;
        if (path.Contains('\\') || path.Contains('\0')) throw Missing();
        var slash = path.IndexOf('/');
        var first = slash < 0 ? path : path[..slash];
        var item = AllItems.FirstOrDefault(item => item.Name == first) ?? throw Missing();
        return slash < 0 ? item.Path : $"{item.Path}/{path[(slash + 1)..]}";
    }

    /// <summary>What visitors know something in the owner's folder by, or null when the link doesn't lead to it.</summary>
    public string? Known(string path) =>
        AllItems.FirstOrDefault(item => Within(path, item.Path)) is { } item ? item.Name + path[item.Path.Length..] : null;

    private static bool Within(string path, string folder) =>
        path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static LibraryException Missing() =>
        new("That isn’t in what was shared.", "not_found");
}

/// <summary>One thing a link shares: the name its visitors see, and where it is in its owner's folder.</summary>
public sealed record SharedItem(string Name, string Path);

/// <summary>
/// Everybody's links. Each belongs to the account that made it, and only that account can see it,
/// change what it lets people do, or turn it off; nothing here takes an owner from anywhere but a session.
/// A link is found by the hash of its token, as a session is, so its address is the whole of the key.
/// </summary>
public sealed partial class ShareLinks(ControlDatabase database, SecretProtector secrets)
{
    /// <summary>How many things one link can hold: a folder's worth of files ticked at once, not more.</summary>
    public const int MaxItems = 1000;

    // 32 random bytes, as base64url: 43 characters. Anything else is no link of ours.
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex TokenPattern { get; }

    /// <summary>
    /// A link to these, which have to be in the owner's folder already (the library checks that). One
    /// to exactly the same things is the same link, made to allow what's asked now, so sharing
    /// something twice doesn't leave two addresses to keep track of and turn off.
    /// </summary>
    public ShareLink Create(string userId, IReadOnlyList<string> paths, ShareAccess access)
    {
        if (paths.Count == 0) throw new LibraryException("Choose at least one file or folder to share.");
        if (paths.Count > MaxItems)
            throw new LibraryException($"A link can share up to {MaxItems:N0} things. Share the folder they’re in instead.");
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var link in Read(connection, transaction, userId, id: null))
            if (link.Paths.Count == paths.Count && link.Paths.ToHashSet(StringComparer.Ordinal).SetEquals(paths))
            {
                if (link.Access != access) SetAccess(connection, transaction, link.Id, access);
                transaction.Commit();
                return link with { Access = access };
            }
        var id = Guid.NewGuid().ToString("N");
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO share_links(id, token_hash, token, user_id, paths, access, can_download, created_at)
            VALUES ($id, $hash, $token, $user, $paths, $access, $download, $created)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$hash", Fingerprint(token));
        command.Parameters.AddWithValue("$token", secrets.Seal(token, Context(userId, id)));
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(paths));
        command.Parameters.AddWithValue("$access", ShareAccessNames.Name(access));
        // Kept alongside, for a host taken back to a version from before access levels.
        command.Parameters.AddWithValue("$download", access == ShareAccess.Edit ? 1 : 0);
        command.Parameters.AddWithValue("$created", now.ToString("O"));
        command.ExecuteNonQuery();
        transaction.Commit();
        return new ShareLink(id, userId, token, paths, access, now);
    }

    /// <summary>This account's links, newest first.</summary>
    public IReadOnlyList<ShareLink> List(string userId)
    {
        using var connection = database.Open();
        return Read(connection, null, userId, id: null).OrderByDescending(link => link.CreatedAt).ToArray();
    }

    /// <summary>The link this token is, or null. Whose it is, and whether they may still share, is the caller's to check.</summary>
    public ShareLink? Find(string? token)
    {
        if (token is null || !TokenPattern.IsMatch(token)) return null;
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"{Columns} WHERE token_hash = $hash";
        command.Parameters.AddWithValue("$hash", Fingerprint(token));
        using var reader = command.ExecuteReader();
        return reader.Read() ? Row(reader) with { Token = token } : null;
    }

    /// <summary>Lets the people with this link view, comment or edit from now on.</summary>
    public ShareLink SetAccess(string userId, string id, ShareAccess access) => Change(userId, id, access);

    /// <summary>Has this link lead to these as well, which have already been checked by the library.</summary>
    public ShareLink SetLinked(string userId, string id, IReadOnlyList<string> linked) => Change(userId, id, null, _ => linked);

    /// <summary>Changes the access and linked paths together, resolving new paths against the link as it is now.</summary>
    public ShareLink Change(string userId, string id, ShareAccess? access, Func<ShareLink, IReadOnlyList<string>>? linked = null)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var link = Read(connection, transaction, userId, id).SingleOrDefault() ?? throw NoSuchLink();
        if (linked is not null)
        {
            var paths = linked(link).Except(link.Paths, StringComparer.Ordinal).ToArray();
            if (link.Paths.Count + paths.Length > MaxItems) throw new LibraryException($"A link can share up to {MaxItems:N0} things.");
            Sql.Run(connection, transaction, "UPDATE share_links SET linked = $linked WHERE id = $id",
                ("$linked", JsonSerializer.Serialize(paths)), ("$id", id));
            link = link with { Linked = paths };
        }
        if (access is { } level)
        {
            SetAccess(connection, transaction, id, level);
            link = link with { Access = level };
        }
        transaction.Commit();
        return link;
    }

    /// <summary>
    /// Every link of this account's that reaches the file at <paramref name="path"/>: one to the file
    /// itself, or to a folder it's in.
    /// </summary>
    public IReadOnlyList<ShareLink> Reaching(string userId, string path)
    {
        using var connection = database.Open();
        return Read(connection, null, userId, id: null)
            .Where(link => link.Reaches(path)).ToArray();
    }

    /// <summary>Turns a link off: its address stops working at once, and for good.</summary>
    public void Remove(string userId, string id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM share_links WHERE id = $id AND user_id = $user";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$user", userId);
        if (command.ExecuteNonQuery() == 0) throw NoSuchLink();
    }

    /// <summary>
    /// Things moved or renamed in this account's folder, from where they were to where they are now.
    /// A link to them, or to something inside them, goes with them, so moving a shared folder into
    /// another doesn't break the address somebody was sent.
    /// </summary>
    public void Follow(string userId, IEnumerable<EditedEntry> moved)
    {
        var moves = moved.Where(move => move.From != move.To).ToArray();
        if (moves.Length == 0) return;
        Rewrite(userId, path =>
        {
            foreach (var move in moves)
            {
                if (path == move.From) return [move.To];
                if (path.StartsWith(move.From + "/", StringComparison.Ordinal))
                    return [move.To + path[move.From.Length..]];
            }
            return [path];
        });
    }

    /// <summary>
    /// Things deleted from this account's folder. Nothing in them is shared any more: a link to them
    /// alone is turned off, and one to them and other things carries on with the others. Putting them
    /// back from the Trash doesn't share them again — that's for their owner to choose.
    /// </summary>
    public void Forget(string userId, IEnumerable<string> deleted)
    {
        var gone = deleted.Select(path => path.Trim('/')).Where(path => path.Length > 0).ToArray();
        if (gone.Length == 0) return;
        Rewrite(userId, path => gone.Any(item => path == item || path.StartsWith(item + "/", StringComparison.Ordinal))
            ? []
            : [path]);
    }

    /// <summary>Every link of this account's, each of its paths changed as <paramref name="change"/> says, in one go.</summary>
    private void Rewrite(string userId, Func<string, string[]> change)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var link in Read(connection, transaction, userId, id: null))
        {
            var paths = link.Paths.SelectMany(change).Distinct(StringComparer.Ordinal).ToArray();
            var linked = link.Linked.SelectMany(change).Distinct(StringComparer.Ordinal).ToArray();
            if (paths.SequenceEqual(link.Paths, StringComparer.Ordinal) && linked.SequenceEqual(link.Linked, StringComparer.Ordinal)) continue;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            if (paths.Length == 0)
                command.CommandText = "DELETE FROM share_links WHERE id = $id";
            else
            {
                command.CommandText = "UPDATE share_links SET paths = $paths, linked = $linked WHERE id = $id";
                command.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(paths));
                command.Parameters.AddWithValue("$linked", JsonSerializer.Serialize(linked));
            }
            command.Parameters.AddWithValue("$id", link.Id);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private const string Columns = "SELECT id, user_id, token, paths, access, created_at, linked FROM share_links";

    private IEnumerable<ShareLink> Read(SqliteConnection connection, SqliteTransaction? transaction, string userId, string? id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = id is null ? $"{Columns} WHERE user_id = $user" : $"{Columns} WHERE user_id = $user AND id = $id";
        command.Parameters.AddWithValue("$user", userId);
        if (id is not null) command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        var links = new List<ShareLink>();
        while (reader.Read())
        {
            var link = Row(reader);
            // Sealed against its owner and its own id, so a token can't be moved onto another link.
            links.Add(link with { Token = secrets.Open((byte[])reader["token"], Context(link.UserId, link.Id)) });
        }
        return links;
    }

    private static ShareLink Row(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        null,
        JsonSerializer.Deserialize<string[]>(reader.GetString(3)) ?? [],
        // A word this version doesn't know, from a newer one, is taken as the least a link can do.
        ShareAccessNames.Kept(reader.GetString(4)),
        DateTimeOffset.Parse(reader.GetString(5))) { Linked = JsonSerializer.Deserialize<string[]>(reader.GetString(6)) ?? [] };

    private static void SetAccess(SqliteConnection connection, SqliteTransaction transaction, string id, ShareAccess access)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE share_links SET access = $access, can_download = $download WHERE id = $id";
        command.Parameters.AddWithValue("$access", ShareAccessNames.Name(access));
        command.Parameters.AddWithValue("$download", access == ShareAccess.Edit ? 1 : 0);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static LibraryException NoSuchLink() =>
        new("There’s no such link. It may have been turned off already.", "not_found");

    private static string Context(string userId, string id) => $"share-link:{userId}:{id}";

    private static string Fingerprint(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
