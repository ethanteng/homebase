using System.Globalization;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.Data.Sqlite;
using MimeKit;
using MimeKit.Utils;

namespace Homebase.Core.Mail;

/// <summary>What the last check of an address an account may send as found (docs/mail.md, Sending as an alias).</summary>
public static class MailAliasStates
{
    /// <summary>Not checked yet, or a check that couldn't tell: sending as it is allowed, and the provider has the last word.</summary>
    public const string Unchecked = "unchecked";
    /// <summary>A check is running now.</summary>
    public const string Checking = "checking";
    /// <summary>A message from it arrived from it.</summary>
    public const string Works = "works";
    /// <summary>The provider wouldn't send from it.</summary>
    public const string Refused = "refused";
    /// <summary>The provider sent it from the account's own address instead, as Gmail does with an address it hasn't verified.</summary>
    public const string Rewritten = "rewritten";
}

/// <summary>
/// Another address a mail account may send as: one the person has at the same provider, or added to the provider's own
/// settings. Uncloud can't ask a provider which these are, so the person says, and a check sees what the provider does.
/// </summary>
/// <param name="Name">The name to send it under, or null for the person's own.</param>
/// <param name="Detail">What the last check found, in words, where there's more to say than its state.</param>
public sealed record MailAlias(
    string Account,
    string Address,
    string? Name,
    string State,
    string? Detail,
    DateTimeOffset? CheckedAt,
    DateTimeOffset AddedAt);

/// <summary>Each mail account's aliases, in the control database beside it. They go when the account does.</summary>
public sealed partial class MailAccountStore
{
    /// <summary>More than anybody keeps at one provider.</summary>
    public const int MostAliases = 20;

    public const int LongestAliasName = 100;

    private const string AliasColumns = "account_id, address, name, state, detail, checked_at, added_at";

    /// <summary>An account's aliases, in the order they were added.</summary>
    public IReadOnlyList<MailAlias> Aliases(string accountId) =>
        ReadAliases("WHERE account_id = $account ORDER BY added_at, address", command => command.Parameters.AddWithValue("$account", accountId));

    /// <summary>Every alias of this person's accounts, by account.</summary>
    public ILookup<string, MailAlias> AliasesFor(string userId) =>
        ReadAliases("WHERE account_id IN (SELECT id FROM mail_accounts WHERE user_id = $user) ORDER BY added_at, address",
            command => command.Parameters.AddWithValue("$user", userId)).ToLookup(alias => alias.Account, StringComparer.Ordinal);

    public MailAlias? Alias(string accountId, string address) =>
        ReadAliases("WHERE account_id = $account AND address = $address", command =>
        {
            command.Parameters.AddWithValue("$account", accountId);
            command.Parameters.AddWithValue("$address", address.Trim());
        }).FirstOrDefault();

    /// <summary>
    /// Adds an address the account may send as, not checked yet. It has to be a plain address, not the account's own,
    /// and not one it has already.
    /// </summary>
    public MailAlias AddAlias(MailAccount account, string? address, string? name, DateTimeOffset now)
    {
        var plain = (address ?? "").Trim();
        if (plain.Length is 0 or > 254 || !MailboxAddress.TryParse(plain, out var mailbox) || mailbox.Address != plain
            || !plain.Contains('@') || plain.StartsWith('@') || plain.EndsWith('@'))
            throw new LibraryException("Give an email address, like you@example.com.", "invalid");
        if (plain.Equals(account.Address, StringComparison.OrdinalIgnoreCase))
            throw new LibraryException($"{account.Address} is this account’s own address. It already sends from it.", "invalid");
        var called = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (called is not null && (called.Length > LongestAliasName || called.Any(char.IsControl)))
            throw new LibraryException($"The name to send as can be up to {LongestAliasName} characters, on one line.", "invalid");
        if (Aliases(account.Id).Count >= MostAliases)
            throw new LibraryException($"An account can send as up to {MostAliases} other addresses.", "too_large");

        var alias = new MailAlias(account.Id, plain, called, MailAliasStates.Unchecked, null, null, now);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO mail_aliases({AliasColumns}) VALUES ($account, $address, $name, $state, NULL, NULL, $added)";
        command.Parameters.AddWithValue("$account", account.Id);
        command.Parameters.AddWithValue("$address", plain);
        command.Parameters.AddWithValue("$name", (object?)called ?? DBNull.Value);
        command.Parameters.AddWithValue("$state", alias.State);
        command.Parameters.AddWithValue("$added", now.ToString("O"));
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        {
            throw new LibraryException($"{account.Address} can already send as {plain}.", "conflict");
        }
        return alias;
    }

    /// <summary>
    /// What a check found. Nothing, for an alias removed meanwhile; given <paramref name="added"/>, for one removed and
    /// added again since, which is a new alias with a check of its own; and given <paramref name="was"/>, for one that
    /// isn't in that state any more: checked again meanwhile, say.
    /// </summary>
    public void SetAlias(string accountId, string address, string state, string? detail, DateTimeOffset at,
        DateTimeOffset? added = null, string? was = null)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE mail_aliases SET state = $state, detail = $detail, checked_at = $at
            WHERE account_id = $account AND address = $address AND ($added IS NULL OR added_at = $added)
              AND ($was IS NULL OR state = $was)
            """;
        command.Parameters.AddWithValue("$added", (object?)added?.ToString("O") ?? DBNull.Value);
        command.Parameters.AddWithValue("$was", (object?)was ?? DBNull.Value);
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$address", address);
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
        command.Parameters.AddWithValue("$at", at.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>Stops an account sending as an address. False when it couldn't anyway.</summary>
    public bool RemoveAlias(string accountId, string address)
    {
        var plain = address.Trim();
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM mail_aliases WHERE account_id = $account AND address = $address";
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$address", plain);
        // Its signature goes with it, or it would come back if the alias were added again. Only once the alias
        // itself is gone: this address may instead be the account's own, which has a signature and isn't an alias,
        // and deleting that first would take the signature and still say the alias was removed.
        if (command.ExecuteNonQuery() == 0) return false;
        command.CommandText = "DELETE FROM mail_signatures WHERE account_id = $account AND address = $address";
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    private List<MailAlias> ReadAliases(string where, Action<SqliteCommand> parameters)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {AliasColumns} FROM mail_aliases {where}";
        parameters(command);
        using var reader = command.ExecuteReader();
        var aliases = new List<MailAlias>();
        while (reader.Read())
        {
            aliases.Add(new MailAlias(
                reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture)));
        }
        return aliases;
    }
}

/// <summary>
/// Checks whether an account can send as an alias by sending itself a message from it, as the person chose (docs/mail.md,
/// Sending as an alias): no provider says which addresses an account may send as, and Gmail sends a message from one it
/// hasn't verified as the account's own address without a word. The message is sent the way any message from the
/// alias will be; found where it arrives by its Message-ID; its From read; and then deleted for good, there and
/// wherever the provider kept a copy. The copy here never keeps it: its Message-ID is named to the index before it's
/// sent.
/// </summary>
/// <param name="send">Sends a message through the account's own server, as sending any message does.</param>
internal sealed class MailAliasCheck(MailAccount account, string password, MailAlias alias, string? name, MailStore store,
    MailOptions options, Func<MimeMessage, CancellationToken, Task> send)
{
    public async Task<(string State, string? Detail)> RunAsync(CancellationToken stop)
    {
        var now = options.Clock.GetUtcNow();
        using var message = Compose(now);
        var messageId = message.MessageId!;
        using (var index = store.OpenIndex())
            index.Discard(account.Id, messageId, now, options.KeepDeleted, file =>
            {
                var path = store.FileOf(account.Id, file);
                if (File.Exists(path)) File.Delete(path);
            });

        try
        {
            await send(message, stop);
        }
        catch (LibraryException error) when (error.Code == "mail_refused")
        {
            return (MailAliasStates.Refused, error.Message);
        }
        catch (LibraryException error)
        {
            return (MailAliasStates.Unchecked, error.Message);
        }

        var provider = MailProviders.Find(account.ProviderId) ?? MailProviders.Find(MailProviders.Custom)!;
        using var imap = new ImapClient();
        try
        {
            await MailSignIn.ConnectAsync(imap, provider, account.Imap, options, stop);
            await imap.AuthenticateAsync(account.Username, password, stop);
        }
        catch (Exception error) when (error is not LibraryException && !stop.IsCancellationRequested)
        {
            throw MailSignIn.Explain(error, provider, account.Imap, "reading", []);
        }
        try
        {
            var gmail = imap.Capabilities.Contains("X-GM-EXT-1");
            var folders = (await imap.GetFoldersAsync(MailSignIn.Personal(imap, provider, account.Imap), StatusItems.None, subscribedOnly: false, stop))
                .Where(folder => !folder.Attributes.HasFlag(FolderAttributes.NoSelect) && !folder.Attributes.HasFlag(FolderAttributes.NonExistent))
                .ToList();
            IMailFolder? Role(string role) => folders.FirstOrDefault(folder => MailRoles.Of(folder) == role);
            // Where it arrives: on Gmail, All Mail, which holds the inbox, or Spam; elsewhere the inbox, or Junk.
            var arrives = new[] { gmail ? Role(MailRoles.All) ?? imap.Inbox : imap.Inbox, Role(MailRoles.Junk) }.OfType<IMailFolder>().ToList();

            var (from, folder) = await ArrivedAsync(arrives, messageId, stop);
            try
            {
                await DeleteAsync(gmail, arrives, Role(MailRoles.Sent), Role(MailRoles.Trash), messageId, stop);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Its verdict stands. The copy here won't keep it, and the person can delete it where they see it.
                Deleted = false;
            }

            if (folder is null)
                return (MailAliasStates.Unchecked,
                    "The test message was sent, but it hadn’t arrived when Uncloud stopped waiting, so it can’t tell yet whether this address works. Check again in a while.");
            // Arrived, but who it's from couldn't be read: nothing says the provider changed it.
            if (from is null)
                return (MailAliasStates.Unchecked,
                    "The test message arrived, but who it was from couldn’t be read, so Uncloud can’t tell whether this address works. Check again in a while.");
            if (!from.Equals(alias.Address, StringComparison.OrdinalIgnoreCase))
                return (MailAliasStates.Rewritten, gmail
                    ? $"Gmail sent it from {from} instead. Add {alias.Address} in Gmail’s settings, under Accounts, “Send mail as”, then check again."
                    : $"{provider.Name} sent it from {from} instead.");
            return (MailAliasStates.Works, MailRoles.Of(folder) == MailRoles.Junk
                ? "It arrived in Junk, so other services may mark mail from this address as spam too."
                : null);
        }
        finally
        {
            if (imap.IsConnected) await MailSignIn.Quietly(() => imap.DisconnectAsync(quit: true, CancellationToken.None));
        }
    }

    /// <summary>Whether what was sent was deleted again at the provider.</summary>
    public bool Deleted { get; private set; } = true;

    private MimeMessage Compose(DateTimeOffset now)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(string.IsNullOrWhiteSpace(name) ? null : name.Trim(), alias.Address));
        message.To.Add(new MailboxAddress(null, account.Address));
        message.Subject = $"Uncloud is checking it can send as {alias.Address}";
        message.Date = now;
        message.MessageId = MimeUtils.GenerateMessageId(account.Address[(account.Address.LastIndexOf('@') + 1)..]);
        // Sent by a program, so nobody's away message answers it (RFC 3834).
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.Body = new TextPart("plain")
        {
            Text = $"Uncloud sent this to {account.Address} to check that it can send mail as {alias.Address}. It deletes " +
                   "this message once the check is done. If it's still here, you can delete it.",
        };
        return message;
    }

    /// <summary>Who it arrived from, and in which folder, asked every few seconds until it's there or the wait is over.</summary>
    private async Task<(string? From, IMailFolder? Folder)> ArrivedAsync(IReadOnlyList<IMailFolder> arrives, string messageId,
        CancellationToken stop)
    {
        var giveUp = options.Clock.GetUtcNow() + options.AliasCheckWait;
        while (true)
        {
            foreach (var folder in arrives)
            {
                // Opened afresh each time, which is when a server says what has arrived since.
                await folder.OpenAsync(FolderAccess.ReadOnly, stop);
                var found = await MailCopy.WithMessageIdAsync(folder, messageId, stop);
                if (found.Count == 0) continue;
                var summary = (await folder.FetchAsync(found, new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope), stop))
                    .FirstOrDefault();
                return (summary?.Envelope?.From.Mailboxes.FirstOrDefault()?.Address, folder);
            }
            if (options.Clock.GetUtcNow() >= giveUp) return (null, null);
            await Task.Delay(options.AliasCheckEvery, options.Clock, stop);
        }
    }

    /// <summary>
    /// Deletes it for good wherever it is: on Gmail, by moving it to Trash and deleting it there, as Gmail has it done;
    /// elsewhere, from where it arrived and from Sent, where some providers keep a copy of what's sent.
    /// </summary>
    private static async Task DeleteAsync(bool gmail, IReadOnlyList<IMailFolder> arrives, IMailFolder? sent,
        IMailFolder? trash, string messageId, CancellationToken stop)
    {
        async Task ExpungeAsync(IMailFolder folder)
        {
            await folder.OpenAsync(FolderAccess.ReadWrite, stop);
            var found = await MailCopy.WithMessageIdAsync(folder, messageId, stop);
            if (found.Count == 0) return;
            await folder.StoreAsync(found, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, stop);
            await folder.ExpungeAsync(found, new ExpungeRequest(), stop);
        }

        if (gmail && trash is not null)
        {
            foreach (var folder in arrives)
            {
                await folder.OpenAsync(FolderAccess.ReadWrite, stop);
                var found = await MailCopy.WithMessageIdAsync(folder, messageId, stop);
                if (found.Count > 0) await folder.MoveToAsync(found, new MoveRequest(trash), stop);
            }
            await ExpungeAsync(trash);
            return;
        }
        foreach (var folder in sent is null ? arrives : arrives.Append(sent)) await ExpungeAsync(folder);
    }
}
